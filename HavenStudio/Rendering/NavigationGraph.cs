using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Zon;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <param name="IsShown">False for a node that the filter hides. A link from another floor can still lead to it.</param>
/// <param name="IsFaded">True for a node outside the highlighted zone.</param>
public readonly record struct NavigationGraphNode(
    int ZoneIndex, int NodeIndex, Vector3 Position, bool IsShown, bool IsFaded);

/// <summary>A connection between two nodes, given by their places in <see cref="NavigationGraph.Nodes"/>.</summary>
public readonly record struct NavigationGraphLink(int From, int To);

/// <summary>The movement nodes and links to draw. Both directions of a link are one connection.</summary>
public sealed class NavigationGraph
{
    private readonly Dictionary<(int Zone, int Node), int> _places;

    private NavigationGraph(
        IReadOnlyList<NavigationGraphNode> nodes,
        IReadOnlyList<NavigationGraphLink> links,
        Dictionary<(int Zone, int Node), int> places)
    {
        Nodes = nodes;
        Links = links;
        _places = places;
    }

    public static NavigationGraph Empty { get; } = new([], [], []);

    public IReadOnlyList<NavigationGraphNode> Nodes { get; }
    public IReadOnlyList<NavigationGraphLink> Links { get; }

    public static NavigationGraph Create(ZonFile zon, int? highlightedZone, NavigationSceneFilter filter)
    {
        ArgumentNullException.ThrowIfNull(zon);
        ArgumentNullException.ThrowIfNull(filter);
        var nodes = new List<NavigationGraphNode>();
        var links = new List<NavigationGraphLink>();
        var places = new Dictionary<(int Zone, int Node), int>();
        for (var zoneIndex = 0; zoneIndex < zon.Zones.Count; zoneIndex++)
        {
            var zone = zon.Zones[zoneIndex];
            var isFaded = highlightedZone is { } highlighted && highlighted != zoneIndex;
            var placeOfId = new Dictionary<int, int>(zone.Nodes.Count);
            for (var nodeIndex = 0; nodeIndex < zone.Nodes.Count; nodeIndex++)
            {
                var node = zone.Nodes[nodeIndex];
                var position = new Vector3(node.Position.X, node.Position.Y, node.Position.Z);
                if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                {
                    continue;
                }
                placeOfId[node.NodeId] = places[(zoneIndex, nodeIndex)] = nodes.Count;
                nodes.Add(new NavigationGraphNode(
                    zoneIndex, nodeIndex, position, filter.IncludesNode(zoneIndex, position.Y), isFaded));
            }

            var known = new HashSet<(int, int)>();
            for (var nodeIndex = 0; nodeIndex < zone.Nodes.Count; nodeIndex++)
            {
                if (!places.TryGetValue((zoneIndex, nodeIndex), out var from))
                {
                    continue;
                }
                var node = zone.Nodes[nodeIndex];
                foreach (var link in node.Links.Take(node.LinkCount))
                {
                    if (placeOfId.TryGetValue((short)link.LinkId, out var to) && to != from &&
                        (nodes[from].IsShown || nodes[to].IsShown) &&
                        known.Add((Math.Min(from, to), Math.Max(from, to))))
                    {
                        links.Add(new NavigationGraphLink(from, to));
                    }
                }
            }
        }
        return new NavigationGraph(nodes, links, places);
    }

    /// <summary>The place of a node in <see cref="Nodes"/>, or -1.</summary>
    public int IndexOf(int zoneIndex, int nodeIndex) => _places.GetValueOrDefault((zoneIndex, nodeIndex), -1);

    /// <summary>The same graph with one node somewhere else, for example while it is dragged.</summary>
    public NavigationGraph WithNodeAt(int index, Vector3 position)
    {
        var nodes = Nodes.ToArray();
        nodes[index] = nodes[index] with { Position = position };
        return new NavigationGraph(nodes, Links, _places);
    }
}
