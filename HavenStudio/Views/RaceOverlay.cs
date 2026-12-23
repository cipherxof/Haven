using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Views;

/// <summary>Draws the checkpoints of Race Mission over the viewport, and which of them can follow each other.</summary>
public sealed class RaceOverlay : Control
{
    private const double BadgeRadius = 11;
    private const double ArrowLength = 12;
    private const double ArrowWidth = 5;
    /// <summary>Arrows are moved to their right, so that the way back can have another line.</summary>
    private const double ArrowOffset = 3;
    /// <summary>For the lines of other checkpoints than the selected one.</summary>
    private const double FadedOpacity = 0.15;
    private static readonly IImmutableSolidColorBrush Shadow = new ImmutableSolidColorBrush(Color.Parse("#99000000"));
    private static readonly IImmutableSolidColorBrush Badge = new ImmutableSolidColorBrush(Color.Parse("#101113"));
    private static readonly IImmutableSolidColorBrush Red = new ImmutableSolidColorBrush(Color.Parse("#FF5A4F"));
    private static readonly IImmutableSolidColorBrush Blue = new ImmutableSolidColorBrush(Color.Parse("#4C8DFF"));
    private static readonly IImmutableSolidColorBrush Orange = new ImmutableSolidColorBrush(Color.Parse("#FF9F5A"));
    private static readonly IImmutableSolidColorBrush Green = new ImmutableSolidColorBrush(Color.Parse("#7EE081"));

    private MainWindowViewModel? _viewModel;
    private (Matrix4 Camera, IReadOnlyList<RaceLine> Lines, int Selected) _drawn;
    private Vector3[] _drawnCheckpoints = [];

    public RaceOverlay()
    {
        IsHitTestVisible = false;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel != null)
        {
            _viewModel.ViewportControl.ViewChanged -= OnViewChanged;
            _viewModel.MapEditor.PropertyChanged -= OnMapChanged;
        }
        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel != null)
        {
            _viewModel.ViewportControl.ViewChanged += OnViewChanged;
            _viewModel.MapEditor.PropertyChanged += OnMapChanged;
        }
    }

    private void OnMapChanged(object? sender, PropertyChangedEventArgs e) => OnViewChanged();

    private void OnViewChanged()
    {
        // Every frame ends here, so the lines are only drawn again when something moved.
        var (view, checkpoints) = GetView();
        if (view != _drawn || !checkpoints.SequenceEqual(_drawnCheckpoints))
        {
            InvalidateVisual();
        }
    }

    private ((Matrix4 Camera, IReadOnlyList<RaceLine> Lines, int Selected) View, Vector3[] Checkpoints) GetView()
    {
        if (_viewModel is not { IsMapSelected: true, MapEditor: { EffectsVisible: true, RaceLines.Count: > 0 } map })
        {
            return (default, []);
        }
        var camera = _viewModel.ViewportControl.Scene.Camera;
        return (
            (camera.GetViewMatrix() * camera.GetProjectionMatrix(), map.RaceLines, map.SelectedRaceCheckpoint),
            map.RaceCheckpointPositions.ToArray());
    }

    public override void Render(DrawingContext context)
    {
        (_drawn, _drawnCheckpoints) = GetView();
        if (_drawnCheckpoints.Length == 0)
        {
            return;
        }
        using var clip = context.PushClip(new Rect(Bounds.Size));
        var known = _drawn.Lines.ToHashSet();
        var lines = _drawn.Lines
            .Select(line => (Line: line, HasArrow: line.From == _drawn.Selected || !known.Contains(Reverse(line))))
            // A line that goes both ways is drawn once, and as an arrow if it starts at the selected checkpoint.
            .Where(entry => entry.HasArrow || entry.Line.From < entry.Line.To && entry.Line.To != _drawn.Selected)
            .GroupBy(entry => (IsClear: _drawn.Selected < 0 || entry.Line.From == _drawn.Selected, entry.Line.Kind))
            .OrderBy(group => group.Key);
        foreach (var group in lines)
        {
            using var layer = context.PushOpacity(group.Key.IsClear ? 1 : FadedOpacity);
            DrawLines(context, group.Key.Kind, group);
        }
        for (var number = 0; number < _drawnCheckpoints.Length; number++)
        {
            DrawBadge(context, number);
        }
    }

    private static RaceLine Reverse(RaceLine line) => new(line.To, line.From, line.Kind);

    private void DrawLines(DrawingContext context, RaceLineKind kind, IEnumerable<(RaceLine Line, bool HasArrow)> lines)
    {
        var (color, width, dashes) = kind switch
        {
            RaceLineKind.Link => (Orange, 2.0, new ImmutableDashStyle([4, 3], 0)),
            RaceLineKind.NextGoal => (Green, 2.0, null),
            RaceLineKind.FirstRedGoal => (Red, 4.0, null),
            _ => (Blue, 4.0, null)
        };
        var shape = new StreamGeometry();
        var arrows = new StreamGeometry();
        using (var path = shape.Open())
        using (var heads = arrows.Open())
        {
            foreach (var (line, hasArrow) in lines)
            {
                if (ScreenProjection.ProjectLine(
                        _drawn.Camera, Bounds.Size, _drawnCheckpoints[line.From], _drawnCheckpoints[line.To]) is not { } ends)
                {
                    continue;
                }
                var way = new Vector(ends.End.X - ends.Start.X, ends.End.Y - ends.Start.Y);
                if (way.Length < 2 * BadgeRadius + ArrowLength)
                {
                    continue;
                }
                way /= way.Length;
                var side = new Vector(-way.Y, way.X);
                var offset = hasArrow ? side * ArrowOffset : default;
                var end = ends.End + offset - way * BadgeRadius;
                path.BeginFigure(ends.Start + offset, isFilled: false);
                path.LineTo(hasArrow ? end - way * ArrowLength : end);
                path.EndFigure(isClosed: false);
                if (hasArrow)
                {
                    var foot = end - way * ArrowLength;
                    var half = side * (ArrowWidth + width / 2);
                    heads.BeginFigure(end, isFilled: true);
                    heads.LineTo(foot + half);
                    heads.LineTo(foot - half);
                    heads.EndFigure(isClosed: true);
                }
            }
        }
        context.DrawGeometry(null, new ImmutablePen(Shadow, width + 2.5), shape);
        context.DrawGeometry(null, new ImmutablePen(color, width, dashes), shape);
        context.DrawGeometry(color, new ImmutablePen(Shadow, 1), arrows);
    }

    private void DrawBadge(DrawingContext context, int number)
    {
        if (ScreenProjection.Project(_drawn.Camera, Bounds.Size, _drawnCheckpoints[number]) is not { } point)
        {
            return;
        }
        if (number == _drawn.Selected)
        {
            // The handles that move it are in the middle.
            point += new Vector(-2 * BadgeRadius, 2 * BadgeRadius);
        }
        var ring = number switch
        {
            _ when number == _drawn.Selected => Brushes.White,
            0 => Red,
            1 => Blue,
            _ => Orange
        };
        context.DrawEllipse(Badge, new ImmutablePen(ring, number == _drawn.Selected ? 3 : 2), point, BadgeRadius, BadgeRadius);
        var text = new FormattedText(
            number.ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, FontWeight.Bold), 12, Brushes.White);
        context.DrawText(text, new Avalonia.Point(point.X - text.Width / 2, point.Y - text.Height / 2));
    }
}
