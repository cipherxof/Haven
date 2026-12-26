using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia3DControl;
using Avalonia3DControl.Core.Models;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

public enum MapDragAxis
{
    None,
    X,
    Y,
    Z,
    /// <summary>Along X and Z.</summary>
    Ground,
    XY,
    YZ,
    TurnX,
    TurnY,
    TurnZ
}

public sealed class MapManipulationTarget
{
    /// <param name="rotation">In radians.</param>
    public MapManipulationTarget(object entity, Vector3 position, IEnumerable<Model3D> models, Vector3 rotation = default)
    {
        Entity = entity ?? throw new ArgumentNullException(nameof(entity));
        Position = position;
        Rotation = rotation;
        Models = models?.Distinct().ToArray() ?? throw new ArgumentNullException(nameof(models));
        Parts = [this];
    }

    /// <summary>Several things that move together and keep their distances.</summary>
    /// <param name="position">The place that is dragged.</param>
    public MapManipulationTarget(object entity, Vector3 position, IReadOnlyList<MapManipulationTarget> parts)
        : this(entity, position, parts.SelectMany(part => part.Models))
    {
        Parts = parts;
    }

    public object Entity { get; }
    public Vector3 Position { get; }
    public Vector3 Rotation { get; }
    public IReadOnlyList<Model3D> Models { get; }

    /// <summary>What moves, each from its own place. Only this one unless several things move together.</summary>
    public IReadOnlyList<MapManipulationTarget> Parts { get; }
}

/// <param name="IsTurn">The target is turned instead of moved.</param>
public readonly record struct MapDragUpdate(
    MapManipulationTarget Target,
    Vector3 Position,
    bool Started,
    bool IsTurn = false);

/// <param name="Turn">How far the target was turned around an axis, in radians. Null when it was moved.</param>
public readonly record struct MapPointerCompletion(
    bool IsClick,
    MapManipulationTarget? Target,
    Vector3 StartPosition,
    Vector3 EndPosition,
    (Vector3 Axis, float Angle)? Turn = null)
{
    public bool IsDrag => Target != null && !IsClick;
}

public sealed class MapManipulationController
{
    public const double DragThreshold = 4.0;
    /// <summary>Turns go in whole degrees, or in these steps with Shift or when moves go in steps.</summary>
    public const int CoarseTurnStep = 15;

    private readonly SceneHost _sceneHost;
    private Point _pressPoint;
    private MapManipulationTarget? _target;
    /// <summary>How the models were drawn before the drag. Not everything that is drawn for a marker turns with it.</summary>
    private (Model3D Model, Vector3 Position, Vector3 Rotation)[] _start = [];
    private Vector3 _lastPosition;
    private bool _pointerPressed;
    private bool _dragging;
    private bool _movedBeyondThreshold;
    private MapDragAxis _axisConstraint;
    private MapDragAxis _handle;
    private GizmoRing? _ring;
    private double _turn;

    public MapManipulationController(SceneHost sceneHost)
    {
        _sceneHost = sceneHost ?? throw new ArgumentNullException(nameof(sceneHost));
    }

    public bool IsPointerPressed => _pointerPressed;
    public bool IsDragging => _dragging;

    /// <summary>The object that is moved, or null.</summary>
    public object? DraggedEntity => _dragging ? _target?.Entity : null;
    public MapDragAxis AxisConstraint => _axisConstraint;

    /// <summary>The part of the gizmo that is held.</summary>
    public MapDragAxis Handle => _handle;

    /// <summary>Where the dragged object is, and how far it was moved.</summary>
    public Vector3 Position => _lastPosition;
    public Vector3 Offset => _dragging && _target != null ? _lastPosition - _target.Position : Vector3.Zero;

    /// <summary>The ring that is held and the angle on it where the pointer was pressed. Null when nothing is turned.</summary>
    public (GizmoRing Ring, double Start)? HeldRing =>
        _dragging && _ring is { } ring ? (ring, ring.GetAngle(_pressPoint)) : null;

    /// <summary>How far the object was turned since the button was pressed, in whole degrees.</summary>
    public int TurnedDegrees { get; private set; }
    private float TurnedRadians => MathHelper.DegreesToRadians((float)TurnedDegrees);

    /// <param name="ring">The ring of the gizmo that is held.</param>
    public void PointerPressed(
        Point point,
        MapManipulationTarget? target,
        MapDragAxis handle = MapDragAxis.None,
        GizmoRing? ring = null)
    {
        Cancel();
        _ring = ring;
        _pressPoint = point;
        _target = target;
        _start = target?.Models.Select(model => (model, model.Position, model.Rotation)).ToArray() ?? [];
        _handle = handle;
        _lastPosition = target?.Position ?? Vector3.Zero;
        _pointerPressed = true;
        _movedBeyondThreshold = false;
    }

    /// <param name="isShiftHeld">Moves only up and down, or turns in large steps.</param>
    /// <param name="step">Moves go in steps of this length. Zero moves freely.</param>
    public bool TryUpdate(
        Point point,
        OpenGL3DControl control,
        bool isShiftHeld,
        out MapDragUpdate update,
        int step = 0)
    {
        update = default;
        if (!_pointerPressed)
        {
            return false;
        }

        var deltaX = point.X - _pressPoint.X;
        var deltaY = point.Y - _pressPoint.Y;
        var renderScaling = TopLevel.GetTopLevel(control)?.RenderScaling ?? 1.0;
        _movedBeyondThreshold |=
            (deltaX * deltaX + deltaY * deltaY) * renderScaling * renderScaling >=
            DragThreshold * DragThreshold;
        if (!_movedBeyondThreshold || _target == null)
        {
            return false;
        }

        var started = !_dragging;
        if (_ring is { } ring)
        {
            _dragging = true;
            Turn(ring, point, isShiftHeld || step > 0 ? CoarseTurnStep : 1);
            PreviewTurn(_target, ring.Direction, TurnedRadians);
            update = new MapDragUpdate(_target, _target.Position, started, IsTurn: true);
            return true;
        }
        var constraint = _handle != MapDragAxis.None ? _handle : isShiftHeld ? MapDragAxis.Y : _axisConstraint;
        if (!TryCalculatePosition(point, control, constraint, out var position))
        {
            return false;
        }
        if (step > 0)
        {
            position = Snap(_target, position, constraint, step);
        }

        _dragging = true;
        _lastPosition = position;
        PreviewPosition(_target, position);
        update = new MapDragUpdate(_target, position, started);
        return true;
    }

    public MapPointerCompletion PointerReleased()
    {
        if (!_pointerPressed)
        {
            return default;
        }

        var result = _dragging && _target != null
            ? new MapPointerCompletion(
                false, _target, _target.Position, _lastPosition, _ring == null ? null : (_ring.Direction, TurnedRadians))
            : !_movedBeyondThreshold
                ? new MapPointerCompletion(true, _target, _target?.Position ?? Vector3.Zero, _lastPosition)
                : default;
        Release();
        return result;
    }

    public void SetAxisConstraint(MapDragAxis axis, bool enabled)
    {
        if (axis == MapDragAxis.None)
        {
            _axisConstraint = MapDragAxis.None;
            return;
        }

        if (enabled)
        {
            _axisConstraint = axis;
        }
        else if (_axisConstraint == axis)
        {
            _axisConstraint = MapDragAxis.None;
        }
    }

    public void Cancel()
    {
        if (_dragging)
        {
            foreach (var (model, position, rotation) in _start)
            {
                model.Position = position;
                model.Rotation = rotation;
            }
            _sceneHost.ViewportControl.RequestNextFrameRendering();
        }
        Release();
    }

    private void Release()
    {
        _pointerPressed = false;
        _dragging = false;
        _movedBeyondThreshold = false;
        _handle = MapDragAxis.None;
        _target = null;
        _start = [];
        _ring = null;
        _turn = 0;
        TurnedDegrees = 0;
    }

    public void PreviewPosition(MapManipulationTarget target, Vector3 position)
    {
        foreach (var part in target.Parts)
        {
            var place = part == target ? position : part.Position + (position - target.Position);
            foreach (var model in part.Models)
            {
                model.Position = place;
            }
        }

        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    /// <summary>Turns something around its position. Things that turn together also move around it.</summary>
    /// <param name="angle">From where the target is, in radians.</param>
    public void PreviewTurn(MapManipulationTarget target, Vector3 axis, float angle)
    {
        foreach (var part in target.Parts)
        {
            var place = Around(target.Position, part.Position, axis, angle);
            var rotation = EulerRotation.Turn(part.Rotation, axis, angle);
            foreach (var model in part.Models)
            {
                model.Position = place;
                model.Rotation = rotation;
            }
        }

        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    /// <summary>Where a place gets when it is turned around another one.</summary>
    public static Vector3 Around(Vector3 center, Vector3 place, Vector3 axis, float angle) =>
        center + (place - center) * Matrix3.CreateFromAxisAngle(axis, angle);

    /// <summary>Where the drag takes something that was at a place when the button was pressed.</summary>
    public Vector3 Follow(Vector3 start) => _dragging && _target != null && _ring != null
        ? Around(_target.Position, start, _ring.Direction, TurnedRadians)
        : start + Offset;

    private void Turn(GizmoRing ring, Point point, int step)
    {
        _turn = ring.GetTurn(_pressPoint, point, _turn);
        TurnedDegrees = (int)Math.Round(_turn * 180 / Math.PI / step) * step;
    }

    /// <summary>
    /// The nearest place on a grid of the world, along the axes of a drag. Things that move together keep their
    /// distances, so for them the way is a number of whole steps.
    /// </summary>
    public static Vector3 Snap(MapManipulationTarget target, Vector3 position, MapDragAxis constraint, int step)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
        var origin = target.Parts.Any(part => part != target) ? target.Position : Vector3.Zero;
        var snapped = target.Position;
        foreach (var axis in constraint switch
                 {
                     MapDragAxis.X => [0],
                     MapDragAxis.Y => [1],
                     MapDragAxis.Z => [2],
                     MapDragAxis.XY => [0, 1],
                     MapDragAxis.YZ => [1, 2],
                     _ => (int[])[0, 2]
                 })
        {
            snapped[axis] = origin[axis] + MathF.Round((position[axis] - origin[axis]) / step) * step;
        }
        return snapped;
    }

    public static bool TryCalculatePlaneDrag(
        Vector3 initialPosition,
        Vector3 startRayOrigin,
        Vector3 startRayDirection,
        Vector3 currentRayOrigin,
        Vector3 currentRayDirection,
        Vector3 planeNormal,
        out Vector3 position)
    {
        position = initialPosition;
        if (!TryIntersectPlane(startRayOrigin, startRayDirection, initialPosition, planeNormal, out var start) ||
            !TryIntersectPlane(currentRayOrigin, currentRayDirection, initialPosition, planeNormal, out var current))
        {
            return false;
        }

        position = initialPosition + current - start;
        return IsFinite(position);
    }

    public static bool TryCalculateAxisDrag(
        Vector3 initialPosition,
        Vector3 startRayOrigin,
        Vector3 startRayDirection,
        Vector3 currentRayOrigin,
        Vector3 currentRayDirection,
        Vector3 axis,
        Vector3 fallbackPlaneNormal,
        out Vector3 position)
    {
        position = initialPosition;
        if (axis.LengthSquared < 0.000001f)
        {
            return false;
        }

        axis = Vector3.Normalize(axis);
        if (TryGetClosestAxisParameter(startRayOrigin, startRayDirection, initialPosition, axis, out var start) &&
            TryGetClosestAxisParameter(currentRayOrigin, currentRayDirection, initialPosition, axis, out var current))
        {
            position = initialPosition + axis * (current - start);
            return IsFinite(position);
        }

        if (!TryCalculatePlaneDrag(
                initialPosition,
                startRayOrigin,
                startRayDirection,
                currentRayOrigin,
                currentRayDirection,
                fallbackPlaneNormal,
                out var planePosition))
        {
            return false;
        }

        position = initialPosition + axis * Vector3.Dot(planePosition - initialPosition, axis);
        return IsFinite(position);
    }

    private bool TryCalculatePosition(
        Point point,
        OpenGL3DControl control,
        MapDragAxis constraint,
        out Vector3 position)
    {
        position = _target!.Position;
        if (!SelectionRaycaster.TryGetPickRay(_pressPoint, control, out var startOrigin, out var startDirection) ||
            !SelectionRaycaster.TryGetPickRay(point, control, out var currentOrigin, out var currentDirection))
        {
            return false;
        }

        var camera = control.Scene.Camera;
        var cameraNormal = camera.Target - camera.Position;
        if (cameraNormal.LengthSquared < 0.000001f)
        {
            cameraNormal = -Vector3.UnitZ;
        }
        else
        {
            cameraNormal = Vector3.Normalize(cameraNormal);
        }

        var axis = constraint switch
        {
            MapDragAxis.X => Vector3.UnitX,
            MapDragAxis.Y => Vector3.UnitY,
            MapDragAxis.Z => Vector3.UnitZ,
            _ => Vector3.Zero
        };
        if (axis != Vector3.Zero)
        {
            return TryCalculateAxisDrag(
                _target.Position,
                startOrigin,
                startDirection,
                currentOrigin,
                currentDirection,
                axis,
                cameraNormal,
                out position);
        }

        return TryCalculatePlaneDrag(
            _target.Position,
            startOrigin,
            startDirection,
            currentOrigin,
            currentDirection,
            constraint switch
            {
                MapDragAxis.XY => Vector3.UnitZ,
                MapDragAxis.YZ => Vector3.UnitX,
                _ => Vector3.UnitY
            },
            out position);
    }

    private static bool TryIntersectPlane(
        Vector3 rayOrigin,
        Vector3 rayDirection,
        Vector3 planePoint,
        Vector3 planeNormal,
        out Vector3 intersection)
    {
        intersection = Vector3.Zero;
        var denominator = Vector3.Dot(rayDirection, planeNormal);
        if (MathF.Abs(denominator) < 0.000001f)
        {
            return false;
        }

        var distance = Vector3.Dot(planePoint - rayOrigin, planeNormal) / denominator;
        // Behind the camera is where the pointer leaves the plane, for example above the horizon.
        if (!float.IsFinite(distance) || distance < 0)
        {
            return false;
        }

        intersection = rayOrigin + rayDirection * distance;
        return IsFinite(intersection);
    }

    private static bool TryGetClosestAxisParameter(
        Vector3 rayOrigin,
        Vector3 rayDirection,
        Vector3 axisOrigin,
        Vector3 axisDirection,
        out float parameter)
    {
        parameter = 0;
        var rayLengthSquared = rayDirection.LengthSquared;
        if (rayLengthSquared < 0.000001f)
        {
            return false;
        }

        rayDirection = Vector3.Normalize(rayDirection);
        var difference = rayOrigin - axisOrigin;
        var dot = Vector3.Dot(rayDirection, axisDirection);
        var denominator = 1.0f - dot * dot;
        if (MathF.Abs(denominator) < 0.000001f)
        {
            return false;
        }

        var rayProjection = Vector3.Dot(rayDirection, difference);
        var axisProjection = Vector3.Dot(axisDirection, difference);
        parameter = (axisProjection - dot * rayProjection) / denominator;
        return float.IsFinite(parameter);
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }
}
