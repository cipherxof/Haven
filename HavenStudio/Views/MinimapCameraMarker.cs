using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using HavenStudio.Services;

namespace HavenStudio.Views;

/// <summary>Draws the camera and what it looks at over a map image that fills the control as far as it fits.</summary>
public sealed class MinimapCameraMarker : Control
{
    public static readonly StyledProperty<MinimapCamera?> CameraProperty =
        AvaloniaProperty.Register<MinimapCameraMarker, MinimapCamera?>(nameof(Camera));
    public static readonly StyledProperty<double> AspectRatioProperty =
        AvaloniaProperty.Register<MinimapCameraMarker, double>(nameof(AspectRatio), 1);
    public static readonly StyledProperty<double> DotRadiusProperty =
        AvaloniaProperty.Register<MinimapCameraMarker, double>(nameof(DotRadius), 4.5);

    private static readonly Color MarkerColor = Color.Parse("#4C8DFF");
    private static readonly IBrush MarkerBrush = new SolidColorBrush(MarkerColor);

    static MinimapCameraMarker()
    {
        AffectsRender<MinimapCameraMarker>(CameraProperty, AspectRatioProperty, DotRadiusProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<MinimapCameraMarker>(false);
    }

    public MinimapCamera? Camera
    {
        get => GetValue(CameraProperty);
        set => SetValue(CameraProperty, value);
    }

    /// <summary>The width of the map image divided by its height.</summary>
    public double AspectRatio
    {
        get => GetValue(AspectRatioProperty);
        set => SetValue(AspectRatioProperty, value);
    }

    public double DotRadius
    {
        get => GetValue(DotRadiusProperty);
        set => SetValue(DotRadiusProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Camera is not { } camera || Bounds.Width < 1 || Bounds.Height < 1 || AspectRatio <= 0)
        {
            return;
        }

        var width = Math.Min(Bounds.Width, Bounds.Height * AspectRatio);
        var image = new Rect(Bounds.Size).CenterRect(new Rect(0, 0, width, width / AspectRatio));
        Draw(context, camera, image, DotRadius);
    }

    /// <param name="image">Where the picture of the map is.</param>
    public static void Draw(DrawingContext context, MinimapCamera camera, Rect image, double dotRadius)
    {
        if (!double.IsFinite(camera.U) || !double.IsFinite(camera.V))
        {
            return;
        }
        // Outside of the map, the marker waits at the edge.
        var isInside = camera is { U: >= 0 and <= 1, V: >= 0 and <= 1 };
        var center = new Point(
            image.X + Math.Clamp(camera.U, 0, 1) * image.Width,
            image.Y + Math.Clamp(camera.V, 0, 1) * image.Height);

        using var opacity = context.PushOpacity(isInside ? 1 : 0.55);
        if (camera.Angle is { } angle)
        {
            using var clip = context.PushClip(image);
            DrawView(context, center, angle, Math.Min(camera.ViewAngle, Math.PI * 0.9), dotRadius * 9);
        }
        context.DrawEllipse(MarkerBrush, new Pen(Brushes.White, dotRadius * 0.4), center, dotRadius, dotRadius);
    }

    private static void DrawView(DrawingContext context, Point center, double angle, double width, double length)
    {
        var start = center + new Vector(Math.Cos(angle - width / 2), Math.Sin(angle - width / 2)) * length;
        var end = center + new Vector(Math.Cos(angle + width / 2), Math.Sin(angle + width / 2)) * length;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(center, isFilled: true);
            path.LineTo(start);
            path.ArcTo(end, new Size(length, length), 0, isLargeArc: width > Math.PI, SweepDirection.Clockwise);
            path.EndFigure(isClosed: true);
        }
        var fill = new RadialGradientBrush
        {
            Center = new RelativePoint(center, RelativeUnit.Absolute),
            GradientOrigin = new RelativePoint(center, RelativeUnit.Absolute),
            RadiusX = new RelativeScalar(length, RelativeUnit.Absolute),
            RadiusY = new RelativeScalar(length, RelativeUnit.Absolute),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(190, MarkerColor.R, MarkerColor.G, MarkerColor.B), 0),
                new GradientStop(Color.FromArgb(25, MarkerColor.R, MarkerColor.G, MarkerColor.B), 1)
            ]
        };
        context.DrawGeometry(fill, null, geometry);
    }
}
