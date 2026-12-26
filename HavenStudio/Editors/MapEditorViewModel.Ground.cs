using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Putting objects and effects on what is below them.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>The ground is searched from here, so that a marker a little below it is found, too.</summary>
    private const float SearchHeight = 100;

    public bool CanPutOnGround => SelectedTogether().Any(IsPutOnGround);

    private bool IsPutOnGround(MapEntity entity) => entity is PlacementEntity or EffectEntity && CanMove(entity);

    /// <summary>Moves the selected objects and effects straight down until they stand on something.</summary>
    public void DropToGround() => PutOnGround(isAligned: false);

    /// <summary>Drops the selected objects and effects, and tilts them like the ground.</summary>
    public void AlignToGround() => PutOnGround(isAligned: true);

    private void PutOnGround(bool isAligned)
    {
        CancelManipulation();
        var targets = SelectedTogether()
            .Where(IsPutOnGround)
            .Select(CreateManipulationTarget)
            .OfType<MapManipulationTarget>()
            .ToArray();
        if (targets.Length == 0)
        {
            return;
        }
        // What is moved is no ground, or things that are dropped together would stand on each other.
        var moved = targets.SelectMany(target => target.Models).ToHashSet();
        var ground = CreateGroundFinder(moved);

        var places = new List<NewPlace>();
        int floating = 0, untilted = 0;
        foreach (var target in targets)
        {
            var entity = (MapEntity)target.Entity;
            // A marker has no size, and what is drawn for it does not count.
            var points = entity is PlacementEntity placement ? GetPoints(placement.Models) : [target.Position];
            var from = target.Position with
            {
                Y = MathF.Max(points.Max(point => point.Y) + 1, target.Position.Y + SearchHeight)
            };
            if (ground.Find(from) is not { } found)
            {
                floating++;
                continue;
            }
            var canTilt = isAligned && CanTurn(entity);
            untilted += isAligned && !canTilt ? 1 : 0;
            var up = canTilt ? EulerRotation.ToMatrix(target.Rotation).Row1 : Vector3.UnitY;
            var height = -points.Min(point => Vector3.Dot(point - target.Position, up));
            places.Add(canTilt
                ? new NewPlace(entity, found.Point + found.Normal * height, GetTurn(up, found.Normal))
                : new NewPlace(entity, found.Point + Vector3.UnitY * height));
        }

        var problems = new List<string>();
        if (floating > 0)
        {
            problems.Add($"There is no ground below {Count(floating, "item")}.");
        }
        if (untilted > 0)
        {
            problems.Add($"{Count(untilted, "item")} cannot be turned, so only the height was changed.");
        }
        if (places.Count > 0)
        {
            var name = targets.Length == 1 ? ((MapEntity)targets[0].Entity).DisplayName : Count(targets.Length, "item");
            var description = isAligned ? $"align {name} to the ground" : $"drop {name} to the ground";
            using var group = _history.BeginGroup(description);
            WritePlaces(description, places, problems);
            group.Complete();
        }
        SetManipulationStatus(string.Join(" ", problems.Distinct()));
    }

    /// <param name="moved">Models to leave out.</param>
    private GroundFinder CreateGroundFinder(IReadOnlySet<Model3D> moved) => new(
        _sceneHost.GetLayerModels(SceneLayer.VisualModels)
            .Where(model => model is { Visible: true, IsDecoration: false, IsSky: false } && !moved.Contains(model)),
        _sceneHost.GetLayerModels(SceneLayer.Collision));

    private static Vector3[] GetPoints(IEnumerable<Model3D> models) => models
        .SelectMany(model =>
        {
            var transform = model.GetModelMatrix();
            var positions = model.Positions;
            return Enumerable.Range(0, positions.Length / 3).Select(index => Vector3.TransformPosition(
                new Vector3(positions[index * 3], positions[index * 3 + 1], positions[index * 3 + 2]), transform));
        })
        .DefaultIfEmpty(models.FirstOrDefault()?.Position ?? Vector3.Zero)
        .ToArray();

    /// <summary>The shortest turn from one direction to another. Null when they are the same.</summary>
    private static (Vector3 Axis, float Angle)? GetTurn(Vector3 from, Vector3 to)
    {
        var axis = Vector3.Cross(from, to);
        var angle = MathF.Atan2(axis.Length, Vector3.Dot(from, to));
        if (axis.Length < 0.0001f)
        {
            // Upside down, every axis across is as good.
            axis = MathF.Abs(from.X) < 0.9f ? Vector3.Cross(from, Vector3.UnitX) : Vector3.Cross(from, Vector3.UnitZ);
        }
        return angle < 0.0001f ? null : (Vector3.Normalize(axis), angle);
    }
}
