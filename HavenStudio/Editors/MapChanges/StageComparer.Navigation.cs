using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Zon;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapChanges;

internal sealed partial class StageComparer
{
    /// <summary>More than that were not changed by hand, but made again as a whole.</summary>
    private const int MostNodes = 200;

    private IEnumerable<MapChange> CompareNavigation(byte[] bytes)
    {
        var before = ZonFile.Read(new MemoryStream(bytes));
        var now = _now.Map.Navigation ?? throw new InvalidDataException("No ZON is open.");
        for (var zone = 0; zone < Math.Max(before.Zones.Count, now.Zones.Count); zone++)
        {
            var old = before.Zones.ElementAtOrDefault(zone)?.Nodes ?? [];
            var nodes = now.Zones.ElementAtOrDefault(zone)?.Nodes ?? [];
            var changes = CompareNodes(zone, old, nodes).ToArray();
            if (changes.Length > MostNodes)
            {
                yield return new MapChange(
                    ChangedThing.Navigation,
                    ChangeKind.Changed,
                    $"Zone {zone}",
                    string.Create(CultureInfo.InvariantCulture, $"has {nodes.Count:N0} other nodes instead of {old.Count:N0}"),
                    nodes.Count > 0 ? new NavigationTarget(zone, null) : null);
                continue;
            }
            foreach (var change in changes)
            {
                yield return change;
            }
        }
    }

    /// <summary>The links of the nodes and the editor name a node by its place in the list, so that is what it is known by.</summary>
    private static IEnumerable<MapChange> CompareNodes(int zone, IReadOnlyList<ZonNode> before, IReadOnlyList<ZonNode> now)
    {
        for (var index = 0; index < Math.Max(before.Count, now.Count); index++)
        {
            var name = $"Node {index} of zone {zone}";
            var (old, node) = (before.ElementAtOrDefault(index), now.ElementAtOrDefault(index));
            if (old == null)
            {
                yield return new MapChange(
                    ChangedThing.Navigation, ChangeKind.Added, name, "was added", new NavigationTarget(zone, index));
            }
            else if (node == null)
            {
                yield return new MapChange(
                    ChangedThing.Navigation, ChangeKind.Deleted, name, "was deleted", WhereItWas(ToVector(old.Position)));
            }
            else
            {
                var others = new List<string>();
                var hasSameLinks = old.Links.Take(old.LinkCount).SequenceEqual(node.Links.Take(node.LinkCount));
                if (old.Size != node.Size)
                {
                    others.Add("given another size");
                }
                if (!hasSameLinks)
                {
                    others.Add("connected in another way");
                }
                var hasSameFlags = (old.NodeId, old.ZoneId, old.NameHash, old.Flags) == (node.NodeId, node.ZoneId, node.NameHash, node.Flags);
                if (!hasSameFlags)
                {
                    others.Add("given other flags");
                }
                if (old.Position == node.Position && others.Count == 0)
                {
                    continue;
                }
                var (kind, text) = Describe(
                    old.Position != node.Position ? Moved(ToVector(old.Position), ToVector(node.Position)) : null, false, others);
                yield return new MapChange(
                    ChangedThing.Navigation, kind, name, text, new NavigationTarget(zone, index),
                    hasSameLinks && hasSameFlags ? new OriginalNode(zone, index, old, node) : null);
            }
        }
    }

    private static Vector3 ToVector(ZonVector value) => new(value.X, value.Y, value.Z);
}
