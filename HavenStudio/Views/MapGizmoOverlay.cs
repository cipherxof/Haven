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

/// <summary>Draws the arrows that move the selected object over the viewport. The viewport handles the pointer.</summary>
public sealed class MapGizmoOverlay : Control
{
    private const double HeadLength = 15;
    private const double HeadWidth = 6.5;
    private const double LabelDistance = 13;
    private const double GuideLength = 4000;

    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly IBrush Highlight = Brushes.White;
    private static readonly IBrush Shadow = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));

    private MainWindowViewModel? _viewModel;
    private (Avalonia.Point Center, Avalonia.Point? X, Avalonia.Point? Z)? _drawn;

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
        // Every frame ends here, so only a gizmo that moved is drawn again.
        if (GetKey(GetGizmo()) != _drawn)
        {
            InvalidateVisual();
        }
    }

    private void OnGizmoChanged()
    {
        if (Viewport is { } viewport && _viewModel is { MapEditor: { } map })
        {
            viewport.Cursor = map.ActiveHandle == MapDragAxis.None ? null : MoveCursor;
        }
        InvalidateVisual();
    }

    private MapGizmo? GetGizmo() =>
        _viewModel is { IsMapSelected: true, MapEditor: { } map } ? map.GetGizmo(_viewModel.ViewportControl) : null;

    private static (Avalonia.Point, Avalonia.Point?, Avalonia.Point?)? GetKey(MapGizmo? gizmo) => gizmo == null
        ? null
        : (gizmo.Center, Tip(gizmo, MapDragAxis.X), Tip(gizmo, MapDragAxis.Z));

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
        var isMoving = map.IsMovingSelection;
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
        var brush = isActive ? Highlight : BrushOf($"Axis{arrow.Axis}Brush");
        var line = (Vector)(arrow.Tip - center);
        var direction = line / line.Length;
        var side = new Vector(-direction.Y, direction.X);
        if (hasGuide)
        {
            context.DrawLine(
                new Pen(BrushOf($"Axis{arrow.Axis}Brush"), 1) { DashStyle = DashStyle.Dash },
                center - direction * GuideLength,
                center + direction * GuideLength);
        }

        var neck = arrow.Tip - direction * Math.Min(HeadLength, line.Length * 0.6);
        context.DrawLine(new Pen(Shadow, 6, lineCap: PenLineCap.Round), arrow.Start, neck);
        context.DrawLine(new Pen(brush, isActive ? 4 : 3, lineCap: PenLineCap.Round), arrow.Start, neck);
        DrawPolygon(context, brush, new Pen(Shadow, 1.5), [arrow.Tip, neck + side * HeadWidth, neck - side * HeadWidth]);

        var label = Text(arrow.Axis.ToString(), brush, 12);
        var at = arrow.Tip + direction * LabelDistance;
        context.DrawText(label, new Avalonia.Point(at.X - label.Width / 2, at.Y - label.Height / 2));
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
        var text = Text(string.Join("   ", parts), BrushOf("AppTextBrush"), 13);
        if (text.Width < 1)
        {
            return;
        }
        var box = new Rect(center.X + 22, center.Y + 22, text.Width + 18, text.Height + 10);
        context.DrawRectangle(BrushOf("FloatingBackgroundBrush"), new Pen(BrushOf("InputBorderBrush"), 1), box, 7, 7);
        context.DrawText(text, new Avalonia.Point(box.X + 9, box.Y + 5));
    }

    private static void DrawPolygon(DrawingContext context, IBrush fill, IPen pen, IReadOnlyList<Avalonia.Point> points)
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

    private IBrush BrushOf(string key) => this.FindResource(key) as IBrush ?? Brushes.Gray;
}
