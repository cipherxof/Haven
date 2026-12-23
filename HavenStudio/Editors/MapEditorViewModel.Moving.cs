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
        var entities = target.Parts.Select(part => (MapEntity)part.Entity).ToArray();
        var problems = new List<string>();
        if (distance != Vector3.Zero)
        {
            var description = $"move {Count(entities.Length, "item")}";
            using var group = _history.BeginGroup(description);
            MoveScriptObjects(description, entities, distance, problems);
            MoveMarkers(description, entities, distance, problems);
            MoveLights(description, entities, distance);
            group.Complete();
        }
        foreach (var part in target.Parts)
        {
            _manipulationController.PreviewPosition(part, GetEntityPosition((MapEntity)part.Entity) ?? part.Position);
        }

        if (multi.Items.Count > entities.Length)
        {
            problems.Add($"{Count(multi.Items.Count - entities.Length, "item")} stayed, because of a hidden layer or a place that cannot be changed here.");
        }
        SetManipulationStatus(string.Join(" ", problems.Distinct()));
    }

    private void MoveScriptObjects(
        string description, IReadOnlyList<MapEntity> entities, Vector3 distance, List<string> problems)
    {
        var placements = entities
            .OfType<PlacementEntity>()
            .Select(entity => entity.Placement)
            .Where(placement => !UsesEffectPosition(placement));
        // Every step keeps the whole script before and after it, so there is one for all objects of a script.
        foreach (var script in placements.GroupBy(placement => placement.Binding!.Source))
        {
            EditScript(description, script.Key, () =>
            {
                problems.AddRange(_gcxEditor.MovePlacements(script.ToArray(), distance));
                return null;
            });
        }
    }

    private void MoveMarkers(
        string description, IReadOnlyList<MapEntity> entities, Vector3 distance, List<string> problems)
    {
        // Several objects can stand on one marker, and the marker can be selected too.
        var markers = entities
            .Select(entity => entity switch
            {
                EffectEntity { Effect.Effect: var marker } => marker,
                PlacementEntity { Placement: var placement } when UsesEffectPosition(placement) => placement.SourceEffect,
                _ => null
            })
            .OfType<GeoEffect>()
            .Distinct(ReferenceEqualityComparer.Instance)
            .Cast<GeoEffect>();
        foreach (var marker in markers)
        {
            if (EditEffect(description, marker, effect =>
                    effect.SetPosition(effect.X + distance.X, effect.Y + distance.Y, effect.Z + distance.Z)) is { } problem)
            {
                problems.Add(problem);
            }
        }
    }

    private void MoveLights(string description, IReadOnlyList<MapEntity> entities, Vector3 distance)
    {
        foreach (var file in entities.OfType<LightEntity>().GroupBy(light => light.Session))
        {
            var places = file.Select(light => (Light: light, Start: light.GetPosition()!.Value)).ToArray();
            _history.Execute(description, () => Move(distance), () => Move(Vector3.Zero));

            void Move(Vector3 by)
            {
                foreach (var (light, start) in places)
                {
                    light.SetPositionDirect(start + by);
                }
                // The lights are drawn again once for all of them.
                file.Key.MarkDirty();
            }
        }
    }
}
