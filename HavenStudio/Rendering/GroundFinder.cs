using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <param name="Normal">Points up.</param>
public readonly record struct Ground(Vector3 Point, Vector3 Normal);

/// <summary>Finds what lies below a place. It is made for one edit, because it remembers where the models are.</summary>
public sealed class GroundFinder
{
    private readonly IReadOnlyList<(Model3D Model, Vector3 Min, Vector3 Max)>[] _choices;

    /// <param name="choices">Models of a later group are used only where the earlier ones have no ground.</param>
    public GroundFinder(params IEnumerable<Model3D>[] choices)
    {
        _choices = choices
            .Select(models => models
                .Select(model => (Model: model, Bounds: model.GetBoundingBox()))
                .Select(item => (item.Model, item.Bounds.Min, item.Bounds.Max))
                .ToArray())
            .ToArray<IReadOnlyList<(Model3D, Vector3, Vector3)>>();
    }

    public Ground? Find(Vector3 start)
    {
        foreach (var models in _choices)
        {
            var below = models
                .Where(item => item.Min.X <= start.X && start.X <= item.Max.X &&
                    item.Min.Z <= start.Z && start.Z <= item.Max.Z && item.Min.Y <= start.Y)
                .Select(item => item.Model);
            if (SelectionRaycaster.FindSurfaces(start, -Vector3.UnitY, below) is [var hit, ..])
            {
                return new Ground(start with { Y = start.Y - hit.Distance }, GetNormal(hit));
            }
        }
        return null;
    }

    private static Vector3 GetNormal(SelectionHit hit)
    {
        var transform = hit.Model.GetModelMatrix();
        var first = Corner(0);
        var normal = Vector3.Normalize(Vector3.Cross(Corner(1) - first, Corner(2) - first));
        return normal.Y < 0 ? -normal : normal;

        Vector3 Corner(int index)
        {
            var at = (int)hit.Model.Indices[hit.TriangleIndex * 3 + index] * 3;
            var positions = hit.Model.Positions;
            return Vector3.TransformPosition(new Vector3(positions[at], positions[at + 1], positions[at + 2]), transform);
        }
    }
}
