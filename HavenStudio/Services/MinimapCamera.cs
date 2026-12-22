using System;
using Avalonia3DControl.Core.Cameras;
using OpenTK.Mathematics;

namespace HavenStudio.Services;

/// <summary>Converts world positions to the [0,1] plane of a map image.</summary>
public readonly record struct MinimapPlane(double ScaleU, double OffsetU, double ScaleV, double OffsetV)
{
    public double U(double x) => x * ScaleU + OffsetU;
    public double V(double z) => z * ScaleV + OffsetV;
}

/// <summary>The camera on a map.</summary>
/// <param name="U">The position from the left (0) to the right (1). It can be outside of the map.</param>
/// <param name="V">The position from the top (0) to the bottom (1).</param>
/// <param name="Angle">The direction on the image, clockwise from the right. Null when the camera looks straight down.</param>
/// <param name="ViewAngle">How wide the camera sees.</param>
public readonly record struct MinimapCamera(double U, double V, double? Angle, double ViewAngle)
{
    private const double SteepestDirection = 0.02;

    /// <param name="aspectRatio">The width of the image divided by its height.</param>
    public static MinimapCamera Create(Camera camera, MinimapPlane plane, double aspectRatio)
    {
        var direction = Vector3.Normalize(camera.Target - camera.Position);
        var x = direction.X * plane.ScaleU * aspectRatio;
        var y = direction.Z * plane.ScaleV;
        var isLevel = Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z) > SteepestDirection;
        return new MinimapCamera(
            plane.U(camera.Position.X),
            plane.V(camera.Position.Z),
            isLevel ? Math.Atan2(y, x) : null,
            2 * Math.Atan(Math.Tan(camera.FieldOfView / 2) * camera.AspectRatio));
    }
}
