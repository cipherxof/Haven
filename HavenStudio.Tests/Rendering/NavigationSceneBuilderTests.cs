using System.Buffers.Binary;
using System.Text;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Extensions;
using HavenStudio.Formats.Nv2;
using HavenStudio.Rendering;

namespace HavenStudio.Tests.Rendering;

public sealed class NavigationSceneBuilderTests
{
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
        var lines = Assert.Single(models, m => m.Name == "Nv2Lines");
        Assert.Equal(4, lines.VertexCount);
        Assert.Equal(6, lines.IndexCount);
        Assert.Equal(RenderMode.Line, lines.RenderModeOverride);
        var boxes = Assert.Single(models, m => m.Name == "Nv2GroupBoxes");
        Assert.Equal(RenderMode.Line, boxes.RenderModeOverride);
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
