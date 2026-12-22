using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Dlz;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Services;

public sealed class TextureContainerTests
{
    [Theory]
    [InlineData(".dlz", true)]
    [InlineData(".dlz", false)]
    [InlineData(".dld", true)]
    [InlineData(".dld", false)]
    public async Task Appending_gives_the_same_textures_as_building_the_file_again(string extension, bool hasEndEntry)
    {
        using var temp = new TempDirectory();
        var file = temp.GetPath("cache" + extension);
        var path = WorkspacePath.Physical(file);
        var textures = Enumerable.Range(0, 12).Select(index => Texture(index, index * 17_001 + 5)).ToList();
        File.WriteAllBytes(file, Pack(new DldFile { Textures = textures[..9], HasEndEntry = hasEndEntry }, extension));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Little);
        await workspace.ScanAsync();
        var container = TextureContainer.Read(workspace, path);
        Assert.Equal(hasEndEntry, container.HasEndEntry);
        container.Textures.AddRange(textures[9..]);

        var appended = TextureContainer.Append(workspace, path, container, addedCount: 3);

        // The game's compressed files always end with an empty entry, so those get it back.
        Assert.Equal(Unpack(TextureContainer.Build(container, path, Endianness.Little), extension), Unpack(appended, extension));
        File.WriteAllBytes(file, appended);
        await workspace.ScanAsync();
        var saved = TextureContainer.Read(workspace, path);
        Assert.Equal(hasEndEntry || extension == ".dlz", saved.HasEndEntry);
        Assert.Equal(textures.Select(texture => texture.Data), saved.Textures.Select(texture => texture.Data));
    }

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public void The_packed_size_can_have_either_byte_order(Endianness endianness)
    {
        var data = new byte[300_000];
        new Random(1).NextBytes(data);
        using var stream = new MemoryStream();
        DlzFile.Pack(data).Save(stream, endianness);
        var file = stream.ToArray();
        var segments = 0;
        for (var start = 0; start < file.Length; start += 0x20000, segments++)
        {
            file.AsSpan(start + 12, 4).Reverse();
        }
        Assert.True(segments > 1);

        var archive = new DlzFile(new MemoryStream(file), endianness);

        using var unpacked = new MemoryStream();
        archive.Unpack(unpacked);
        Assert.Equal(data, unpacked.ToArray());
        using var saved = new MemoryStream();
        archive.Save(saved, endianness);
        Assert.Equal(file, saved.ToArray());
    }

    [Fact]
    public void Replacing_the_end_keeps_what_was_packed_before_it()
    {
        // Random data does not get smaller, so there are several segments.
        var data = new byte[500_000];
        new Random(1).NextBytes(data);
        var end = data[..70_000];
        var packed = Save(DlzFile.Pack(data));
        foreach (var position in new[] { 0, 1, 16_383, 16_384, 16_385, 114_688, 240_000, 499_999, 500_000 })
        {
            var archive = Load(packed);
            Assert.Equal(data.Length, archive.UnpackedSize);

            archive.ReplaceEnd(position, end);

            var saved = Save(archive);
            Assert.Equal([.. data[..position], .. end], Unpack(saved, ".dlz"));
            Assert.All(Load(saved).Segs, segment => Assert.InRange(segment.SizeCompressed, 1u, 0x20000u));
            // The game unpacks four chunks at a time into a buffer of 64 KB.
            Assert.All(Load(saved).Segs.SelectMany(segment => segment.SegIndex), chunk => Assert.InRange(chunk.UnpackedSize, 1, 0x4000));
            // Seven chunks of random data fit in a segment.
            var untouched = position / (7 * 0x4000) * 0x20000;
            Assert.Equal(packed[..untouched], saved[..untouched]);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => Load(packed).ReplaceEnd(data.Length + 1, end));
    }

    private static DldTexture Texture(int number, int size)
    {
        var data = new byte[size];
        new Random(number).NextBytes(data);
        return new DldTexture(
            1, number % 2 == 0 ? DldPriority.Main : DldPriority.Mipmaps, 0x1000, (uint)size, (uint)size, 1, (uint)number, data);
    }

    private static byte[] Pack(DldFile container, string extension)
    {
        using var stream = new MemoryStream();
        container.Save(stream, Endianness.Little);
        return extension == ".dlz" ? Save(DlzFile.Pack(stream.ToArray())) : stream.ToArray();
    }

    private static byte[] Unpack(byte[] file, string extension)
    {
        if (extension != ".dlz")
        {
            return file;
        }
        using var stream = new MemoryStream();
        Load(file).Unpack(stream);
        return stream.ToArray();
    }

    private static DlzFile Load(byte[] file) => new(new MemoryStream(file), Endianness.Little);

    private static byte[] Save(DlzFile archive)
    {
        using var stream = new MemoryStream();
        archive.Save(stream, Endianness.Little);
        return stream.ToArray();
    }
}
