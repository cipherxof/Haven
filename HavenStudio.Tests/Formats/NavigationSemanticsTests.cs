using HavenStudio.Extensions;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Formats;

public sealed class NavigationSemanticsTests
{
    [Theory]
    [InlineData(Endianness.Little)]
    [InlineData(Endianness.Big)]
    public void Independent_fixture_decodes_cells_flags_extents_and_stacked_floor_lookup(Endianness endian)
    {
        var bytes = NavigationFixtures.Nv2(endian);
        var file = Nv2File.Read(new MemoryStream(bytes));
        var bsp = Assert.Single(file.Bsps);
        Assert.Equal(3, bsp.Cells.Count);
        Assert.Equal(5, bsp.Nodes.Count);
        var portal = Assert.Single(bsp.Cells[0].Portals);
        Assert.Equal(101u, portal.DestinationId);
        Assert.Equal(0xFACE1234u, portal.Attributes);
        Assert.Equal(2u, Assert.Single(bsp.Cells[1].Portals).Flags);
        Assert.Empty(bsp.Cells[2].Portals);
        Assert.Equal("A1B2C3D4", bsp.Cells[0].OpaqueHeader);
        Assert.True(Nv2Geometry.TryGetQuad(portal, out var a, out var b, out var c, out var d));
        Assert.Equal(new Nv2Vector(0, 0, 5), a);
        Assert.Equal(new Nv2Vector(0, 0, -5), b);
        Assert.Equal(new Nv2Vector(0, 10, -5), c);
        Assert.Equal(new Nv2Vector(0, 10, 5), d);
        Assert.Equal(0, Nv2Geometry.FindCell(bsp, new(-10, 0, 0)));
        Assert.Equal(1, Nv2Geometry.FindCell(bsp, new(10, 0, 0)));
        Assert.Equal(2, Nv2Geometry.FindCell(bsp, new(-10, 100, 0)));
        Assert.Equal(1, Nv2Geometry.FindCell(bsp, new(-0.005f, 0, 0))); // positive branch first within tolerance
        Assert.Equal(0, Nv2Geometry.FindCell(bsp, new(-0.02f, 0, 0)));
        var other = endian == Endianness.Big ? Endianness.Little : Endianness.Big;
        Assert.Equal(NavigationFixtures.Nv2(other), file.ToArray(other));
        Assert.Equal(bytes, file.ToArray(endian));
    }

    [Fact]
    public void Nonzero_zon_alignment_padding_is_opaque_and_outside_typed_ranges()
    {
        var source = NavigationFixtures.Zon();
        var padded = new byte[(source.Length + 15) & ~15];
        source.CopyTo(padded, 0);
        padded.AsSpan(source.Length).Fill(0xA5);
        var file = ZonFile.Read(new MemoryStream(padded));
        Assert.Equal(padded, file.ToArray(file.Endianness));
        var converted = ZonFile.Read(new MemoryStream(file.ToArray(Endianness.Big)));
        Assert.Equal(padded, converted.ToArray(Endianness.Little));
        NavigationFixtures.Write32(padded, 28, (uint)source.Length, Endianness.Little);
        Assert.Throws<InvalidDataException>(() => ZonFile.Read(new MemoryStream(padded)));
    }

    [Fact]
    public void Unsupported_primitive_types_remain_inspectable_without_geometry()
    {
        var bytes = NavigationFixtures.Nv2();
        NavigationFixtures.Write16(bytes, 0x2E, 7, Endianness.Little);
        var file = Nv2File.Read(new MemoryStream(bytes));
        Assert.NotEmpty(file.Portals);
        Assert.Empty(file.GeometryPortals);
        Assert.Null(file.Groups[0].PortalBounds);
        Assert.Throws<NotSupportedException>(() => Nv2Geometry.FindCell(file.Bsps[0], default));
        Assert.Equal(bytes, file.ToArray(file.Endianness));
    }

    [Fact]
    public void Unknown_chunks_are_lossless_but_cannot_be_cross_endian_converted()
    {
        var bytes = NavigationFixtures.Nv2();
        System.Text.Encoding.ASCII.GetBytes("WHAT").CopyTo(bytes, 0x50);
        var file = Nv2File.Read(new MemoryStream(bytes));
        Assert.Equal(bytes, file.ToArray(file.Endianness));
        Assert.Throws<InvalidDataException>(() => file.ToArray(Endianness.Big));
        Assert.Null(file.Groups[0].PortalBounds);
        Assert.Empty(file.Bsps);
    }

    [Fact]
    public void Truncation_and_count_overflow_produce_format_errors()
    {
        byte[] nv2 = NavigationFixtures.Nv2();
        Assert.Throws<InvalidDataException>(() => Nv2File.Read(new MemoryStream(nv2[..^1])));
        NavigationFixtures.Write32(nv2, 0x64, 0x7FFFFFFF, Endianness.Little);
        Assert.Throws<InvalidDataException>(() => Nv2File.Read(new MemoryStream(nv2)));
        byte[] zon = NavigationFixtures.Zon();
        NavigationFixtures.Write32(zon, 8, 0x7FFFFFFF, Endianness.Little);
        Assert.Throws<InvalidDataException>(() => ZonFile.Read(new MemoryStream(zon)));
    }

    [Fact]
    public void Malformed_branches_and_nonfinite_queries_fail_without_fabricating_a_cell()
    {
        var file = Nv2File.Read(new MemoryStream(NavigationFixtures.Nv2()));
        var bsp = file.Bsps[0];
        var nodes = bsp.Nodes.ToArray();
        nodes[0] = nodes[0] with { PositiveChild = 0 };
        Assert.Throws<InvalidDataException>(() => Nv2Geometry.FindCell(bsp with { Nodes = nodes }, new(0, 100, 0)));
        Assert.Throws<ArgumentException>(() => Nv2Geometry.FindCell(bsp, new(float.NaN, 0, 0)));
        var portal = bsp.Cells[0].Portals[0];
        Assert.False(Nv2Geometry.TryGetQuad(portal with { HalfWidth = float.NaN }, out _, out _, out _, out _));
        Assert.False(Nv2Geometry.TryGetQuad(portal with { Flags = 0x8000 }, out _, out _, out _, out _));
        Assert.Null(Nv2Geometry.PortalBounds([]));
    }

    [Fact]
    public void Floyd_costs_match_independent_Dijkstra_and_native_route_replay()
    {
        var zone = ZonFile.Read(new MemoryStream(NavigationFixtures.Zon())).Zones[0];
        var rebuilt = ZonCostBuilder.Build(zone);
        Assert.Equal(new[] { 10, 30, 20 }, rebuilt);
        for (int a = 0; a < zone.Nodes.Count; a++)
        {
            var distances = new long[zone.Nodes.Count];
            Array.Fill(distances, long.MaxValue);
            distances[a] = 0;
            var queue = new PriorityQueue<int, long>(); queue.Enqueue(a, 0);
            while (queue.TryDequeue(out int current, out long score))
            {
                if (score != distances[current]) continue;
                foreach (var link in zone.Nodes[current].Links.Take(zone.Nodes[current].LinkCount))
                    if (score + link.Distance < distances[link.LinkId])
                    { distances[link.LinkId] = score + link.Distance; queue.Enqueue(link.LinkId, distances[link.LinkId]); }
            }
            for (int b = a + 1; b < zone.Nodes.Count; b++)
                Assert.Equal(distances[b], rebuilt[ZonCostBuilder.PairIndex(a, b, zone.Nodes.Count)]);
        }
        Assert.Equal(new[] { 0, 1, 2 }, ZonCostBuilder.PreviewRoute(zone with { MapCosts = rebuilt }, 0, 2));
    }

    [Fact]
    public void Asymmetric_disconnected_overflow_sparse_and_utility_graphs_are_not_silently_repaired()
    {
        var zone = ZonFile.Read(new MemoryStream(NavigationFixtures.Zon())).Zones[0];
        var nodes = zone.Nodes.ToArray();
        var links = nodes[0].Links.ToArray(); links[0] = links[0] with { Distance = 11 };
        nodes[0] = nodes[0] with { Links = links };
        Assert.Throws<InvalidDataException>(() => ZonCostBuilder.Build(zone with { Nodes = nodes }));
        nodes = zone.Nodes.Select(n => n with { LinkCount = 0 }).ToArray();
        Assert.Throws<InvalidDataException>(() => ZonCostBuilder.Build(zone with { Nodes = nodes }));
        nodes = zone.Nodes.ToArray(); nodes[0] = nodes[0] with { NodeId = 7 };
        Assert.Throws<InvalidDataException>(() => ZonCostBuilder.Build(zone with { Nodes = nodes }));
        Assert.Throws<InvalidDataException>(() => ZonCostBuilder.Build(zone with { MapCosts = [] }));
        nodes = zone.Nodes.Select(n => n with { Links = n.Links.Select(l => l with { Distance = int.MaxValue }).ToArray(), LinkCount = 1 }).ToArray();
        Assert.Throws<InvalidDataException>(() => ZonCostBuilder.Build(zone with { Nodes = nodes }));
    }
}
