using System;
using Avalonia;
using Avalonia3DControl.Core.Cameras;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>Finds world positions on the screen.</summary>
public static class ScreenProjection
{
    /// <summary>Returns null for a position behind the camera.</summary>
    public static Point? Project(Matrix4 viewProjection, Size viewport, Vector3 position)
    {
        var clip = new Vector4(position, 1) * viewProjection;
        return clip.W <= 0.0001f
            ? null
            : new Point((clip.X / clip.W + 1) / 2 * viewport.Width, (1 - clip.Y / clip.W) / 2 * viewport.Height);
    }

    /// <summary>
    /// Finds a straight line on the screen, without the parts behind the camera and far outside the viewport.
    /// Returns null if nothing is left.
    /// </summary>
    public static (Point Start, Point End)? ProjectLine(
        Matrix4 viewProjection, Size viewport, Vector3 start, Vector3 end)
    {
        // A little more than the viewport, so that the cut ends stay out of view.
        const float reach = 1.1f;
        var a = new Vector4(start, 1) * viewProjection;
        var b = new Vector4(end, 1) * viewProjection;
        var (from, to) = (0f, 1f);
        ReadOnlySpan<(float A, float B)> sides =
        [
            (a.W - 0.0001f, b.W - 0.0001f),
            (a.W * reach - a.X, b.W * reach - b.X),
            (a.W * reach + a.X, b.W * reach + b.X),
            (a.W * reach - a.Y, b.W * reach - b.Y),
            (a.W * reach + a.Y, b.W * reach + b.Y)
        ];
        foreach (var side in sides)
        {
            if (side is { A: < 0, B: < 0 })
            {
                return null;
            }
            if (side.A < 0)
            {
                from = MathF.Max(from, side.A / (side.A - side.B));
            }
            else if (side.B < 0)
            {
                to = MathF.Min(to, side.A / (side.A - side.B));
            }
        }
        return from > to ? null : (ToPoint(Vector4.Lerp(a, b, from)), ToPoint(Vector4.Lerp(a, b, to)));

        Point ToPoint(Vector4 clip) =>
            new((clip.X / clip.W + 1) / 2 * viewport.Width, (1 - clip.Y / clip.W) / 2 * viewport.Height);
    }

    public static bool Contains(Camera camera, Size viewport, Vector3 position) =>
        Project(camera.GetViewMatrix() * camera.GetProjectionMatrix(), viewport, position) is { } point &&
        new Rect(viewport).Contains(point);
}
