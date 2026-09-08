using HavenStudio.Editors.Navigation;
using HavenStudio.Extensions;
using HavenStudio.Formats.Zon;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Formats;

public sealed class NavigationCorpusEditingTests
{
    [Fact]
    [Trait("Category", "Corpus")]
    public async Task N004a_90_84_removal_rebuilds_costs_and_round_trips_without_touching_other_zones()
    {
        string root = Environment.GetEnvironmentVariable("HAVENSTUDIO_ARCADE_NAVIGATION_DIRECTORY") ??
            "/mnt/0E88FF7D88FF619F/Games/MGA_2011092900/cdrom.img/stage/n004a";
        string sourcePath = Path.Combine(root, "n004a.zon");
        Assert.True(File.Exists(sourcePath), $"Missing navigation corpus fixture: {sourcePath}");
        using var temp = new TempDirectory();
        var path = WorkspacePath.Physical(temp.GetPath("n004a.zon"));
        byte[] source = File.ReadAllBytes(sourcePath);
        File.WriteAllBytes(path.PhysicalPath, source);
        var catalog = new WorkspaceCatalog(temp.Path, Endianness.Little);
        var session = ZonDocumentSession.Load(catalog, path);
        int index = Enumerable.Range(0, session.Document.Zones.Count).Single(i => session.Document.Zones[i].NameHash == 0x88DF78);
        var originalZone = session.Document.Zones[index];
        Assert.Equal(198, originalZone.Nodes.Count);
        Assert.Equal(650, originalZone.Nodes.Sum(n => n.LinkCount));
        var history = new EditHistory();
        session.SetLink(index, 90, 84, null, true, history);
        var zone = session.Document.Zones[index];
        Assert.Equal(648, zone.Nodes.Sum(n => n.LinkCount));
        Assert.Equal(19503, zone.MapCosts.Count);
        // Dijkstra is independent of the production Floyd-Warshall builder.
        for (int start = 0; start < zone.Nodes.Count; start++)
        {
            var distances = Enumerable.Repeat(long.MaxValue, zone.Nodes.Count).ToArray(); distances[start] = 0;
            var pending = new PriorityQueue<int, long>(); pending.Enqueue(start, 0);
            while (pending.TryDequeue(out int current, out long score))
            {
                if (score != distances[current]) continue;
                foreach (var link in zone.Nodes[current].Links.Take(zone.Nodes[current].LinkCount))
                    if (score + link.Distance < distances[link.LinkId])
                    { distances[link.LinkId] = score + link.Distance; pending.Enqueue(link.LinkId, distances[link.LinkId]); }
            }
            for (int goal = start + 1; goal < zone.Nodes.Count; goal++)
            {
                Assert.Equal(distances[goal], zone.MapCosts[ZonCostBuilder.PairIndex(start, goal, zone.Nodes.Count)]);
                var route = ZonCostBuilder.PreviewRoute(zone, start, goal);
                Assert.Equal(goal, route[^1]);
            }
        }
        byte[] edited = session.Snapshot();
        for (int i = 0; i < source.Length; i++)
        {
            bool allowed = i >= zone.NodeOffset && i < zone.NodeOffset + zone.Nodes.Count * 0x84 ||
                i >= zone.MapOffset && i < zone.MapOffset + zone.MapCosts.Count * 4;
            if (!allowed) Assert.Equal(source[i], edited[i]);
        }
        await session.SaveAsync(); Assert.Equal(edited, catalog.ReadAllBytes(path));
        Assert.Equal(648, ZonDocumentSession.Load(catalog, path).Document.Zones[index].Nodes.Sum(n => n.LinkCount));
        history.Undo(); Assert.Equal(source, session.Snapshot());
    }
}
