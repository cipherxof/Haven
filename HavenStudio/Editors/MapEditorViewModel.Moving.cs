using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Editors.Lighting;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Moving several selected things together.</summary>
public sealed partial class MapEditorViewModel
{
    private MapManipulationTarget? CreateTogetherTarget(MultiSelectionEntity multi)
    {
        var parts = multi.Items.Where(CanMove).Select(CreateManipulationTarget).OfType<MapManipulationTarget>().ToArray();
        return parts.Length == 0 ? null : new MapManipulationTarget(multi, GetMiddle(multi), parts);
    }

    /// <summary>What a drag at a thing moves: everything that is selected with it, or only itself.</summary>
    private MapEntity? GetDragged(MapEntity? picked) =>
        picked != null && _selectedEntity is MultiSelectionEntity multi &&
        multi.Items.Any(item => ReferenceEquals(KeyOf(item), KeyOf(picked)))
            ? multi
            : picked;

    /// <summary>Writes the new places of things that were dragged together. One undo brings all of them back.</summary>
    private void MoveTogether(MultiSelectionEntity multi, MapManipulationTarget target, Vector3 distance)
    {
        // Scripts have whole numbers. With a whole distance, everything keeps its place relative to the others.
        distance = new Vector3(MathF.Round(distance.X), MathF.Round(distance.Y), MathF.Round(distance.Z));
        var problems = new List<string>();
        if (distance != Vector3.Zero)
        {
            var description = $"move {Count(target.Parts.Count, "item")}";
            using var group = _history.BeginGroup(description);
            WritePlaces(
                description,
                target.Parts.Select(part => new NewPlace((MapEntity)part.Entity, part.Position + distance)).ToArray(),
                problems);
            group.Complete();
        }
        else
        {
            _manipulationController.PreviewPosition(target, target.Position);
        }

        ReportTogether(multi, target, problems);
    }

    /// <summary>Turns things that are selected together around their middle. One undo brings all of them back.</summary>
    private void TurnTogether(MultiSelectionEntity multi, MapManipulationTarget target, (Vector3 Axis, float Angle) turn)
    {
        var problems = new List<string>();
        if (turn.Angle != 0)
        {
            var description = $"turn {Count(target.Parts.Count, "item")}";
            using var group = _history.BeginGroup(description);
            WritePlaces(
                description,
                target.Parts
                    .Select(part => new NewPlace(
                        (MapEntity)part.Entity,
                        MapManipulationController.Around(target.Position, part.Position, turn.Axis, turn.Angle),
                        turn))
                    .ToArray(),
                problems);
            group.Complete();
        }
        ReportTogether(multi, target, problems);
    }

    private void ReportTogether(MultiSelectionEntity multi, MapManipulationTarget target, List<string> problems)
    {
        if (multi.Items.Count > target.Parts.Count)
        {
            problems.Add($"{Count(multi.Items.Count - target.Parts.Count, "item")} stayed, because of a hidden layer or a place that cannot be changed here.");
        }
        SetManipulationStatus(string.Join(" ", problems.Distinct()));
    }

    /// <summary>Where a thing goes.</summary>
    /// <param name="Turn">How far it turns around an axis of the world, in radians. Null leaves its direction alone.</param>
    private readonly record struct NewPlace(MapEntity Entity, Vector3 Position, (Vector3 Axis, float Angle)? Turn = null)
    {
        public Vector3 Rotate(Vector3 rotation) =>
            Turn is { } turn ? EulerRotation.Turn(rotation, turn.Axis, turn.Angle) : rotation;
    }

    /// <summary>Writes new places. The caller groups the edits, so that one undo brings everything back.</summary>
    /// <param name="problems">Gets why some things stayed.</param>
    private void WritePlaces(string description, IReadOnlyList<NewPlace> places, List<string> problems)
    {
        PlaceScriptObjects(description, places, problems);
        PlaceMarkers(description, places, problems);
        PlaceLights(description, places);
        // Markers and lights draw themselves again.
        foreach (var placement in places.Select(place => place.Entity).OfType<PlacementEntity>())
        {
            placement.RefreshTransformFromSource();
        }
    }

    private void PlaceScriptObjects(string description, IReadOnlyList<NewPlace> places, List<string> problems)
    {
        var objects = places
            .Where(place => place.Entity is PlacementEntity { Placement: var placement } && !UsesEffectPosition(placement))
            .Select(place => (((PlacementEntity)place.Entity).Placement, Place: place));
        // Every step keeps the whole script before and after it, so there is one for all objects of a script.
        foreach (var script in objects.GroupBy(item => item.Placement.Binding!.Source))
        {
            EditScript(description, script.Key, () =>
            {
                foreach (var (placement, place) in script)
                {
                    var problem = _gcxEditor.UpdatePlacementPosition(placement, place.Position);
                    if (problem == null && place.Turn != null)
                    {
                        problem = _gcxEditor.UpdatePlacementRotation(
                            placement, place.Rotate(placement.Rotation ?? Vector3.Zero));
                    }
                    if (problem != null)
                    {
                        problems.Add(problem);
                    }
                }
                return null;
            });
        }
    }

    private void PlaceMarkers(string description, IReadOnlyList<NewPlace> places, List<string> problems)
    {
        // Several objects can stand on one marker, and the marker can be selected too.
        var markers = places
            .Select(place => (Place: place, Marker: place.Entity switch
            {
                EffectEntity { Effect.Effect: var marker } => marker,
                PlacementEntity { Placement: var placement } when UsesEffectPosition(placement) => placement.SourceEffect,
                _ => null
            }))
            .Where(item => item.Marker != null)
            .DistinctBy(item => item.Marker!, ReferenceEqualityComparer.Instance);
        foreach (var (place, marker) in markers)
        {
            if (EditEffect(description, marker!, effect =>
                {
                    effect.SetPosition(place.Position.X, place.Position.Y, place.Position.Z);
                    if (place.Turn != null)
                    {
                        var rotation = place.Rotate(new(effect.RotationX, effect.RotationY, effect.RotationZ));
                        effect.SetRotation(rotation.X, rotation.Y, rotation.Z);
                    }
                }) is { } problem)
            {
                problems.Add(problem);
            }
        }
    }

    private void PlaceLights(string description, IReadOnlyList<NewPlace> places)
    {
        foreach (var file in places.Where(place => place.Entity is LightEntity).GroupBy(place => ((LightEntity)place.Entity).Session))
        {
            var lights = file
                .Select(place =>
                {
                    var light = (LightEntity)place.Entity;
                    var direction = light.CanEditDirection ? light.GetDirection()?.Xyz : null;
                    var turned = place.Turn is { } turn
                        ? direction * Matrix3.CreateFromAxisAngle(turn.Axis, turn.Angle)
                        : direction;
                    return (Light: light, Start: (light.GetPosition()!.Value, direction), End: (place.Position, turned));
                })
                .ToArray();
            _history.Execute(
                description,
                () => Move(isBack: false),
                () => Move(isBack: true));

            void Move(bool isBack)
            {
                foreach (var (light, start, end) in lights)
                {
                    var (position, direction) = isBack ? start : end;
                    light.SetPlaceDirect(position, direction);
                }
                // The lights are drawn again once for all of them.
                file.Key.MarkDirty();
            }
        }
    }
}
