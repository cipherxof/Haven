using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia3DControl.Core.Models;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>Finds all triangles that a rectangle on the screen touches, also those behind others.</summary>
public static class SelectionBoxPicker
{
    /// <summary>A triangle and the near, far and side planes of the box can have at most this many corners.</summary>
    private const int MaximumCorners = 12;
    private const int Planes = 7;

    public static IEnumerable<(Model3D Model, int Triangle)> FindTriangles(
        Rect box, Size view, Matrix4 viewProjection, IEnumerable<Model3D> models)
    {
        box = box.Intersect(new Rect(view));
        if (box.Width <= 0 || box.Height <= 0)
        {
            yield break;
        }
        var min = new Vector2((float)(box.Left * 2 / view.Width - 1), (float)(1 - box.Bottom * 2 / view.Height));
        var max = new Vector2((float)(box.Right * 2 / view.Width - 1), (float)(1 - box.Top * 2 / view.Height));
        foreach (var model in models)
        {
            var transform = model.GetModelMatrix() * viewProjection;
            for (var index = 0; index + 2 < model.Indices.Length; index += 3)
            {
                if (Touches(Project(index), Project(index + 1), Project(index + 2), min, max))
                {
                    yield return (model, index / 3);
                }
            }

            Vector4 Project(int corner)
            {
                var vertex = (int)model.Indices[corner] * 3;
                return Vector4.TransformRow(new Vector4(
                    model.Positions[vertex], model.Positions[vertex + 1], model.Positions[vertex + 2], 1), transform);
            }
        }
    }

    /// <summary>
    /// Cuts the triangle down to the part inside the box, before the division by the depth. So a triangle that
    /// reaches behind the camera, or around the whole box, is found too.
    /// </summary>
    private static bool Touches(Vector4 a, Vector4 b, Vector4 c, Vector2 min, Vector2 max)
    {
        Span<Vector4> polygon = stackalloc Vector4[MaximumCorners];
        Span<Vector4> clipped = stackalloc Vector4[MaximumCorners];
        polygon[0] = a;
        polygon[1] = b;
        polygon[2] = c;
        var count = 3;
        for (var plane = 0; plane < Planes; plane++)
        {
            var kept = 0;
            var previous = polygon[count - 1];
            var previousDistance = Distance(previous, plane, min, max);
            for (var index = 0; index < count; index++)
            {
                var current = polygon[index];
                var distance = Distance(current, plane, min, max);
                if (previousDistance >= 0 != distance >= 0)
                {
                    clipped[kept++] = previous + (current - previous) * (previousDistance / (previousDistance - distance));
                }
                if (distance >= 0)
                {
                    clipped[kept++] = current;
                }
                previous = current;
                previousDistance = distance;
            }
            if (kept < 3)
            {
                return false;
            }
            clipped[..kept].CopyTo(polygon);
            count = kept;
        }
        return true;
    }

    private static float Distance(Vector4 point, int plane, Vector2 min, Vector2 max) => plane switch
    {
        0 => point.W - 0.000001f,
        1 => point.X - min.X * point.W,
        2 => max.X * point.W - point.X,
        3 => point.Y - min.Y * point.W,
        4 => max.Y * point.W - point.Y,
        5 => point.Z + point.W,
        _ => point.W - point.Z
    };
}
