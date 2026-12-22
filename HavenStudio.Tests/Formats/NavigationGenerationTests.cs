using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Navigation;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Formats;

/// <summary>
/// Generation coverage: synthetic collision slabs feed the same builder and file
/// writers the GEOM pipeline uses, so no stage files are required.
/// </summary>
public sealed class NavigationGenerationTests
{
    /// <summary>A size x size quad grid at height y, flagged player+enemy+floor (0x34).</summary>
    private static NavTriangle[] Slab(float size, float y = 0, int quads = 12)
    {
        float half = size / 2f;
        float q = size / quads;
        var list = new List<NavTriangle>(quads * quads * 2);
        for (int iz = 0; iz < quads; iz++)
        {
            for (int ix = 0; ix < quads; ix++)
            {
                float x0 = -half + ix * q, z0 = -half + iz * q;
                float x1 = x0 + q, z1 = z0 + q;
                list.Add(new NavTriangle(x0, y, z0, x1, y, z0, x1, y, z1, 0x34));
                list.Add(new NavTriangle(x0, y, z0, x1, y, z1, x0, y, z1, 0x34));
            }
        }
        return list.ToArray();
    }

    [Fact]
    public void Flat_floor_generates_round_trippable_zon_and_nv2()
    {
        var (graph, options) = NavigationGenerator.BuildWithAutoStride(Slab(12000), new NavBuildOptions());
        Assert.Equal(4, options.NodeStride);
        Assert.Equal(64, graph.Nodes.Length);
        Assert.All(graph.Nodes, node => Assert.Equal(500f, node.Y, 3));

        byte[] zon = ZonGenerator.Generate(graph, new ZonGenerateOptions { Endianness = Endianness.Big });
        byte[] nv2 = Nv2Generator.Generate(graph, new Nv2GenerateOptions { Endianness = Endianness.Big });

        ZonFile zonFile = ZonFile.Read(new MemoryStream(zon, writable: false));
        ZonZone zone = Assert.Single(zonFile.Zones);
        Assert.Equal(graph.Nodes.Length, zone.Nodes.Count);
        Assert.Equal(graph.PairCosts.Select(v => (int)v).ToArray(), zone.MapCosts);
        Assert.Empty(ZonGraphValidator.Validate(zonFile));

        Nv2File nv2File = Nv2File.Read(new MemoryStream(nv2, writable: false));
        Assert.Empty(nv2File.UnknownChunkTypes);
        Assert.Equal(graph.Nodes.Length, nv2File.Bsps.Sum(bsp => bsp.Cells.Count));
        Assert.Equal(
            graph.Edges.SelectMany(edge => new[] { (edge.A, (uint)edge.B), (edge.B, (uint)edge.A) }).Order(),
            Assert.Single(nv2File.Bsps).Cells.SelectMany((cell, index) => cell.Portals.Select(portal => (index, portal.DestinationId))).Order());
    }

    [Theory]
    [InlineData("attr_0x34", true)]
    [InlineData("attr_0x30", false)]
    public void Only_floors_of_the_collision_are_walked_on(string material, bool isFloor)
    {
        using var gltf = CollisionCompilerTests.BuildGltf(new CollisionCompilerTests.Mesh(
            "floor", material, [(0, 500, 0), (0, 500, 1000), (1000, 500, 1000), (1000, 500, 0)], [0, 1, 2, 0, 2, 3]));
        using var compiled = new MemoryStream();
        GeomMeshExchange.ImportAsNew(gltf, compiled, endianness: Endianness.Big);

        var triangles = NavigationSource.Extract(new GeomFile(compiled, Endianness.Big));

        Assert.NotEmpty(triangles);
        Assert.All(triangles, triangle => Assert.Equal(isFloor, triangle.IsFloor));
    }

    [Fact]
    public void Wide_floor_doubles_node_stride_until_under_the_cap()
    {
        var (graph, options) = NavigationGenerator.BuildWithAutoStride(Slab(24000), new NavBuildOptions());
        Assert.Equal(8, options.NodeStride);
        Assert.Equal(100, graph.Nodes.Length);
        Assert.NotEmpty(graph.Edges);
    }

    [Fact]
    public void Explicit_coarse_stride_is_honoured_and_stays_connected()
    {
        var (graph, options) = NavigationGenerator.BuildWithAutoStride(
            Slab(24000), new NavBuildOptions { NodeStride = 16 });
        Assert.Equal(16, options.NodeStride);
        Assert.True(graph.Nodes.Length < 100, "a 16-cell stride must be sparser than the default build");
        Assert.True(graph.Edges.Length > 0, "one-node-pitch link reach must keep coarse grids connected");
    }

    [Fact]
    public void Stacked_slabs_keep_the_dominant_lower_floor()
    {
        var triangles = Slab(12000, 0).Concat(Slab(12000, 7000)).ToArray();
        var options = new NavBuildOptions
        {
            FloorYMin = -1000,
            FloorYMax = 8000,
            ObstacleYMin = -700,
            ObstacleYMax = 9000
        };
        var (graph, _) = NavigationGenerator.BuildWithAutoStride(triangles, options);
        Assert.All(graph.Nodes, node => Assert.Equal(500f, node.Y, 3));
    }

    [Fact]
    public void Derived_options_rebase_onto_distant_stage_floor()
    {
        var triangles = Slab(12000, 19223f);
        var options = NavigationGenerator.DeriveBuildOptions(triangles);
        Assert.True(options.FloorYMin <= 19223f && options.FloorYMax >= 19223f,
            $"floor {19223f} outside derived band [{options.FloorYMin}, {options.FloorYMax}]");
        var (graph, _) = NavigationGenerator.BuildWithAutoStride(triangles, options);
        // Single-level cells keep the exact sampled floor Y: 19223 + 500 lift.
        Assert.All(graph.Nodes, node => Assert.Equal(19723f, node.Y, 1));
    }

    [Fact]
    public void Dtbl_stores_direct_link_costs_and_sentinel_for_unlinked_pairs()
    {
        var (graph, _) = NavigationGenerator.BuildWithAutoStride(Slab(12000), new NavBuildOptions());
        byte[] nv2 = Nv2Generator.Generate(graph, new Nv2GenerateOptions { Endianness = Endianness.Big });
        Nv2File.Read(new MemoryStream(nv2, writable: false));

        int offset = FindSignature(nv2, "DTBL");
        int count = graph.Nodes.Length;
        int payload = (int)BinaryPrimitives.ReadUInt32BigEndian(nv2.AsSpan(offset + 4));
        Assert.Equal(count * (count - 1) / 2 * 2, payload);

        int sentinels = 0, linked = 0;
        int pair = 0;
        for (int a = 0; a < count; a++)
        {
            for (int b = a + 1; b < count; b++, pair++)
            {
                ushort value = BinaryPrimitives.ReadUInt16BigEndian(nv2.AsSpan(offset + 16 + pair * 2));
                var edge = graph.LinkCandidates.FirstOrDefault(e => e.A == a && e.B == b);
                if (edge.A == a && edge.B == b)
                {
                    Assert.Equal(edge.Distance, value);
                    linked++;
                }
                else
                {
                    Assert.Equal(40448, value);
                    sentinels++;
                }
            }
        }
        Assert.True(linked > 0, "a grid graph must contain direct links");
        Assert.True(sentinels > 0, "diagonal node pairs beyond the link radius must stay sentinel");
    }

    [Fact]
    public void Reference_zon_derives_the_floor_band_from_authored_node_heights()
    {
        ZonFile reference = ZonFile.Read(new MemoryStream(NavigationFixtures.Zon(), writable: false));
        var options = NavigationGenerator.FromReferenceZon(reference);
        var ys = reference.Zones.SelectMany(zone => zone.Nodes).Select(node => node.Position.Y).ToList();
        Assert.Equal(ys.Min() - 1000f, options.FloorYMin);
        Assert.Equal(ys.Max() + 1000f, options.FloorYMax);
        Assert.Equal(-1000f, options.FloorYMin);
        Assert.Equal(1500f, options.FloorYMax);
    }

    private static int FindSignature(byte[] data, string signature)
    {
        byte[] needle = Encoding.ASCII.GetBytes(signature);
        for (int i = 0; i <= data.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (data[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return i;
        }
        throw new InvalidDataException($"Signature {signature} not found.");
    }
}
