using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;

namespace HavenStudio.Views;

/// <summary>
/// Marks the part of the viewport that the game shows, while the viewport looks through a camera of the map. The
/// viewport shows more than that, because it seldom has the shape of a television.
/// </summary>
public sealed class CameraFrameOverlay : Control
{
    private static readonly IBrush Outside = new ImmutableSolidColorBrush(Color.FromArgb(150, 0, 0, 0));
    private static readonly IPen Frame = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x5C, 0xC4, 0xFF)), 2);

    private MapEditorViewModel? _map;

    public CameraFrameOverlay()
    {
        IsHitTestVisible = false;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_map != null)
        {
            _map.PropertyChanged -= OnMapChanged;
        }
        _map = (DataContext as MainWindowViewModel)?.MapEditor;
        if (_map != null)
        {
            _map.PropertyChanged += OnMapChanged;
        }
        InvalidateVisual();
    }

    private void OnMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapEditorViewModel.IsCameraView))
        {
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        if (_map?.IsCameraView != true || Bounds.Width < 1 || Bounds.Height < 1)
        {
            return;
        }
        var size = Bounds.Size;
        var width = Math.Min(size.Width, size.Height * StageCamera.PictureAspect);
        var height = width / StageCamera.PictureAspect;
        var picture = new Rect((size.Width - width) / 2, (size.Height - height) / 2, width, height);
        context.FillRectangle(Outside, new Rect(0, 0, size.Width, picture.Top));
        context.FillRectangle(Outside, new Rect(0, picture.Bottom, size.Width, size.Height - picture.Bottom));
        context.FillRectangle(Outside, new Rect(0, picture.Top, picture.Left, height));
        context.FillRectangle(Outside, new Rect(picture.Right, picture.Top, size.Width - picture.Right, height));
        context.DrawRectangle(Frame, picture.Deflate(1));
    }
}
