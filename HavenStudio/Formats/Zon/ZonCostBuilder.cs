using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HavenStudio.Formats.Zon;

public static class ZonCostBuilder
{
    public static int PairIndex(int a, int b, int count)
    {
        if (a < 0 || b < 0 || a >= count || b >= count || a == b)
            throw new ArgumentOutOfRangeException(nameof(a));
        if (a > b) (a, b) = (b, a);
        return checked((int)((long)a * (2L * count - a - 1) / 2 + b - a - 1));
    }

    public static int[] Build(ZonZone zone)
    {
        int count = zone.Nodes.Count;
        if (count > 256 || zone.MapCosts.Count != (long)count * (count - 1) / 2)
            throw new InvalidDataException("Cost regeneration requires a complete movement table with at most 256 nodes; utility zones are not movement graphs.");
        const long unreachable = long.MaxValue / 4;
        var distances = new long[count, count];
        for (int a = 0; a < count; a++)
        {
            var node = zone.Nodes[a];
            if (node.NodeId != a || node.ZoneId != zone.ZoneId)
                throw new InvalidDataException("Graph editing currently requires node IDs equal to array slots and matching zone IDs. Sparse IDs remain inspectable.");
            if (node.LinkCount > 12 || node.LinkCount > node.Links.Count)
                throw new InvalidDataException($"Node {a} exceeds twelve links.");
            for (int b = 0; b < count; b++) distances[a, b] = a == b ? 0 : unreachable;
            var targets = new HashSet<byte>();
            foreach (var link in node.Links.Take(node.LinkCount))
            {
                if (link.LinkId >= count || link.LinkId == a || !targets.Add(link.LinkId))
                    throw new InvalidDataException($"Node {a} has a dangling, self, or duplicate link.");
                if (link.Distance <= 0 || link.Flags != 0)
                    throw new InvalidDataException($"Node {a}: cost regeneration supports positive authored weights and zero link flags only.");
                distances[a, link.LinkId] = link.Distance;
            }
        }
        for (int k = 0; k < count; k++)
            for (int a = 0; a < count; a++)
                for (int b = 0; b < count; b++)
                    distances[a, b] = Math.Min(distances[a, b], checked(distances[a, k] + distances[k, b]));
        var costs = new int[checked(count * (count - 1) / 2)];
        for (int a = 0; a < count; a++)
            for (int b = a + 1; b < count; b++)
            {
                long value = distances[a, b];
                if (value == unreachable || distances[b, a] == unreachable)
                    throw new InvalidDataException("This edit disconnects the graph. The native unreachable sentinel has not been verified; no table was changed.");
                if (value != distances[b, a])
                    throw new InvalidDataException($"Shortest paths {a} ↔ {b} differ by direction and cannot share one stored cost.");
                if (value > int.MaxValue)
                    throw new InvalidDataException($"Shortest path {a} ↔ {b} exceeds the supported signed cost range.");
                costs[PairIndex(a, b, count)] = (int)value;
            }
        return costs;
    }

    /// <summary>Replays the stored-cost consumer, detecting loops or a missing route.</summary>
    public static IReadOnlyList<int> PreviewRoute(ZonZone zone, int start, int goal)
    {
        if (start < 0 || goal < 0 || start >= zone.Nodes.Count || goal >= zone.Nodes.Count)
            throw new ArgumentOutOfRangeException(nameof(start));
        if (zone.MapCosts.Count != (long)zone.Nodes.Count * (zone.Nodes.Count - 1) / 2)
            throw new InvalidDataException("Route preview requires a complete movement table.");
        var route = new List<int>();
        var visited = new HashSet<int>();
        int current = start;
        while (true)
        {
            if (!visited.Add(current)) throw new InvalidDataException($"Stored-cost route loops at node {current}.");
            route.Add(current);
            if (current == goal) return route;
            long best = long.MaxValue;
            int next = -1;
            var node = zone.Nodes[current];
            if (node.NodeId != current || node.LinkCount > node.Links.Count)
                throw new InvalidDataException("Invalid node identity or link count in route.");
            foreach (var link in node.Links.Take(node.LinkCount))
            {
                if (link.LinkId >= zone.Nodes.Count || link.Distance < 0)
                    throw new InvalidDataException("Invalid link target or distance in route.");
                long score = (long)link.Distance + (link.LinkId == goal ? 0 :
                    zone.MapCosts[PairIndex(link.LinkId, goal, zone.Nodes.Count)]);
                if (score < best) { best = score; next = link.LinkId; }
            }
            if (next < 0) throw new InvalidDataException($"No outgoing route from node {current}.");
            current = next;
        }
    }
}
