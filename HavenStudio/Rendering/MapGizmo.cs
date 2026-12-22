using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia3DControl.Core.Cameras;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>An arrow of the gizmo, in viewport coordinates.</summary>
public readonly record struct GizmoArrow(MapDragAxis Axis, Point Start, Point Tip);

/// <summary>A small square of the gizmo that moves along two axes.</summary>
public readonly record struct GizmoPlane(MapDragAxis Axis, IReadOnlyList<Point> Corners);

/// <summary>
/// Where the arrows to move an object appear on screen. They keep their size, so far objects can be grabbed as well.
/// </summary>
public sealed class MapGizmo
{
    public const double CenterRadius = 7;
    private const float ArrowLength = 96;
    private const float ArrowStart = 0.12f;
    private const float PlaneStart = 0.3f;
    private const float PlaneEnd = 0.54f;
    private const double GrabDistance = 9;
    /// <summary>An arrow that points at the camera is too short to be dragged.</summary>
    private const double ShortestArrow = 20;
    private const float FlattestPlane = 0.17f;

    private static readonly (MapDragAxis Axis, Vector3 Direction)[] Axes =
    [
        (MapDragAxis.X, Vector3.UnitX),
        (MapDragAxis.Y, Vector3.UnitY),
        (MapDragAxis.Z, Vector3.UnitZ)
    ];

    private static readonly (MapDragAxis Axis, Vector3 First, Vector3 Second)[] PlaneAxes =
    [
        (MapDragAxis.Ground, Vector3.UnitX, Vector3.UnitZ),
        (MapDragAxis.XY, Vector3.UnitX, Vector3.UnitY),
        (MapDragAxis.YZ, Vector3.UnitY, Vector3.UnitZ)
    ];

    private MapGizmo(Point center, IReadOnlyList<GizmoArrow> arrows, IReadOnlyList<GizmoPlane> planes)
    {
        Center = center;
        Arrows = arrows;
        Planes = planes;
    }

    public Point Center { get; }
    public IReadOnlyList<GizmoArrow> Arrows { get; }
    public IReadOnlyList<GizmoPlane> Planes { get; }

    /// <summary>Returns null for a position behind the camera.</summary>
    public static MapGizmo? Create(Camera camera, Size viewport, Vector3 position)
    {
        if (viewport.Width < 1 || viewport.Height < 1)
        {
            return null;
        }
        var transform = camera.GetViewMatrix() * camera.GetProjectionMatrix();
        var forward = Vector3.Normalize(camera.Target - camera.Position);
        var depth = Vector3.Dot(position - camera.Position, forward);
        if (depth <= camera.NearPlane || Project(position) is not { } center)
        {
            return null;
        }

        var length = ArrowLength * 2 * depth * MathF.Tan(camera.FieldOfView / 2) / (float)viewport.Height;
        var arrows = new List<GizmoArrow>();
        foreach (var (axis, direction) in Axes)
        {
            if (Project(position + direction * length) is { } tip &&
                Project(position + direction * length * ArrowStart) is { } start &&
                Distance(tip, center) >= ShortestArrow)
            {
                arrows.Add(new GizmoArrow(axis, start, tip));
            }
        }

        var toCamera = Vector3.Normalize(camera.Position - position);
        var planes = new List<GizmoPlane>();
        foreach (var (axis, first, second) in PlaneAxes)
        {
            if (MathF.Abs(Vector3.Dot(Vector3.Cross(first, second), toCamera)) < FlattestPlane)
            {
                continue;
            }
            Vector3 near = position + (first + second) * length * PlaneStart;
            var side = length * (PlaneEnd - PlaneStart);
            var corners = new[] { near, near + first * side, near + (first + second) * side, near + second * side }
                .Select(Project)
                .OfType<Point>()
                .ToArray();
            if (corners.Length == 4)
            {
                planes.Add(new GizmoPlane(axis, corners));
            }
        }
        return new MapGizmo(center, arrows, planes);

        Point? Project(Vector3 point) => ScreenProjection.Project(transform, viewport, point);
    }

    /// <summary>What a press at a point would drag.</summary>
    public MapDragAxis HitTest(Point point)
    {
        if (Distance(point, Center) <= CenterRadius + 2)
        {
            return MapDragAxis.Ground;
        }
        var nearest = Arrows
            .Select(arrow => (arrow.Axis, Distance: DistanceToLine(point, arrow.Start, arrow.Tip)))
            .Where(arrow => arrow.Distance <= GrabDistance)
            .OrderBy(arrow => arrow.Distance)
            .Select(arrow => arrow.Axis)
            .FirstOrDefault();
        return nearest != MapDragAxis.None
            ? nearest
            : Planes.FirstOrDefault(plane => Contains(plane.Corners, point)).Axis;
    }

    private static bool Contains(IReadOnlyList<Point> corners, Point point)
    {
        var positive = false;
        var negative = false;
        for (var index = 0; index < corners.Count; index++)
        {
            var from = corners[index];
            var to = corners[(index + 1) % corners.Count];
            var side = (to.X - from.X) * (point.Y - from.Y) - (to.Y - from.Y) * (point.X - from.X);
            positive |= side > 0;
            negative |= side < 0;
        }
        return !(positive && negative);
    }

    private static double DistanceToLine(Point point, Point start, Point end)
    {
        var line = end - start;
        var length = line.X * line.X + line.Y * line.Y;
        var at = length == 0 ? 0 : Math.Clamp(((point.X - start.X) * line.X + (point.Y - start.Y) * line.Y) / length, 0, 1);
        return Distance(point, start + line * at);
    }

    private static double Distance(Point left, Point right) => ((Vector)(left - right)).Length;
}
