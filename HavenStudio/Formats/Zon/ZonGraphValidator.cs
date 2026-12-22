using System;
using System.Collections.Generic;
using System.Linq;

namespace HavenStudio.Formats.Zon;

public sealed record ZonDiagnostic(int ZoneIndex, int? NodeIndex, int SourceOffset, string Message);

public static class ZonGraphValidator
{
    public static IReadOnlyList<ZonDiagnostic> Validate(ZonFile file)
    {
        var result = new List<ZonDiagnostic>();
        var zoneIds = new HashSet<int>();
        for (int z = 0; z < file.Zones.Count; z++)
        {
            var zone = file.Zones[z];
            void Report(int? n, string message) => result.Add(new(z, n,
                checked((int)zone.NodeOffset + (n ?? 0) * 0x84), message));
            if (!zoneIds.Add(zone.ZoneId)) Report(null, $"Duplicate zone ID {zone.ZoneId}.");
            var ids = new HashSet<short>();
            var lookup = zone.Nodes.GroupBy(n => n.NodeId).ToDictionary(g => g.Key, g => g.First());
            for (int n = 0; n < zone.Nodes.Count; n++)
            {
                var node = zone.Nodes[n];
                if (!ids.Add(node.NodeId)) Report(n, $"Duplicate node ID {node.NodeId}.");
                if (node.ZoneId != zone.ZoneId) Report(n, "Node zone ID differs from its containing zone.");
                if (!Finite(node.Position) || !Finite(node.Size)) Report(n, "Nonfinite position or size.");
                if (node.LinkCount > 12) Report(n, $"Invalid active link count {node.LinkCount} (maximum 12).");
                var targets = new HashSet<byte>();
                foreach (var link in node.Links.Take(node.LinkCount))
                {
                    if (!targets.Add(link.LinkId)) Report(n, $"Duplicate link to {link.LinkId}.");
                    if (!lookup.TryGetValue(link.LinkId, out var target)) Report(n, $"Dangling link target {link.LinkId}.");
                    else if (target.Position == node.Position) Report(n, $"Zero-length spatial link to {link.LinkId}.");
                    if (link.Distance <= 0) Report(n, $"Nonpositive authored distance to {link.LinkId}.");
                }
            }
            if (zone.MapCosts.Count > 0)
            {
                if (zone.MapCosts.Count != (long)zone.Nodes.Count * (zone.Nodes.Count - 1) / 2)
                    Report(null, "Cost table is not a complete movement table; retained as authored.");
            }
        }
        return result;
    }
    private static bool Finite(ZonVector p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
}
