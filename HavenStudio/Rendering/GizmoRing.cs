using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>A ring of the gizmo that turns an object around one axis, in viewport coordinates.</summary>
public sealed class GizmoRing
{
    /// <summary>A ring that is seen almost from its side is a line, on which angles cannot be read.</summary>
    private const double Flattest = 0.3;
    private const int Segments = 32;

    private readonly Func<double, Point?> _project;
    private readonly Point _center;
    private readonly Vector _first;
    private readonly Vector _second;
    private readonly double _nearest;
    private readonly bool _isFlat;

    /// <param name="project">Finds the point of the ring at an angle on screen.</param>
    /// <param name="nearest">The angle of the point that is closest to the camera.</param>
    /// <param name="facing">1 when the ring is seen from above, 0 when it is seen from its side.</param>
    internal GizmoRing(MapDragAxis axis, Point center, Func<double, Point?> project, double nearest, double facing)
    {
        Axis = axis;
        _center = center;
        _project = project;
        _nearest = nearest;
        _isFlat = facing < Flattest;
        // Half the way across the ring is its radius, also when the far side looks smaller.
        _first = Across(0);
        _second = Across(Math.PI / 2);
        Front = GetArc(nearest - Math.PI / 2, Math.PI);
        Back = GetArc(nearest + Math.PI / 2, Math.PI);
    }

    public MapDragAxis Axis { get; }

    /// <summary>The half that faces the camera.</summary>
    public IReadOnlyList<Point> Front { get; }
    public IReadOnlyList<Point> Back { get; }

    /// <summary>The axis that the ring turns around.</summary>
    public Vector3 Direction => GetDirection(Axis);

    public static Vector3 GetDirection(MapDragAxis axis) => axis switch
    {
        MapDragAxis.TurnX => Vector3.UnitX,
        MapDragAxis.TurnY => Vector3.UnitY,
        MapDragAxis.TurnZ => Vector3.UnitZ,
        _ => Vector3.Zero
    };

    /// <summary>The angle of the ring at a point on screen, in radians.</summary>
    public double GetAngle(Point point)
    {
        var offset = point - _center;
        if (_isFlat)
        {
            // The part at the front follows the pointer along the line.
            var along = _second * Math.Cos(_nearest) - _first * Math.Sin(_nearest);
            return _nearest + (offset.X * along.X + offset.Y * along.Y) / along.SquaredLength;
        }
        var area = _first.X * _second.Y - _first.Y * _second.X;
        return Math.Atan2(
            (_first.X * offset.Y - _first.Y * offset.X) / area,
            (offset.X * _second.Y - offset.Y * _second.X) / area);
    }

    /// <summary>How far the pointer turned the ring, in radians.</summary>
    /// <param name="previous">The turn so far. The angles start again after a full turn, but the pointer can go on.</param>
    public double GetTurn(Point from, Point to, double previous)
    {
        var turn = GetAngle(to) - GetAngle(from);
        return _isFlat ? turn : previous + Math.IEEERemainder(turn - previous, Math.Tau);
    }

    /// <summary>The points of the ring from an angle on. The arc can be longer than one turn.</summary>
    public IReadOnlyList<Point> GetArc(double start, double length)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(length) / Math.PI * Segments));
        return Enumerable.Range(0, steps + 1)
            .Select(step => _project(start + length * step / steps))
            .OfType<Point>()
            .ToArray();
    }

    /// <summary>How far a point is from the part of the ring that can be grabbed.</summary>
    internal double GetDistance(Point point)
    {
        var front = Distance(Front);
        return _isFlat ? front : Math.Min(front, Distance(Back));

        double Distance(IReadOnlyList<Point> line) => line
            .Zip(line.Skip(1), (from, to) => MapGizmo.DistanceToLine(point, from, to))
            .DefaultIfEmpty(double.MaxValue)
            .Min();
    }

    private Vector Across(double angle) =>
        _project(angle) is { } near && _project(angle + Math.PI) is { } far ? (near - far) / 2 : default;
}
