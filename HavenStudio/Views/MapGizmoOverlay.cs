using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia3DControl;
using HavenStudio.Editors;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Views;

/// <summary>
/// Draws the arrows and rings that move and turn the selected object over the viewport. The viewport handles the pointer.
/// </summary>
public sealed class MapGizmoOverlay : Control
{
    private const double HeadLength = 15;
    private const double HeadWidth = 6.5;
    private const double LabelDistance = 13;
    private const double GuideLength = 4000;

    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor TurnCursor = new(StandardCursorType.Hand);
    private static readonly IBrush Highlight = Brushes.White;
    private static readonly IBrush Shadow = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));

    private MainWindowViewModel? _viewModel;
    private (Avalonia.Point Center, Avalonia.Point? X, Avalonia.Point? Z, int Rings, int Turned)? _drawn;

    public MapGizmoOverlay()
    {
        IsHitTestVisible = false;
    }

    private OpenGL3DControl? Viewport => _viewModel?.ViewportControl;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel != null)
        {
            _viewModel.ViewportControl.ViewChanged -= OnViewChanged;
            _viewModel.MapEditor.GizmoChanged -= OnGizmoChanged;
            _viewModel.MapEditor.PropertyChanged -= OnMapChanged;
        }
        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel != null)
        {
            _viewModel.ViewportControl.ViewChanged += OnViewChanged;
            _viewModel.MapEditor.GizmoChanged += OnGizmoChanged;
            _viewModel.MapEditor.PropertyChanged += OnMapChanged;
        }
    }

    private void OnMapChanged(object? sender, PropertyChangedEventArgs e) => OnViewChanged();

    private void OnViewChanged()
    {
        // Every frame ends here, so only a gizmo that changed is drawn again.
        if (GetKey(GetGizmo()) != _drawn)
        {
            InvalidateVisual();
        }
    }

    private void OnGizmoChanged()
    {
        if (Viewport is { } viewport && _viewModel is { MapEditor: { } map })
        {
            viewport.Cursor = map.ActiveHandle switch
            {
                MapDragAxis.None => null,
                MapDragAxis.TurnX or MapDragAxis.TurnY or MapDragAxis.TurnZ => TurnCursor,
                _ => MoveCursor
            };
        }
        InvalidateVisual();
    }

    private MapGizmo? GetGizmo() =>
        _viewModel is { IsMapSelected: true, MapEditor: { } map } ? map.GetGizmo(_viewModel.ViewportControl) : null;

    private (Avalonia.Point, Avalonia.Point?, Avalonia.Point?, int, int)? GetKey(MapGizmo? gizmo) => gizmo == null
        ? null
        : (gizmo.Center, Tip(gizmo, MapDragAxis.X), Tip(gizmo, MapDragAxis.Z), gizmo.Rings.Count,
            _viewModel?.MapEditor.TurnedDegrees ?? 0);

    private static Avalonia.Point? Tip(MapGizmo gizmo, MapDragAxis axis) =>
        gizmo.Arrows.Where(arrow => arrow.Axis == axis).Select(arrow => (Avalonia.Point?)arrow.Tip).FirstOrDefault();

    public override void Render(DrawingContext context)
    {
        var gizmo = GetGizmo();
        _drawn = GetKey(gizmo);
        if (gizmo == null || _viewModel is not { MapEditor: { } map })
        {
            return;
        }

        using var clip = context.PushClip(new Rect(Bounds.Size));
        var active = map.ActiveHandle;
        if (map.HeldRing is { } held)
        {
            DrawTurn(context, gizmo.Center, held.Ring, held.Start, map.TurnedDegrees);
            return;
        }
        var isMoving = map.IsDraggingSelection;
        foreach (var ring in gizmo.Rings.Where(_ => !isMoving).OrderBy(ring => ring.Axis == active))
        {
            DrawRing(context, ring, ring.Axis == active);
        }
        foreach (var plane in gizmo.Planes.Where(plane => !isMoving || plane.Axis == active))
        {
            DrawPlane(context, plane, plane.Axis == active);
        }
        foreach (var arrow in gizmo.Arrows)
        {
            var isActive = Includes(active, arrow.Axis);
            using var opacity = context.PushOpacity(isMoving && !isActive ? 0.25 : 1);
            DrawArrow(context, gizmo.Center, arrow, arrow.Axis == active, isMoving && isActive);
        }
        var isFree = active == MapDragAxis.Ground;
        context.DrawEllipse(isFree ? Highlight : BrushOf("SecondaryTextBrush"), new Pen(Shadow, 2), gizmo.Center,
            MapGizmo.CenterRadius - 1.5, MapGizmo.CenterRadius - 1.5);
        if (isMoving)
        {
            DrawOffset(context, gizmo.Center, map.DragOffset);
        }
    }

    private void DrawArrow(DrawingContext context, Avalonia.Point center, GizmoArrow arrow, bool isActive, bool hasGuide)
    {
        var brush = isActive ? Highlight : BrushOf(arrow.Axis);
        var line = (Vector)(arrow.Tip - center);
        var direction = line / line.Length;
        var side = new Vector(-direction.Y, direction.X);
        if (hasGuide)
        {
            context.DrawLine(
                new Pen(BrushOf(arrow.Axis), 1) { DashStyle = DashStyle.Dash },
                center - direction * GuideLength,
                center + direction * GuideLength);
        }

        var neck = arrow.Tip - direction * Math.Min(HeadLength, line.Length * 0.6);
        context.DrawLine(new Pen(Shadow, 6, lineCap: PenLineCap.Round), arrow.Start, neck);
        context.DrawLine(new Pen(brush, isActive ? 4 : 3, lineCap: PenLineCap.Round), arrow.Start, neck);
        DrawPolygon(context, brush, new Pen(Shadow, 1.5), [arrow.Tip, neck + side * HeadWidth, neck - side * HeadWidth]);

        var label = Text(NameOf(arrow.Axis), brush, 12);
        var at = arrow.Tip + direction * LabelDistance;
        context.DrawText(label, new Avalonia.Point(at.X - label.Width / 2, at.Y - label.Height / 2));
    }

    private void DrawRing(DrawingContext context, GizmoRing ring, bool isActive)
    {
        var brush = isActive ? Highlight : BrushOf(ring.Axis);
        using (context.PushOpacity(isActive ? 0.6 : 0.3))
        {
            DrawLine(context, new Pen(brush, 1.5), ring.Back);
        }
        DrawLine(context, new Pen(Shadow, 4.5), ring.Front);
        DrawLine(context, new Pen(brush, isActive ? 3.5 : 2.5, lineCap: PenLineCap.Round), ring.Front);
    }

    /// <summary>Shows the ring that is held and how far it was turned.</summary>
    private void DrawTurn(DrawingContext context, Avalonia.Point center, GizmoRing ring, double start, int degrees)
    {
        var brush = BrushOf(ring.Axis);
        var turned = ring.GetArc(start, degrees * Math.PI / 180);
        using (context.PushOpacity(0.35))
        {
            DrawPolygon(context, brush, null, [center, .. turned]);
        }
        DrawRing(context, ring, isActive: false);
        context.DrawLine(new Pen(brush, 1.5) { DashStyle = DashStyle.Dash }, center, turned[0]);
        context.DrawLine(new Pen(Highlight, 2, lineCap: PenLineCap.Round), center, turned[^1]);
        context.DrawEllipse(Highlight, new Pen(Shadow, 1.5), turned[^1], 5, 5);
        DrawLabel(context, center, string.Create(CultureInfo.CurrentCulture, $"{NameOf(ring.Axis)} {degrees:+0;-0;0}°"));
    }

    private static void DrawLine(DrawingContext context, IPen pen, IReadOnlyList<Avalonia.Point> points)
    {
        if (points.Count > 1)
        {
            context.DrawGeometry(null, pen, new PolylineGeometry(points, isFilled: false));
        }
    }

    private void DrawPlane(DrawingContext context, GizmoPlane plane, bool isActive)
    {
        // A plane has the colour of the axis it does not move along.
        var color = BrushOf(plane.Axis switch
        {
            MapDragAxis.XY => "AxisZBrush",
            MapDragAxis.YZ => "AxisXBrush",
            _ => "AxisYBrush"
        });
        using var opacity = context.PushOpacity(isActive ? 0.95 : 0.55);
        DrawPolygon(context, isActive ? Highlight : color, new Pen(Shadow, 1), plane.Corners);
    }

    private void DrawOffset(DrawingContext context, Avalonia.Point center, Vector3 offset)
    {
        var parts = new[] { ("X", offset.X), ("Y", offset.Y), ("Z", offset.Z) }
            .Where(part => MathF.Abs(part.Item2) >= 0.5f)
            .Select(part => string.Create(CultureInfo.CurrentCulture, $"{part.Item1} {part.Item2:+#,0;-#,0}"));
        DrawLabel(context, center, string.Join("   ", parts));
    }

    private void DrawLabel(DrawingContext context, Avalonia.Point center, string label)
    {
        if (label.Length == 0)
        {
            return;
        }
        var text = Text(label, BrushOf("AppTextBrush"), 13);
        var box = new Rect(center.X + 22, center.Y + 22, text.Width + 18, text.Height + 10);
        context.DrawRectangle(BrushOf("FloatingBackgroundBrush"), new Pen(BrushOf("InputBorderBrush"), 1), box, 7, 7);
        context.DrawText(text, new Avalonia.Point(box.X + 9, box.Y + 5));
    }

    private static void DrawPolygon(DrawingContext context, IBrush fill, IPen? pen, IReadOnlyList<Avalonia.Point> points)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(points[0], isFilled: true);
            foreach (var point in points.Skip(1))
            {
                path.LineTo(point);
            }
            path.EndFigure(isClosed: true);
        }
        context.DrawGeometry(fill, pen, geometry);
    }

    private static FormattedText Text(string text, IBrush brush, double size) => new(
        text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), size, brush);

    private static bool Includes(MapDragAxis handle, MapDragAxis axis) => handle == axis || handle switch
    {
        MapDragAxis.Ground => axis is MapDragAxis.X or MapDragAxis.Z,
        MapDragAxis.XY => axis is MapDragAxis.X or MapDragAxis.Y,
        MapDragAxis.YZ => axis is MapDragAxis.Y or MapDragAxis.Z,
        _ => false
    };

    private static string NameOf(MapDragAxis handle) => handle switch
    {
        MapDragAxis.X or MapDragAxis.TurnX => "X",
        MapDragAxis.Y or MapDragAxis.TurnY => "Y",
        _ => "Z"
    };

    private IBrush BrushOf(MapDragAxis axis) => BrushOf($"Axis{NameOf(axis)}Brush");

    private IBrush BrushOf(string key) => this.FindResource(key) as IBrush ?? Brushes.Gray;
}
