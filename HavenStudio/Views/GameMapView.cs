using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace HavenStudio.Views;

/// <summary>
/// The map of a stage with the signs of the game and the spawns. A click on one of them goes there. The wheel zooms, and
/// dragging moves the map. The signs grow less than the map, so that those close together come apart.
/// </summary>
public sealed class GameMapView : Control
{
    public static readonly DirectProperty<GameMapView, bool> IsZoomedProperty =
        AvaloniaProperty.RegisterDirect<GameMapView, bool>(nameof(IsZoomed), view => view.IsZoomed);

    private const double LargestZoom = 10;
    private const double ZoomStep = 1.25;
    /// <summary>A pointer that moves less than this has not been dragged.</summary>
    private const double ClickDistance = 4;
    /// <summary>How far beside a small sign a click still counts.</summary>
    private const double ClickMargin = 3;
    private const double Gap = 24;
    private const double SmallestScale = 0.75;
    private const double LargestScale = 1.25;
    /// <summary>How much larger the signs get when the map is zoomed.</summary>
    private const double LargestGrowth = 1.7;
    private const double FaintFloor = 0.3;

    private static readonly IImmutableSolidColorBrush Ground = new ImmutableSolidColorBrush(Color.Parse("#1A1C20"));
    private static readonly IImmutableSolidColorBrush LabelBack = new ImmutableSolidColorBrush(Color.Parse("#F0101113"));
    private static readonly IImmutableSolidColorBrush MutedText = new ImmutableSolidColorBrush(Color.Parse("#A6A9B0"));
    private static readonly ImmutablePen Edge = new(new ImmutableSolidColorBrush(Color.Parse("#2B2E34")));
    private static readonly ImmutablePen HoverRing = new(Brushes.White, 1.5);
    private static readonly ImmutablePen SelectedRing = new(Brushes.White, 2.5);

    private MinimapWindowViewModel? _map;
    private double _zoom = 1;
    /// <summary>How far the middle of the map is from the middle of the control.</summary>
    private Vector _offset;
    private Point? _pressed;
    private Vector _offsetWhenPressed;
    private bool _isDragged;
    private StandardCursorType _cursorShape = StandardCursorType.Arrow;

    public GameMapView()
    {
        ClipToBounds = true;
    }

    public bool IsZoomed => _zoom > 1;

    public void ShowAll() => SetView(1, default);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_map != null)
        {
            _map.MapChanged -= InvalidateVisual;
        }
        _map = DataContext as MinimapWindowViewModel;
        if (_map != null)
        {
            _map.MapChanged += InvalidateVisual;
        }
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_map != null)
        {
            _map.MapChanged -= InvalidateVisual;
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        SetView(_zoom, _offset);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed)
        {
            _pressed = point.Position;
            _offsetWhenPressed = _offset;
            _isDragged = false;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_pressed is { } start)
        {
            _isDragged |= ((Vector)(point - start)).Length >= ClickDistance;
            if (_isDragged)
            {
                SetView(_zoom, _offsetWhenPressed + (point - start));
            }
        }
        if (_map != null)
        {
            _map.Hovered = _isDragged ? null : FindPlace(point);
        }
        UpdateCursor();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var isClick = _pressed != null && !_isDragged && e.InitialPressMouseButton == MouseButton.Left;
        EndDrag();
        e.Pointer.Capture(null);
        if (isClick && FindPlace(e.GetPosition(this)) is { } place)
        {
            _map?.Show(place);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_map != null)
        {
            _map.Hovered = null;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var zoom = Math.Clamp(_zoom * Math.Pow(ZoomStep, e.Delta.Y), 1, LargestZoom);
        // What is under the pointer stays there.
        var pointer = e.GetPosition(this) - new Point(Bounds.Width / 2, Bounds.Height / 2);
        SetView(zoom, pointer - (pointer - _offset) * (zoom / _zoom));
        e.Handled = true;
    }

    private void EndDrag()
    {
        _pressed = null;
        _isDragged = false;
        UpdateCursor();
    }

    private void UpdateCursor()
    {
        var shape = _isDragged ? StandardCursorType.SizeAll
            : _map?.Hovered != null ? StandardCursorType.Hand
            : StandardCursorType.Arrow;
        if (shape != _cursorShape)
        {
            _cursorShape = shape;
            Cursor = new Cursor(shape);
        }
    }

    private void SetView(double zoom, Vector offset)
    {
        var wasZoomed = IsZoomed;
        _zoom = zoom;
        // The map cannot be pushed out of the window.
        var size = FittingSize * zoom;
        var room = new Size(Math.Max(0, size.Width - Bounds.Width + 2 * Gap), Math.Max(0, size.Height - Bounds.Height + 2 * Gap)) / 2;
        _offset = new Vector(Math.Clamp(offset.X, -room.Width, room.Width), Math.Clamp(offset.Y, -room.Height, room.Height));
        RaisePropertyChanged(IsZoomedProperty, wasZoomed, IsZoomed);
        InvalidateVisual();
    }

    /// <summary>The size of the map without zoom.</summary>
    private Size FittingSize
    {
        get
        {
            var ratio = _map?.AspectRatio ?? 1;
            var width = Math.Max(1, Math.Min(Bounds.Width - 2 * Gap, (Bounds.Height - 2 * Gap) * ratio));
            return new Size(width, width / ratio);
        }
    }

    private Rect MapArea
    {
        get
        {
            var size = FittingSize * _zoom;
            return new Rect(
                (Bounds.Width - size.Width) / 2 + _offset.X, (Bounds.Height - size.Height) / 2 + _offset.Y, size.Width, size.Height);
        }
    }

    private double SignScale =>
        Math.Clamp(FittingSize.Height / MapSignPainter.MapHeight, SmallestScale, LargestScale) *
        Math.Min(Math.Sqrt(_zoom), LargestGrowth);

    private Point? Project(MapPlace place)
    {
        if (_map?.Plane is not { } plane)
        {
            return null;
        }
        var area = MapArea;
        var point = new Point(
            area.X + plane.U(place.Marker.X) * area.Width,
            area.Y + plane.V(place.Marker.Z) * area.Height);
        return double.IsFinite(point.X) && double.IsFinite(point.Y) ? point : null;
    }

    /// <summary>The place under a point. A small spawn can be on a large sign, so the one whose middle is nearest wins.</summary>
    internal MapPlace? FindPlace(Point point) => (_map?.Places ?? [])
        .Select(place => (Place: place, Distance: Project(place) is { } middle ? ((Vector)(middle - point)).Length : double.MaxValue))
        .Where(entry => entry.Distance <= MapSignPainter.GetRadius(entry.Place.Sign) * SignScale + ClickMargin)
        .OrderBy(entry => entry.Distance)
        .Select(entry => entry.Place)
        .FirstOrDefault();

    internal Point? FindPoint(MapPlace place) => Project(place);

    public override void Render(DrawingContext context)
    {
        // Without a fill, the pointer would only be noticed over the map.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_map is not { Plane: not null } map)
        {
            return;
        }
        var area = MapArea;
        context.DrawRectangle(Ground, Edge, area);
        foreach (var level in map.Levels.Where(level => level != map.SelectedLevel))
        {
            using var faint = context.PushOpacity(FaintFloor);
            context.DrawImage(level.Image, area);
        }
        if (map.SelectedLevel is { } selected)
        {
            context.DrawImage(selected.Image, area);
        }

        if (map.Camera is { } camera)
        {
            MinimapCameraMarker.Draw(context, camera, area, 6 * SignScale);
        }
        foreach (var place in map.Places)
        {
            Draw(context, place);
        }
        if (map.Places.LastOrDefault(place => place.Marker == map.SelectedMarker) is { } shown)
        {
            DrawRing(context, shown, SelectedRing);
        }
        if (map.Hovered is { } hovered)
        {
            // It can be below others, or belong to spawns that are hidden.
            Draw(context, hovered);
            DrawRing(context, hovered, HoverRing);
            DrawLabel(context, hovered);
        }
    }

    private void Draw(DrawingContext context, MapPlace place)
    {
        if (Project(place) is not { } center)
        {
            return;
        }
        if (place.Sign is { } sign)
        {
            MapSignPainter.DrawSign(context, this, sign, place.Number, center, SignScale);
        }
        else
        {
            MapSignPainter.DrawSpawn(context, place.Side, place.IsRespawn, center, SignScale);
        }
    }

    private void DrawRing(DrawingContext context, MapPlace place, IPen pen)
    {
        if (Project(place) is { } center)
        {
            var radius = MapSignPainter.GetRadius(place.Sign) * SignScale + 4;
            context.DrawEllipse(null, pen, center, radius, radius);
        }
    }

    private void DrawLabel(DrawingContext context, MapPlace place)
    {
        if (Project(place) is not { } center)
        {
            return;
        }
        var name = CreateText(place.Name, 13.5, FontWeight.SemiBold, Brushes.White);
        var marker = CreateText(place.MarkerName, 12, FontWeight.Normal, MutedText);
        var size = new Size(Math.Max(name.Width, marker.Width) + 20, name.Height + marker.Height + 14);
        var distance = MapSignPainter.GetRadius(place.Sign) * SignScale + 9;
        var left = center.X + distance + size.Width <= Bounds.Width ? center.X + distance : center.X - distance - size.Width;
        var corner = new Point(
            Math.Clamp(left, 0, Math.Max(0, Bounds.Width - size.Width)),
            Math.Clamp(center.Y - size.Height / 2, 0, Math.Max(0, Bounds.Height - size.Height)));
        context.DrawRectangle(LabelBack, Edge, new RoundedRect(new Rect(corner, size), 6));
        context.DrawText(name, corner + new Vector(10, 6));
        context.DrawText(marker, corner + new Vector(10, 8 + name.Height));
    }

    private FormattedText CreateText(string text, double size, FontWeight weight, IBrush brush) => new(
        text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, weight), size, brush);
}
