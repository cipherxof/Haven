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

    public static bool Contains(Camera camera, Size viewport, Vector3 position) =>
        Project(camera.GetViewMatrix() * camera.GetProjectionMatrix(), viewport, position) is { } point &&
        new Rect(viewport).Contains(point);
}
