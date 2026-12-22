using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using HavenStudio.Editors;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Views;

/// <summary>
/// Outlines the selected collision and the face under the pointer, and says what that face is. The lines are drawn over
/// everything, so that a selection can be found behind walls.
/// </summary>
public sealed class CollisionOverlay : Control
{
    private const double LabelOffset = 18;
    private const double LabelPadding = 9;
    private const double LineHeight = 17;

    private static readonly IPen Shadow = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(190, 0, 0, 0)), 4.5);
    private static readonly IPen PrimPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(170, 255, 255, 255)), 1.5);
    private static readonly IPen FacePen = new ImmutablePen(Brushes.White.ToImmutable(), 2.5);
    private static readonly IPen HoverPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(255, 214, 10)), 2.5);
    private static readonly IBrush LabelBackground = new ImmutableSolidColorBrush(Color.FromArgb(235, 22, 24, 28));
    private static readonly IBrush LabelText = new ImmutableSolidColorBrush(Color.FromRgb(236, 238, 242));
    private static readonly IBrush MutedText = new ImmutableSolidColorBrush(Color.FromRgb(160, 166, 178));

    private MainWindowViewModel? _viewModel;
    private Matrix4 _drawnCamera;

    public CollisionOverlay()
    {
        IsHitTestVisible = false;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel != null)
        {
            _viewModel.ViewportControl.ViewChanged -= OnViewChanged;
            _viewModel.CollisionEditor.HighlightChanged -= InvalidateVisual;
            _viewModel.MapEditor.PropertyChanged -= OnMapChanged;
        }
        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel != null)
        {
            _viewModel.ViewportControl.ViewChanged += OnViewChanged;
            _viewModel.CollisionEditor.HighlightChanged += InvalidateVisual;
            _viewModel.MapEditor.PropertyChanged += OnMapChanged;
        }
    }

    private void OnMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapEditorViewModel.CollisionVisible))
        {
            InvalidateVisual();
        }
    }

    private void OnViewChanged()
    {
        // Every frame ends here, so the lines are only drawn again when the camera moved.
        if (GetCamera() != _drawnCamera)
        {
            // Another face may be under the pointer now, or none.
            _viewModel?.CollisionEditor.ClearHover();
            InvalidateVisual();
        }
    }

    private Matrix4 GetCamera() =>
        _viewModel?.ViewportControl.Scene.Camera is { } camera
            ? camera.GetViewMatrix() * camera.GetProjectionMatrix()
            : default;

    public override void Render(DrawingContext context)
    {
        _drawnCamera = GetCamera();
        if (_viewModel is not { IsMapSelected: true, MapEditor.CollisionVisible: true, CollisionEditor: { } editor })
        {
            return;
        }

        using var clip = context.PushClip(new Rect(Bounds.Size));
        var prim = editor.SelectedPrimOutline;
        Draw(context, PrimPen, prim);
        Draw(context, FacePen, editor.SelectedFaceOutline);
        if (editor.Hover is { } hover)
        {
            Draw(context, HoverPen, hover.Outline);
            DrawLabel(context, hover);
        }
    }

    private void Draw(DrawingContext context, IPen pen, IReadOnlyList<(Vector3 Start, Vector3 End)> lines)
    {
        var projected = lines
            .Select(line => ScreenProjection.ProjectLine(_drawnCamera, Bounds.Size, line.Start, line.End))
            .OfType<(Point Start, Point End)>()
            .ToArray();
        // All shadows first, so that they do not cover the neighbouring lines.
        foreach (var (start, end) in projected)
        {
            context.DrawLine(Shadow, start, end);
        }
        foreach (var (start, end) in projected)
        {
            context.DrawLine(pen, start, end);
        }
    }

    private void DrawLabel(DrawingContext context, CollisionHover hover)
    {
        var lines = new[]
        {
            Text(hover.Kind, LabelText, 13.5, FontWeight.SemiBold),
            Text(hover.Flags, LabelText, 12, FontWeight.Normal),
            Text(hover.Source, MutedText, 12, FontWeight.Normal)
        };
        const double swatch = 17;
        var size = new Size(
            Math.Max(lines[0].Width + swatch, lines.Max(line => line.Width)) + 2 * LabelPadding,
            lines.Length * LineHeight + 2 * LabelPadding - 2);
        // Below and right of the pointer, or on the other side where that would leave the viewport.
        var at = new Point(hover.Pointer.X + LabelOffset, hover.Pointer.Y + LabelOffset);
        if (at.X + size.Width > Bounds.Width)
        {
            at = at.WithX(hover.Pointer.X - LabelOffset - size.Width);
        }
        if (at.Y + size.Height > Bounds.Height)
        {
            at = at.WithY(hover.Pointer.Y - LabelOffset - size.Height);
        }

        context.DrawRectangle(LabelBackground, null, new Rect(at, size), 7, 7);
        var origin = at + new Point(LabelPadding, LabelPadding - 1);
        context.DrawRectangle(hover.Color, null, new Rect(origin.X, origin.Y + 3, 11, 11), 3, 3);
        for (var index = 0; index < lines.Length; index++)
        {
            context.DrawText(lines[index], origin + new Point(index == 0 ? swatch : 0, index * LineHeight));
        }
    }

    private static FormattedText Text(string text, IBrush brush, double size, FontWeight weight) => new(
        text,
        CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight,
        new Typeface(FontFamily.Default, FontStyle.Normal, weight),
        size,
        brush);
}
