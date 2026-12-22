using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <param name="Index">The place of the node in the graph.</param>
/// <param name="Depth">The distance from the camera, to order nodes.</param>
/// <param name="IsVisible">False when the stage hides the node.</param>
public readonly record struct NavigationNodeView(int Index, Point Point, float Depth, bool IsVisible);

public readonly record struct NavigationLinkView(int Index, Point Start, Point End, bool IsVisible);

public readonly record struct NavigationLabelView(int Index, Rect Box);

/// <summary>
/// Where the movement graph appears on screen. Nodes and links have the same size at every distance, and a click
/// hits what is drawn.
/// </summary>
public sealed class NavigationGraphView
{
    public const double NodeRadius = 5;
    public const double SelectionRadius = 11;
    private const double NodeGrabDistance = 9;
    private const double LinkGrabDistance = 5;

    private readonly NavigationGraph _graph;
    private readonly Size _viewport;

    private NavigationGraphView(
        NavigationGraph graph,
        Size viewport,
        IReadOnlyList<NavigationNodeView> nodes,
        IReadOnlyList<NavigationLinkView> links)
    {
        _graph = graph;
        _viewport = viewport;
        Nodes = nodes;
        Links = links;
    }

    /// <summary>The nodes inside the viewport.</summary>
    public IReadOnlyList<NavigationNodeView> Nodes { get; }

    /// <summary>The links that cross the viewport.</summary>
    public IReadOnlyList<NavigationLinkView> Links { get; }

    /// <param name="sight">What the camera can see. Without it, everything counts as visible.</param>
    public static NavigationGraphView Create(
        NavigationGraph graph, Matrix4 viewProjection, Size viewport, NavigationSight? sight)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var area = new Rect(viewport).Inflate(SelectionRadius);
        var nodes = new List<NavigationNodeView>();
        for (var i = 0; i < graph.Nodes.Count; i++)
        {
            var node = graph.Nodes[i];
            if (node.IsShown && ScreenProjection.Project(viewProjection, viewport, node.Position) is { } point &&
                area.Contains(point))
            {
                var depth = (new Vector4(node.Position, 1) * viewProjection).W;
                nodes.Add(new NavigationNodeView(i, point, depth, sight?.Nodes[i] ?? true));
            }
        }
        var links = new List<NavigationLinkView>();
        for (var i = 0; i < graph.Links.Count; i++)
        {
            var link = graph.Links[i];
            if (ScreenProjection.ProjectLine(
                    viewProjection, viewport, graph.Nodes[link.From].Position, graph.Nodes[link.To].Position) is { } line)
            {
                links.Add(new NavigationLinkView(i, line.Start, line.End, sight?.Links[i] ?? true));
            }
        }
        return new NavigationGraphView(graph, viewport, nodes, links);
    }

    /// <summary>
    /// The node at a point, or the nearer end of the link there. A visible node wins over a hidden one.
    /// </summary>
    /// <param name="onlyNodesInSight">Leaves out links and hidden nodes, so that they don't cover other objects.</param>
    public NavigationGraphNode? HitTest(Point point, bool onlyNodesInSight)
    {
        var near = Nodes
            .Where(node => node.IsVisible || !onlyNodesInSight)
            .Select(node => (Node: node, Distance: Distance(node.Point, point)))
            .Where(hit => hit.Distance <= NodeGrabDistance)
            .OrderBy(hit => hit.Node.IsVisible ? 0 : 1)
            .ThenBy(hit => hit.Distance)
            .ToArray();
        if (near.Length > 0)
        {
            return _graph.Nodes[near[0].Node.Index];
        }
        if (onlyNodesInSight)
        {
            return null;
        }

        NavigationGraphNode? best = null;
        var bestDistance = LinkGrabDistance;
        // Lines behind walls are only a hint. They would catch most clicks on the stage.
        foreach (var link in Links.Where(link => link.IsVisible))
        {
            var along = link.End - link.Start;
            var length = along.X * along.X + along.Y * along.Y;
            var place = length < 1e-6
                ? 0
                : Math.Clamp(((point.X - link.Start.X) * along.X + (point.Y - link.Start.Y) * along.Y) / length, 0, 1);
            var distance = Distance(link.Start + along * place, point);
            if (distance > bestDistance)
            {
                continue;
            }
            var (from, to) = (_graph.Nodes[_graph.Links[link.Index].From], _graph.Nodes[_graph.Links[link.Index].To]);
            bestDistance = distance;
            best = !to.IsShown || from.IsShown && place < 0.5 ? from : to;
        }
        return best;
    }

    /// <summary>
    /// Finds room for number labels, the nearest nodes first. Nodes without room get none, except the selected one.
    /// </summary>
    /// <param name="measure">The size of the label of a node.</param>
    /// <param name="selected">The place of the selected node in the graph, or -1.</param>
    public IReadOnlyList<NavigationLabelView> PlaceLabels(Func<int, Size> measure, int selected)
    {
        ArgumentNullException.ThrowIfNull(measure);
        var area = new Rect(_viewport);
        var labels = new List<NavigationLabelView>();
        foreach (var node in Nodes
                     .Where(node => node.Index == selected || node.IsVisible && !_graph.Nodes[node.Index].IsFaded)
                     .OrderBy(node => node.Index == selected ? 0 : 1)
                     .ThenBy(node => node.Depth))
        {
            var isSelected = node.Index == selected;
            var size = measure(node.Index);
            var gap = isSelected ? SelectionRadius + 3 : NodeRadius + 4;
            var box = new Rect(new Point(node.Point.X + gap, node.Point.Y - gap - size.Height / 2), size);
            if (isSelected ||
                area.Contains(box) &&
                !labels.Any(label => label.Box.Intersects(box)) &&
                !Nodes.Any(other => other.IsVisible && box.Inflate(NodeRadius).Contains(other.Point)))
            {
                labels.Add(new NavigationLabelView(node.Index, box));
            }
        }
        return labels;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
