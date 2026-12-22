using System.Text;
using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Qar;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Formats;

/// <summary>
/// The Arcade stages hold little-endian files, but their archive tables and the start of each MDN stay
/// big-endian.
/// </summary>
public sealed class ArcadeFormatTests
{
    [Theory]
    [InlineData(".qar", Endianness.Big, Endianness.Big)]
    [InlineData(".qar", Endianness.Big, Endianness.Little)]
    [InlineData(".qar", Endianness.Little, Endianness.Big)]
    [InlineData(".qar", Endianness.Little, Endianness.Little)]
    [InlineData(".dar", Endianness.Big, Endianness.Big)]
    [InlineData(".dar", Endianness.Big, Endianness.Little)]
    [InlineData(".dar", Endianness.Little, Endianness.Big)]
    [InlineData(".dar", Endianness.Little, Endianness.Little)]
    public void Archive_order_is_found_whatever_the_stage_order_is(
        string extension,
        Endianness actual,
        Endianness preferred)
    {
        using var stream = new MemoryStream(BuildArchive(extension, actual));

        Assert.Equal(actual, ArchiveByteOrder.Detect(stream, extension, preferred));
        Assert.Equal(0, stream.Position);
    }

    [Theory]
    [InlineData(".qar")]
    [InlineData(".dar")]
    public void An_unreadable_archive_keeps_the_stage_order(string extension)
    {
        using var stream = new MemoryStream(Enumerable.Repeat((byte)0xEE, 64).ToArray());

        Assert.Equal(Endianness.Little, ArchiveByteOrder.Detect(stream, extension, Endianness.Little));
    }

    [Theory]
    [InlineData(".qar")]
    [InlineData(".dar")]
    public async Task A_little_endian_stage_reads_and_saves_big_endian_archives(string extension)
    {
        using var temp = new TempDirectory();
        var archivePath = temp.GetPath("cache" + extension);
        File.WriteAllBytes(archivePath, BuildArchive(extension, Endianness.Big));
        var catalog = new WorkspaceCatalog(temp.Path, Endianness.Little);
        var snapshot = await catalog.ScanAsync();
        var model = snapshot.Files.Single(file => file.Name == "model.mdn");

        catalog.Replace(model.Path, Encoding.ASCII.GetBytes("a longer replacement"));

        Assert.Equal(Endianness.Big, ArchiveByteOrder.Detect(archivePath, Endianness.Little));
        using var reader = new StreamReader(catalog.OpenRead(model.Path));
        Assert.Equal("a longer replacement", reader.ReadToEnd());
    }

    [Fact]
    public void Primitive_header_is_one_packed_value_in_both_byte_orders()
    {
        // Header of the first polygon list in block 0 of the Arcade n012a.geom: four polygons.
        var bytes = new byte[0x20 + 4 * 8];
        new byte[] { 0x12, 0x20, 0x00, 0x04 }.CopyTo(bytes, 0);
        bytes[0x20 + 3] = 7;

        using var reader = new EndianBinaryReader(new MemoryStream(bytes), Endianness.Little);
        var primitive = new Geom(reader);

        Assert.Equal(Geom.Primitive.GEO_POLY, primitive.GetPrimType());
        Assert.Equal(4, primitive.Length);
        Assert.Equal(0x04002012u, primitive.Flag);
        Assert.Equal(7, primitive.Poly![0].Data[3]);
        Assert.Equal(bytes.Length, reader.BaseStream.Position);
        Assert.Equal(bytes, Write(primitive, Endianness.Little));
        Assert.Equal([0x04, 0x00, 0x20, 0x12], Write(primitive, Endianness.Big)[..4]);
    }

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public void Model_magic_and_texture_hash_are_always_big_endian(Endianness endianness)
    {
        var model = new Mdn { TxnFilenameHash = 0x004290F5, Bounds = new MdnBounds() };
        model.Bones.Add(new MdnBone { NameHash = 0x1234 });
        using var stream = new MemoryStream();
        MdnFile.Write(stream, model, endianness);

        Assert.Equal("4D444E20004290F5", Convert.ToHexString(stream.ToArray(), 0, 8));
        stream.Position = 0;
        var restored = MdnFile.Read(stream);
        Assert.Equal(endianness == Endianness.Big, restored.BigEndian);
        Assert.Equal(0x004290F5, restored.TxnFilenameHash);
        Assert.Equal(0x1234, Assert.Single(restored.Bones).NameHash);
    }

    private static byte[] Write(Geom primitive, Endianness endianness)
    {
        using var stream = new MemoryStream();
        using var writer = new EndianBinaryWriter(stream, endianness);
        primitive.WriteTo(writer);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildArchive(string extension, Endianness endianness)
    {
        using var stream = new MemoryStream();
        if (extension == ".qar")
        {
            var qar = new Qar();
            qar.Entries.Add(new QarEntry { Filename = "model.mdn", Data = [1, 2, 3, 4, 5] });
            qar.Entries.Add(new QarEntry { Filename = "other.txn", Data = [6] });
            QarFile.Write(stream, qar, endianness);
        }
        else
        {
            var dar = new Dar();
            dar.Entries.Add(new DarEntry("model.mdn", [1, 2, 3, 4, 5]));
            dar.Entries.Add(new DarEntry("other.lt3", [6]));
            DarFile.Write(stream, dar, endianness);
        }
        return stream.ToArray();
    }
}
