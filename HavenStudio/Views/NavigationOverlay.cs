using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Views;

/// <summary>
/// Draws the movement graph over the viewport, with the parts behind walls fainter. The viewport handles the pointer.
/// </summary>
public sealed class NavigationOverlay : Control
{
    private const double LinkWidth = 2;
    private const double HiddenLinkOpacity = 0.28;
    private const double HiddenNodeOpacity = 0.4;
    /// <summary>For the zones that are not highlighted.</summary>
    private const double FadedOpacity = 0.3;
    private const double LabelPadding = 4;

    private static readonly IImmutableSolidColorBrush Outline = new ImmutableSolidColorBrush(Color.Parse("#101113"));
    private static readonly IImmutableSolidColorBrush LabelBackground = new ImmutableSolidColorBrush(Color.Parse("#C7101113"));
    private static readonly IPen NodeOutline = new ImmutablePen(Outline, 1.5);
    private static readonly IPen RouteEdge = RoutePen(new ImmutableSolidColorBrush(Outline.Color, 0.75), 7);
    private static readonly IPen RouteLine = RoutePen(Avalonia.Media.Brushes.White, 3.5);

    /// <summary>The camera has stopped when it did not move for this long.</summary>
    private readonly DispatcherTimer _cameraStopped = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Dictionary<string, FormattedText> _labels = [];
    private MainWindowViewModel? _viewModel;
    private (Matrix4 Camera, Size Size, bool IsShown, Vector3 Drag) _drawn;

    public NavigationOverlay()
    {
        IsHitTestVisible = false;
        _cameraStopped.Tick += OnCameraStopped;
    }

    private MapEditorViewModel? Map => _viewModel?.MapEditor;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel != null)
        {
            _viewModel.ViewportControl.ViewChanged -= OnViewChanged;
            _viewModel.MapEditor.NavigationGraphChanged -= OnGraphChanged;
        }
        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel != null)
        {
            _viewModel.ViewportControl.ViewChanged += OnViewChanged;
            _viewModel.MapEditor.NavigationGraphChanged += OnGraphChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _cameraStopped.Stop();
    }

    private void OnGraphChanged()
    {
        InvalidateVisual();
        if (Map is { IsNavigationGraphVisible: true })
        {
            _cameraStopped.Start();
        }
    }

    private void OnViewChanged()
    {
        // Every frame ends here, so the graph is drawn again only if it moved.
        var view = GetView();
        if (view != _drawn)
        {
            InvalidateVisual();
        }
        if (!view.IsShown)
        {
            return;
        }
        if (view.Camera != _drawn.Camera)
        {
            _cameraStopped.Stop();
        }
        // After every other frame as well, because objects may have moved or been hidden.
        _cameraStopped.Start();
    }

    private async void OnCameraStopped(object? sender, EventArgs e)
    {
        _cameraStopped.Stop();
        if (Map is { } map && !await map.UpdateNavigationSightAsync())
        {
            _cameraStopped.Start();
        }
    }

    private (Matrix4 Camera, Size Size, bool IsShown, Vector3 Drag) GetView()
    {
        if (_viewModel is not { IsMapSelected: true, MapEditor: { IsNavigationGraphVisible: true } map })
        {
            return default;
        }
        var camera = _viewModel.ViewportControl.Scene.Camera;
        return (camera.GetViewMatrix() * camera.GetProjectionMatrix(), Bounds.Size, true, map.DragOffset);
    }

    public override void Render(DrawingContext context)
    {
        _drawn = GetView();
        if (!_drawn.IsShown || Map is not { } map)
        {
            return;
        }

        var graph = map.NavigationGraph;
        var view = NavigationGraphView.Create(graph, _drawn.Camera, Bounds.Size, map.NavigationSight);
        var selected = map.SelectedNavigationNode;
        using var clip = context.PushClip(new Rect(Bounds.Size));
        DrawLinks(context, graph, view);
        DrawRoute(context, graph, map.NavigationRoute);
        foreach (var node in view.Nodes.OrderBy(node => node.IsVisible).ThenByDescending(node => node.Depth))
        {
            DrawNode(context, graph.Nodes[node.Index], node);
        }
        if (selected >= 0 &&
            ScreenProjection.Project(_drawn.Camera, Bounds.Size, graph.Nodes[selected].Position) is { } point)
        {
            context.DrawEllipse(null, new Pen(BrushOf("FocusBrush"), 2.5), point,
                NavigationGraphView.SelectionRadius, NavigationGraphView.SelectionRadius);
        }
        if (map.IsNavigationMode)
        {
            DrawLabels(context, graph, view, selected);
        }
    }

    /// <summary>Links that look the same are one shape, so they don't get darker where they cross.</summary>
    private static void DrawLinks(DrawingContext context, NavigationGraph graph, NavigationGraphView view)
    {
        foreach (var group in view.Links
                     .GroupBy(link =>
                     {
                         var node = graph.Nodes[graph.Links[link.Index].From];
                         return (link.IsVisible, node.IsFaded, node.ZoneIndex);
                     })
                     .OrderBy(group => group.Key.IsVisible))
        {
            var shape = new StreamGeometry();
            using (var path = shape.Open())
            {
                foreach (var link in group)
                {
                    path.BeginFigure(link.Start, isFilled: false);
                    path.LineTo(link.End);
                    path.EndFigure(isClosed: false);
                }
            }
            var opacity = (group.Key.IsVisible ? 1 : HiddenLinkOpacity) * (group.Key.IsFaded ? FadedOpacity : 1);
            using var layer = context.PushOpacity(opacity);
            context.DrawGeometry(null, new ImmutablePen(ZoneColors.Of(group.Key.ZoneIndex), LinkWidth), shape);
        }
    }

    private void DrawRoute(DrawingContext context, NavigationGraph graph, IReadOnlyList<int> route)
    {
        if (route.Count < 2)
        {
            return;
        }
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            Avalonia.Point? end = null;
            foreach (var (from, to) in route.Zip(route.Skip(1)))
            {
                if (ScreenProjection.ProjectLine(
                        _drawn.Camera, Bounds.Size, graph.Nodes[from].Position, graph.Nodes[to].Position) is not { } line)
                {
                    continue;
                }
                // Going on from the last point gives round corners.
                if (end != line.Start)
                {
                    if (end != null)
                    {
                        path.EndFigure(isClosed: false);
                    }
                    path.BeginFigure(line.Start, isFilled: false);
                }
                path.LineTo(line.End);
                end = line.End;
            }
            if (end != null)
            {
                path.EndFigure(isClosed: false);
            }
        }
        context.DrawGeometry(null, RouteEdge, shape);
        context.DrawGeometry(null, RouteLine, shape);
    }

    private static void DrawNode(DrawingContext context, NavigationGraphNode node, NavigationNodeView view)
    {
        var color = ZoneColors.Of(node.ZoneIndex);
        using var layer = context.PushOpacity((view.IsVisible ? 1 : HiddenNodeOpacity) * (node.IsFaded ? FadedOpacity : 1));
        if (view.IsVisible)
        {
            context.DrawEllipse(color, NodeOutline, view.Point, NavigationGraphView.NodeRadius, NavigationGraphView.NodeRadius);
        }
        else
        {
            context.DrawEllipse(Outline, new ImmutablePen(color, 1.5), view.Point,
                NavigationGraphView.NodeRadius, NavigationGraphView.NodeRadius);
        }
    }

    private void DrawLabels(DrawingContext context, NavigationGraph graph, NavigationGraphView view, int selected)
    {
        var labels = view.PlaceLabels(
            index => new Size(LabelOf(graph.Nodes[index]).Width + 2 * LabelPadding, LabelOf(graph.Nodes[index]).Height + 1),
            selected);
        foreach (var label in labels)
        {
            context.DrawRectangle(LabelBackground, null, label.Box, 4, 4);
            context.DrawText(LabelOf(graph.Nodes[label.Index]), new Avalonia.Point(label.Box.X + LabelPadding, label.Box.Y));
        }
    }

    private FormattedText LabelOf(NavigationGraphNode node)
    {
        var text = node.NodeIndex.ToString(CultureInfo.CurrentCulture);
        if (!_labels.TryGetValue(text, out var label))
        {
            _labels[text] = label = new FormattedText(
                text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, FontWeight.Medium), 12, BrushOf("AppTextBrush"));
        }
        return label;
    }

    private static IPen RoutePen(IImmutableBrush brush, double width) =>
        new ImmutablePen(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private IBrush BrushOf(string key) => this.FindResource(key) as IBrush ?? Avalonia.Media.Brushes.Gray;
}
