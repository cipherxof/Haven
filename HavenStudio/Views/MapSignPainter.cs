using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using HavenStudio.Editors.GcxEditing;

namespace HavenStudio.Views;

/// <summary>
/// Draws the signs of the full map of the game. Their shapes, colours and sizes are those of its layout second_map.la2,
/// which counts in pixels of a map that is 512 high.
/// </summary>
internal static class MapSignPainter
{
    /// <summary>The height of the map that the sizes are for.</summary>
    public const double MapHeight = 512;

    /// <summary>The largest sign with its ring and tip.</summary>
    public const double PinHeight = 74;
    /// <summary>How far the tip of a pin is below its sign.</summary>
    public const double PinTipLength = 16;
    /// <summary>The ring around the sign of a selected pin.</summary>
    public const double PinRing = 4;

    private const double PinTipWidth = 7;
    private const double SpawnRadius = 3.6;

    private static readonly Typeface NumberFont = new("fonts:Inter#Inter", weight: FontWeight.ExtraBold);
    private static readonly Color Red = Color.Parse("#F95944");
    private static readonly Color Blue = Color.Parse("#4568FF");
    private static readonly Color Yellow = Color.Parse("#FFC800");
    private static readonly Color Neutral = Color.Parse("#A8A8A8");
    private static readonly IImmutableSolidColorBrush Back = new ImmutableSolidColorBrush(Color.Parse("#DB000000"));
    private static readonly IImmutableSolidColorBrush Ink = new ImmutableSolidColorBrush(Color.Parse("#FF101010"));
    private static readonly IImmutableSolidColorBrush DarkGreen = new ImmutableSolidColorBrush(Color.Parse("#143200"));
    private static readonly IImmutableSolidColorBrush Green = new ImmutableSolidColorBrush(Color.Parse("#78C800"));
    private static readonly IImmutableSolidColorBrush DarkBrown = new ImmutableSolidColorBrush(Color.Parse("#3C1E00"));
    private static readonly IImmutableSolidColorBrush Duck = new ImmutableSolidColorBrush(Yellow);
    private static readonly IImmutableSolidColorBrush Beak = new ImmutableSolidColorBrush(Color.Parse("#E07B00"));

    /// <summary>How far a sign reaches from its middle.</summary>
    public static double GetRadius(MapSign? sign) => sign switch
    {
        null => SpawnRadius,
        MapSign.RedTerminal or MapSign.BlueTerminal => 26,
        MapSign.Base or MapSign.Bomb => 16,
        MapSign.RedGoal or MapSign.BlueGoal => 15,
        _ => 13
    };

    /// <param name="scale">The size of a pixel of the game.</param>
    public static void DrawSign(
        DrawingContext context, MapSign sign, int? number, Point center, double scale)
    {
        using var place = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(center.X, center.Y));
        switch (sign)
        {
            case MapSign.RedTerminal:
                DrawTerminal(context, Red);
                break;
            case MapSign.BlueTerminal:
                DrawTerminal(context, Blue);
                break;
            case MapSign.Base:
                DrawBase(context, number);
                break;
            case MapSign.RedGoal:
                DrawGoal(context, Red);
                break;
            case MapSign.BlueGoal:
                DrawGoal(context, Blue);
                break;
            case MapSign.Kerotan:
                DrawKerotan(context);
                break;
            case MapSign.GaKo:
                DrawGaKo(context);
                break;
            case MapSign.Bomb:
                DrawBomb(context);
                break;
        }
    }

    /// <summary>Draws a sign as the head of a pin into a square. The tip is in the middle of the lower edge.</summary>
    public static void DrawPin(DrawingContext context, MapSign sign, int? number, bool isSelected, double size)
    {
        var scale = size / PinHeight;
        var radius = GetRadius(sign);
        var toTip = radius + PinTipLength;
        var head = new Point(size / 2, size - toTip * scale);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(head.X, head.Y)))
        {
            var tip = new StreamGeometry();
            using (var path = tip.Open())
            {
                // It starts behind the sign.
                path.BeginFigure(new Point(-PinTipWidth, radius * 0.8), isFilled: true);
                path.LineTo(new Point(PinTipWidth, radius * 0.8));
                path.LineTo(new Point(0, toTip));
                path.EndFigure(isClosed: true);
            }
            context.DrawGeometry(isSelected ? Brushes.White : Back, null, tip);
            if (isSelected)
            {
                context.DrawEllipse(Back, new ImmutablePen(Brushes.White, 2.5), default, radius + 2.5, radius + 2.5);
            }
        }
        DrawSign(context, sign, number, head, scale);
    }

    /// <summary>The game does not show spawns. They get the colours that it has for the players of a team.</summary>
    public static void DrawSpawn(DrawingContext context, SpawnSide? side, bool isRespawn, Point center, double scale)
    {
        var color = new ImmutableSolidColorBrush(side switch
        {
            SpawnSide.A => Red,
            SpawnSide.B => Blue,
            SpawnSide.Snake => Yellow,
            _ => Colors.White
        });
        var radius = SpawnRadius * scale;
        if (isRespawn)
        {
            context.DrawEllipse(null, new ImmutablePen(Back, radius * 0.95), center, radius * 0.8, radius * 0.8);
            context.DrawEllipse(null, new ImmutablePen(color, radius * 0.5), center, radius * 0.8, radius * 0.8);
        }
        else
        {
            context.DrawEllipse(color, new ImmutablePen(Back, radius * 0.3), center, radius, radius);
        }
    }

    private static void DrawTerminal(DrawingContext context, Color color)
    {
        var brush = new ImmutableSolidColorBrush(color);
        context.DrawGeometry(Back, null, Diamond(default, 18.5));
        context.DrawGeometry(
            new ImmutableSolidColorBrush(color, 0.5), new ImmutablePen(brush, 2.2), Diamond(default, 14.2));
        var pen = new ImmutablePen(brush, 1.3);
        foreach (var (x, y) in new[] { (0, 0), (-1, -1), (1, -1), (-1, 1), (1, 1), (-2, 0), (2, 0), (0, -2), (0, 2) })
        {
            var point = new Point(x * 3.9, y * 3.9);
            context.DrawLine(pen, point - new Vector(1.7, 0), point + new Vector(1.7, 0));
            context.DrawLine(pen, point - new Vector(0, 1.7), point + new Vector(0, 1.7));
        }
        foreach (var side in new[] { new Point(0, -22), new Point(22, 0), new Point(0, 22), new Point(-22, 0) })
        {
            context.DrawGeometry(brush, new ImmutablePen(Back, 1), Diamond(side, 5));
        }
    }

    private static void DrawBase(DrawingContext context, int? number)
    {
        var brush = new ImmutableSolidColorBrush(Neutral);
        context.DrawEllipse(Back, null, default, 16.5, 16.5);
        context.DrawEllipse(null, new ImmutablePen(brush, 1.8), default, 14, 14);
        context.DrawEllipse(brush, null, default, 11, 11);
        if (number == null)
        {
            return;
        }
        var text = new FormattedText(
            number.Value.ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            NumberFont, 16, Ink);
        context.DrawText(text, new Point(-text.Width / 2, -text.Height / 2));
    }

    private static void DrawGoal(DrawingContext context, Color color)
    {
        var brush = new ImmutableSolidColorBrush(color);
        context.DrawEllipse(Back, null, default, 15, 15);
        context.DrawEllipse(null, new ImmutablePen(brush, 1.8), default, 12.8, 12.8);
        context.DrawEllipse(new ImmutableSolidColorBrush(color, 0.6), null, default, 9.5, 9.5);
        context.DrawEllipse(brush, null, default, 4, 4);
    }

    /// <summary>A frog from the front.</summary>
    private static void DrawKerotan(DrawingContext context)
    {
        foreach (var (brush, more) in new[] { (DarkGreen, 1.6), (Green, 0.0) })
        {
            context.DrawEllipse(brush, null, new Point(0, 2.5), 11 + more, 7.2 + more);
            context.DrawEllipse(brush, null, new Point(-6, -5), 4.3 + more, 4.3 + more);
            context.DrawEllipse(brush, null, new Point(6, -5), 4.3 + more, 4.3 + more);
        }
        var pen = new ImmutablePen(DarkGreen, 1.5, lineCap: PenLineCap.Round);
        foreach (var x in new[] { -6, 6 })
        {
            context.DrawEllipse(DarkGreen, null, new Point(x, -5), 2.1, 2.1);
        }
        context.DrawGeometry(null, pen, Curve(new Point(-8, 2), new Point(0, 8.5), new Point(8, 2)));
    }

    /// <summary>A duck from the front.</summary>
    private static void DrawGaKo(DrawingContext context)
    {
        context.DrawEllipse(DarkBrown, null, default, 12.4, 10.6);
        context.DrawEllipse(Duck, null, default, 10.8, 9);
        foreach (var x in new[] { -5.6, 5.6 })
        {
            context.DrawEllipse(DarkBrown, null, new Point(x, -2.6), 1.6, 1.9);
        }
        context.DrawEllipse(Beak, new ImmutablePen(DarkBrown, 1.1), new Point(0, 2.6), 5.4, 3);
        context.DrawGeometry(
            null, new ImmutablePen(DarkBrown, 1.1), Curve(new Point(-5.2, 2.4), new Point(0, 4.2), new Point(5.2, 2.4)));
    }

    private static void DrawBomb(DrawingContext context)
    {
        context.DrawEllipse(Back, null, default, 16, 16);
        context.DrawEllipse(null, new ImmutablePen(Brushes.White, 1.6), default, 11, 11);
        context.DrawEllipse(null, new ImmutablePen(Brushes.White, 3.6), default, 4.6, 4.6);
        var pen = new ImmutablePen(Brushes.White, 1.6);
        foreach (var way in new[] { new Vector(0, -1), new Vector(1, 0), new Vector(0, 1), new Vector(-1, 0) })
        {
            var middle = new Point(0, 0) + way * 14;
            var half = new Vector(-way.Y, way.X) * 5;
            context.DrawLine(pen, middle - half, middle + half);
        }
    }

    private static StreamGeometry Diamond(Point center, double radius)
    {
        var shape = new StreamGeometry();
        using var path = shape.Open();
        path.BeginFigure(center + new Vector(0, -radius), isFilled: true);
        path.LineTo(center + new Vector(radius, 0));
        path.LineTo(center + new Vector(0, radius));
        path.LineTo(center + new Vector(-radius, 0));
        path.EndFigure(isClosed: true);
        return shape;
    }

    private static StreamGeometry Curve(Point start, Point control, Point end)
    {
        var shape = new StreamGeometry();
        using var path = shape.Open();
        path.BeginFigure(start, isFilled: false);
        path.QuadraticBezierTo(control, end);
        path.EndFigure(isClosed: false);
        return shape;
    }
}

/// <summary>The sign of a place as a small picture in a list.</summary>
public sealed class MapSignIcon : Control
{
    public static readonly StyledProperty<MapSign?> SignProperty = AvaloniaProperty.Register<MapSignIcon, MapSign?>(nameof(Sign));
    public static readonly StyledProperty<int?> NumberProperty = AvaloniaProperty.Register<MapSignIcon, int?>(nameof(Number));
    public static readonly StyledProperty<SpawnSide?> SideProperty = AvaloniaProperty.Register<MapSignIcon, SpawnSide?>(nameof(Side));
    public static readonly StyledProperty<bool> IsRespawnProperty = AvaloniaProperty.Register<MapSignIcon, bool>(nameof(IsRespawn));

    static MapSignIcon() => AffectsRender<MapSignIcon>(SignProperty, NumberProperty, SideProperty, IsRespawnProperty);

    /// <summary>Null for a spawn.</summary>
    public MapSign? Sign { get => GetValue(SignProperty); set => SetValue(SignProperty, value); }
    public int? Number { get => GetValue(NumberProperty); set => SetValue(NumberProperty, value); }
    public SpawnSide? Side { get => GetValue(SideProperty); set => SetValue(SideProperty, value); }
    public bool IsRespawn { get => GetValue(IsRespawnProperty); set => SetValue(IsRespawnProperty, value); }

    public override void Render(DrawingContext context)
    {
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        if (Sign is { } sign)
        {
            var scale = Math.Min(Bounds.Width, Bounds.Height) / 2 / MapSignPainter.GetRadius(sign);
            MapSignPainter.DrawSign(context, sign, Number, center, scale);
        }
        else
        {
            MapSignPainter.DrawSpawn(context, Side, IsRespawn, center, 1.4);
        }
    }
}
