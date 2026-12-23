using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using HavenStudio.Rendering;

namespace HavenStudio.Views;

/// <summary>Marks what is selected together. The gizmo in the middle does not show what it moves.</summary>
public sealed class MapSelectionOverlay : Control
{
    private const double Radius = 6;

    private MainWindowViewModel? _viewModel;
    private Point[] _drawn = [];

    public MapSelectionOverlay()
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

    private void OnMapChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnViewChanged();

    private void OnViewChanged()
    {
        // Every frame ends here, so only marks that moved are drawn again.
        if (!FindMarks().SequenceEqual(_drawn))
        {
            InvalidateVisual();
        }
    }

    private Point[] FindMarks()
    {
        if (_viewModel is not { IsMapSelected: true, MapEditor: { } map, ViewportControl: { } viewport })
        {
            return [];
        }
        var positions = map.MultiSelectionPositions;
        if (positions.Count == 0)
        {
            return [];
        }
        var camera = viewport.Scene.Camera;
        var viewProjection = camera.GetViewMatrix() * camera.GetProjectionMatrix();
        return positions
            .Select(position => ScreenProjection.Project(viewProjection, viewport.Bounds.Size, position))
            .OfType<Point>()
            .ToArray();
    }

    public override void Render(DrawingContext context)
    {
        _drawn = FindMarks();
        using var clip = context.PushClip(new Rect(Bounds.Size));
        var outline = new Pen(Brushes.Black, 4);
        var ring = new Pen(Brushes.White, 2);
        foreach (var mark in _drawn)
        {
            context.DrawEllipse(null, outline, mark, Radius, Radius);
            context.DrawEllipse(null, ring, mark, Radius, Radius);
        }
    }
}
