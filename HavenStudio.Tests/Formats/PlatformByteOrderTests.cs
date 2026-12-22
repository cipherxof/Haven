using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Platform;
using HavenStudio.Formats.Txn;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Formats;

/// <summary>The files of the PS3 are big-endian, those of the Arcade version little-endian.</summary>
public sealed class PlatformByteOrderTests
{
    public static TheoryData<string> Geometries => new("meshes", "fields", "markers");

    [Theory]
    [MemberData(nameof(Geometries))]
    public void A_geometry_is_the_one_of_the_other_byte_order(string kind)
    {
        var (big, little) = (Geometry(kind, Endianness.Big), Geometry(kind, Endianness.Little));

        Assert.Equal(WithMiddleOf(big, little), GeomByteOrder.Swap(big, Endianness.Big));
        Assert.Equal(WithMiddleOf(little, big), GeomByteOrder.Swap(little, Endianness.Little));
    }

    /// <summary>The bytes between the list of chunks and the first chunk are the same in the files of both games.</summary>
    private static byte[] WithMiddleOf(byte[] source, byte[] expected)
    {
        const int afterChunks = 0x20 + 5 * 12, firstChunk = 0x80;
        return [.. expected[..afterChunks], .. source[afterChunks..firstChunk], .. expected[firstChunk..]];
    }

    private static byte[] Geometry(string kind, Endianness order) => kind switch
    {
        "meshes" => GeomFixtures.Build(order, 0x111111, 0x222222),
        "fields" => GeomFixtures.BuildWithFields(order, 0x111111),
        _ => GeomFixtures.BuildWithMarkers(order,
            GeomFixtures.Marker(0x1234, 2, new Vector3(1, 2, 3), GeomFixtures.Marker(0x5678, 4098, Vector3.One)))
    };

    [Fact]
    public void A_model_gets_the_normals_that_the_game_can_read()
    {
        // Along the axes, so that packing them loses nothing.
        float[] normals = [1, 0, 0, 0, -1, 0, 0, 0, 1, 0, 0, -1];
        int[] packed = [1023, 1025 << 11, 511 << 22, unchecked((int)(513u << 22))];
        var big = Model(Endianness.Big, MdnVertexBuffer.FormatDecTri, element => element.GetIntData().AddRange(packed));
        var little = Model(Endianness.Little, MdnVertexBuffer.FormatFloat, element => element.GetFloatData().AddRange(normals));

        Assert.Equal(little, MdnByteOrder.Swap(big, Endianness.Big));
        Assert.Equal(big, MdnByteOrder.Swap(little, Endianness.Little));
        Assert.Throws<InvalidDataException>(() => MdnByteOrder.Swap(big, Endianness.Little));
    }

    private static byte[] Model(Endianness order, int format, Action<MdnVertexElement> addNormals)
    {
        var model = Square((int)Hash("textures"));
        var normals = model.VertexBuffers[0].GetElementByType(MdnVertexBuffer.TypeNormals);
        normals.Format = format;
        addNormals(normals);
        model.VertexBuffers[0].Elements.Add(normals);
        using var stream = new MemoryStream();
        MdnFile.Write(stream, model, order);
        return stream.ToArray();
    }

    [Fact]
    public void A_texture_list_is_the_one_of_the_other_byte_order()
    {
        var big = TextureList("list", "first", "second");
        using var stream = new MemoryStream();
        new TxnFile(new MemoryStream(big), Endianness.Big).Save(stream, Endianness.Little);

        Assert.Equal(stream.ToArray(), TxnByteOrder.Swap(big, Endianness.Big));
        Assert.Equal(big, TxnByteOrder.Swap(stream.ToArray(), Endianness.Little));
    }

    [Fact]
    public void Volumes_and_particles_are_changed_field_by_field()
    {
        Assert.Equal(Volume(Endianness.Little), VlmByteOrder.Swap(Volume(Endianness.Big), Endianness.Big));
        Assert.Equal(Particles(Endianness.Little), PtlByteOrder.Swap(Particles(Endianness.Big), Endianness.Big));
        Assert.Throws<InvalidDataException>(() => VlmByteOrder.Swap(Volume(Endianness.Big)[..0x60], Endianness.Big));
    }

    /// <summary>One volume with one box of one plane.</summary>
    private static byte[] Volume(Endianness order) => Write(order, writer =>
    {
        writer.Write("vlm\0"u8.ToArray());
        Words(writer, 2, 3, 1);
        // Ten values, where the box is, and four bytes that the game uses for itself.
        Words(writer, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 8);
        writer.Write(new byte[] { 1, 2, 3, 4 });
        Words(writer, 21, 22, 23, 24, 25, 26, 27, 28, 0, 29);
        writer.Write((ushort)7);
        writer.Write((ushort)1);
        writer.Write(new byte[] { 5, 6, 7, 8 });
        Words(writer, 31, 32, 33, 34, 35, 36, 37, 38);
    });

    /// <summary>One record of each kind.</summary>
    private static byte[] Particles(Endianness order) => Write(order, writer =>
    {
        writer.Write("PTL "u8.ToArray());
        writer.Write(new byte[12]);
        // Count and offset of the second and third kind, then of the fourth and fifth.
        Words(writer, 1, 1, 0x44, 0x54, 1, 0x64, 1, 0x74);
        Words(writer, 1, 2, 3, 4);
        writer.Write((ushort)5);
        writer.Write((ushort)6);
        writer.Write(new byte[] { 1, 2, 3, 4 });
        Words(writer, 7, 8, 9);
        for (ushort value = 10; value < 14; value++)
        {
            writer.Write(value);
        }
        Words(writer, 14, 15);
        Words(writer, 16, 17, 18, 19, 20, 21, 22, 23);
    });

    private static byte[] Write(Endianness order, Action<EndianBinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new EndianBinaryWriter(stream, order, leaveOpen: true))
        {
            write(writer);
        }
        return stream.ToArray();
    }

    private static void Words(EndianBinaryWriter writer, params uint[] values)
    {
        foreach (var value in values)
        {
            writer.Write(value);
        }
    }

    [Fact]
    public void Texture_data_keeps_its_pixels()
    {
        var big = TextureData(".dld", ("list", 0, DldPriority.Main, 10), ("list", 1, DldPriority.Mipmaps, 11));
        var little = TextureContainer.Build(
            new DldFile(new MemoryStream(big), Endianness.Big), WorkspacePath.Physical("/cache.dld"), Endianness.Little);

        Assert.Equal(little, DldByteOrder.Swap(big, Endianness.Big));
        Assert.Equal(big, DldByteOrder.Swap(little, Endianness.Little));
    }
}
