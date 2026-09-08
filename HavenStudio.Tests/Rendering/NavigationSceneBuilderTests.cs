using System.Buffers.Binary;
using System.Text;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Extensions;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Rendering;

namespace HavenStudio.Tests.Rendering;

public sealed class NavigationSceneBuilderTests
{
    [Fact]
    public void BuildZonModels_produces_node_markers_and_link_quads()
    {
        ZonFile zon = ReadZonFixture();
        List<Model3D> models = NavigationSceneBuilder.BuildZonModels(zon, null);

        Model3D nodes = Assert.Single(models, model => model.Name == "ZonNodes");
        Model3D links = Assert.Single(models, model => model.Name == "ZonLinks");

        // 3 nodes -> 3 octahedra: 6 vertices / 24 indices each.
        Assert.Equal(18, nodes.VertexCount);
        Assert.Equal(72, nodes.IndexCount);
        Assert.Equal(18 * 4, nodes.Colors.Length);
        Assert.All(nodes.Indices, index => Assert.InRange(index, 0u, (uint)nodes.VertexCount - 1));

        // Node 0 sits at (0,0,0) with radius 100: +X and -X tips first.
        Assert.Equal(100f, nodes.Positions[0]);
        Assert.Equal(0f, nodes.Positions[1]);
        Assert.Equal(0f, nodes.Positions[2]);
        Assert.Equal(-100f, nodes.Positions[3]);
        // Node 2 sits at (0,200,0): last octahedron.
        Assert.Equal(100f, nodes.Positions[12 * 3]);
        Assert.Equal(200f, nodes.Positions[12 * 3 + 1]);

        // One resolvable active link -> one 4-vertex quad.
        Assert.Equal(4, links.VertexCount);
        Assert.Equal(6, links.IndexCount);
        Assert.All(links.Indices, index => Assert.InRange(index, 0u, (uint)links.VertexCount - 1));

        // The link runs from (0,0,0) to (100,0,0); the quad is 15 units wide in Z.
        Assert.Equal(0f, links.Positions[0]);
        Assert.Equal(0f, links.Positions[1]);
        Assert.Equal(-7.5f, links.Positions[2]);
        Assert.Equal(0f, links.Positions[3]);
        Assert.Equal(0f, links.Positions[4]);
        Assert.Equal(7.5f, links.Positions[5]);
        Assert.Equal(100f, links.Positions[6]);
        Assert.Equal(0f, links.Positions[7]);
        Assert.Equal(-7.5f, links.Positions[8]);
    }

    [Fact]
    public void BuildZonModels_zone_selection_dims_other_zones()
    {
        ZonFile zon = ReadZonFixture();
        List<Model3D> none = NavigationSceneBuilder.BuildZonModels(zon, null);
        List<Model3D> zone0 = NavigationSceneBuilder.BuildZonModels(zon, 0);
        List<Model3D> zone1 = NavigationSceneBuilder.BuildZonModels(zon, 1);

        Model3D noneNodes = none.Single(model => model.Name == "ZonNodes");
        Model3D zone0Nodes = zone0.Single(model => model.Name == "ZonNodes");
        Model3D zone1Nodes = zone1.Single(model => model.Name == "ZonNodes");

        Assert.Equal(noneNodes.Positions, zone0Nodes.Positions);
        Assert.Equal(noneNodes.Positions, zone1Nodes.Positions);
        Assert.Equal(noneNodes.Indices, zone0Nodes.Indices);

        // Zone 0 markers (vertices 0..11) stay full when zone 0 is selected.
        AssertColors(noneNodes, zone0Nodes, 0, 12, dimmed: false);
        // Zone 1 markers (vertices 12..17) are dimmed when zone 0 is selected.
        AssertColors(noneNodes, zone0Nodes, 12, 18, dimmed: true);
        // Flipped: zone 0 dimmed, zone 1 full.
        AssertColors(noneNodes, zone1Nodes, 0, 12, dimmed: true);
        AssertColors(noneNodes, zone1Nodes, 12, 18, dimmed: false);

        // Link colors follow the same rule (all links belong to zone 0).
        Model3D noneLinks = none.Single(model => model.Name == "ZonLinks");
        Model3D zone0Links = zone0.Single(model => model.Name == "ZonLinks");
        Model3D zone1Links = zone1.Single(model => model.Name == "ZonLinks");
        AssertColors(noneLinks, zone0Links, 0, 4, dimmed: false);
        AssertColors(noneLinks, zone1Links, 0, 4, dimmed: true);
    }

    [Fact]
    public void Nv2_records_are_links_and_do_not_resolve_flags_as_vertex_indices()
    {
        var nv2 = ReadNv2ViewFixture();
        var cell = Assert.Single(Assert.Single(nv2.Bsps).Cells);
        Assert.Equal(3, cell.Portals.Count);
        var portal = cell.Portals[0];
        Assert.Equal(0u, portal.DestinationId);
        Assert.Equal(1u, portal.Flags);
        Assert.Equal(2u, portal.Attributes);
        Assert.Equal(new Nv2Vector(1, 2, 3), portal.Position);
        Assert.Equal(0xD4, portal.SourceOffset);
        // A vertical direction has no horizontal portal segment. No fabricated fallback.
        Assert.False(Nv2Geometry.TryGetSegment(portal, out _, out _));
        var group = Assert.Single(nv2.Groups);
        Assert.Equal(0x1111u, Assert.Single(group.ExportLinks).Id0);
        Assert.NotNull(group.PortalBounds);
    }

    [Fact]
    public void Nv2_views_are_identical_after_big_endian_round_trip()
    {
        byte[] source = BuildNv2ViewFixture();
        var little = Nv2File.Read(new MemoryStream(source));
        var big = Nv2File.Read(new MemoryStream(little.ToArray(Endianness.Big)));
        Assert.Equal(little.Portals.ToArray(), big.Portals.ToArray());
        Assert.Equal(little.Groups[0].PortalBounds, big.Groups[0].PortalBounds);
        Assert.Equal(source, big.ToArray(Endianness.Little));
    }

    [Fact]
    public void BuildNv2Models_builds_portal_quads_with_explicit_portal_bounds()
    {
        var models = NavigationSceneBuilder.BuildNv2Models(ReadNv2ViewFixture(), true);
        var portals = Assert.Single(models, m => m.Name == "Nv2PortalExtents");
        Assert.Equal(8, portals.VertexCount); // two finite horizontal portals
        Assert.Equal(12, portals.IndexCount);
        Assert.True(portals.BlendEnabled);
        Assert.False(portals.WriteDepth);
        Assert.DoesNotContain(models, m => m.Name.Contains("Triangle"));
        var boxes = Assert.Single(models, m => m.Name == "Nv2GroupBoxes");
        Assert.Equal(RenderMode.Line, boxes.RenderModeOverride);
    }

    private static void AssertColors(
        Model3D expected,
        Model3D actual,
        int fromVertex,
        int toVertex,
        bool dimmed)
    {
        for (int vertex = fromVertex; vertex < toVertex; vertex++)
        {
            for (int channel = 0; channel < 4; channel++)
            {
                int index = vertex * 4 + channel;
                float expectedValue = expected.Colors[index];
                if (dimmed && channel < 3)
                {
                    expectedValue *= 0.3f;
                }

                Assert.Equal(expectedValue, actual.Colors[index]);
            }
        }
    }

    private static ZonFile ReadZonFixture()
    {
        byte[] file = new byte[0x1C4];
        WriteUInt32(file, 0x00, ZonFile.ArcadeVersion);
        WriteUInt32(file, 0x04, (uint)file.Length);
        WriteUInt32(file, 0x08, 2); // zone count
        WriteUInt32(file, 0x0C, 0x10); // zone table offset

        // Zone 0: 2 nodes at 0x38.
        WriteUInt32(file, 0x10, 0);
        WriteUInt32(file, 0x14, 0x0000ABCD);
        WriteUInt16(file, 0x18, 2);
        WriteUInt16(file, 0x1A, 0);
        WriteUInt32(file, 0x1C, 0);
        WriteUInt32(file, 0x20, 0x38);

        // Zone 1: 1 node at 0x140.
        WriteUInt32(file, 0x24, 1);
        WriteUInt32(file, 0x28, 0x0000DEF0);
        WriteUInt16(file, 0x2C, 1);
        WriteUInt16(file, 0x2E, 0);
        WriteUInt32(file, 0x30, 0);
        WriteUInt32(file, 0x34, 0x140);

        // Node 0 @0x38: id 1, 1 active link to node id 2, at (0,0,0).
        WriteUInt16(file, 0x38, 1);
        file[0x3A] = 0;
        file[0x3B] = 1;
        WriteUInt32(file, 0x3C, 0x00001111);
        WriteUInt32(file, 0x44, 2); // link id
        WriteUInt32(file, 0x48, 100); // link distance
        WriteSingle(file, 0xA4, 0);
        WriteSingle(file, 0xB0, 1);

        // Node 1 @0xBC: id 2, no links, at (100,0,0).
        WriteUInt16(file, 0xBC, 2);
        file[0xBE] = 0;
        file[0xBF] = 0;
        WriteUInt32(file, 0xC0, 0x00002222);
        WriteSingle(file, 0x128, 100);
        WriteSingle(file, 0x134, 1);

        // Node 2 @0x140 (zone 1): id 3, no links, at (0,200,0).
        WriteUInt16(file, 0x140, 3);
        file[0x142] = 1;
        file[0x143] = 0;
        WriteUInt32(file, 0x144, 0x00003333);
        WriteSingle(file, 0x1B0, 200); // position Y (X @0x1AC, Z @0x1B4 stay 0)
        WriteSingle(file, 0x1B8, 1);

        return ZonFile.Read(new MemoryStream(file));
    }

    private static Nv2File ReadNv2ViewFixture() =>
        Nv2File.Read(new MemoryStream(BuildNv2ViewFixture()));

    private static byte[] BuildNv2ViewFixture()
    {
        byte[] file = new byte[0x1DC];

        // File header (0x10).
        WriteUInt16(file, 0x00, 0x050C);
        WriteUInt32(file, 0x04, (uint)file.Length - 0x10);

        // Root GROP chunk.
        WriteFourCC(file, 0x10, "GROP");
        WriteUInt32(file, 0x14, 0x1BC);

        // GROP group header (0x30): 1 child, childType 2, 1 export at +0x30.
        WriteUInt16(file, 0x2C, 1); // childCount
        WriteUInt16(file, 0x2E, 2); // childType
        WriteUInt16(file, 0x40, 1); // exportCount
        WriteUInt32(file, 0x44, 0x30); // exportOffset

        // Export table (1 x 0x10) @0x50.
        WriteUInt32(file, 0x50, 0x1111);
        WriteUInt32(file, 0x54, 0x2222);
        WriteUInt32(file, 0x58, 0x3333);
        WriteUInt32(file, 0x5C, 0x4444);

        // BSPN chunk @0x60, payload @0x70 (0xF0; block data ends 0x158, 0x10 pad).
        WriteFourCC(file, 0x60, "BSPN");
        WriteUInt32(file, 0x64, 0xF0);

        // BSPN header: 2 plane records @+0x20, block index @+0x50, dataEnd 0xDC.
        // dataEnd + 0x14 = 0xF0 = payload size, 16-aligned.
        WriteUInt32(file, 0x74, 2);
        WriteUInt32(file, 0x78, 0x20);
        WriteUInt32(file, 0x7C, 0x50);
        WriteUInt32(file, 0x80, 0xDC);

        // Plane record 0 @0x90: normal (0,1,0), distance 50, sentinel.
        WriteUInt16(file, 0x90, 1);
        WriteSingle(file, 0x98, 1);
        WriteSingle(file, 0xA0, 50);
        WriteUInt32(file, 0xA4, 0xFFFFFFFF);

        // Block index (1 entry) @0xC0: block at payload + 0x58 = 0xC8.
        WriteUInt32(file, 0xC0, 0x58);

        // Block @0xC8: 3 records of 0x2C starting @0xD4.
        WriteUInt32(file, 0xCC, 3);
        WriteNv2BlockRecord(file, 0xD4, 0, 1, 2, 1, 2, 3, 0, 1, 0, 1750, 14000);
        WriteNv2BlockRecord(file, 0x100, 2, 0, 1, 4, 5, 6, 0, 0, 1, 3128.6f, 485.1f);
        WriteNv2BlockRecord(file, 0x12C, 1, 2, 0, 7, 8, 9, 1, 0, 0, 62.5f, 3625);

        // SBLK chunk @0x160, payload @0x170 (0x6C).
        WriteFourCC(file, 0x160, "SBLK");
        WriteUInt32(file, 0x164, 0x6C);
        WriteUInt32(file, 0x170, 1); // SBLK record count

        // SAFT chunk @0x1A0, 1 record of 0x2C.
        WriteFourCC(file, 0x1A0, "SAFT");
        WriteUInt32(file, 0x1A4, 0x2C);
        for (int i = 0; i < 11; i++)
        {
            WriteUInt32(file, 0x1B0 + i * 4, (uint)(0x500 + i));
        }

        return file;
    }

    private static void WriteNv2BlockRecord(
        Span<byte> file,
        int offset,
        uint index0,
        uint index1,
        uint index2,
        float px,
        float py,
        float pz,
        float nx,
        float ny,
        float nz,
        float tail0,
        float tail1)
    {
        WriteUInt32(file, offset, index0);
        WriteUInt32(file, offset + 4, index1);
        WriteUInt32(file, offset + 8, index2);
        WriteSingle(file, offset + 0x0C, px);
        WriteSingle(file, offset + 0x10, py);
        WriteSingle(file, offset + 0x14, pz);
        WriteSingle(file, offset + 0x18, nx);
        WriteSingle(file, offset + 0x1C, ny);
        WriteSingle(file, offset + 0x20, nz);
        WriteSingle(file, offset + 0x24, tail0);
        WriteSingle(file, offset + 0x28, tail1);
    }

    private static void WriteFourCC(Span<byte> destination, int offset, string fourCC) =>
        Encoding.ASCII.GetBytes(fourCC).CopyTo(destination.Slice(offset, 4));

    private static void WriteUInt16(Span<byte> destination, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), value);

    private static void WriteUInt32(Span<byte> destination, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(offset, 4), value);

    private static void WriteSingle(Span<byte> destination, int offset, float value) =>
        WriteUInt32(destination, offset, unchecked((uint)BitConverter.SingleToInt32Bits(value)));
}
