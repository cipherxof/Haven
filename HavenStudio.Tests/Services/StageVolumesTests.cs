using HavenStudio.Extensions;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

public sealed class StageVolumesTests
{
    /// <summary>The header of a .vlm file of the game without volumes.</summary>
    private static readonly byte[] EmptyBig = [.. "vlm\0"u8, 0, 0, 0, 0x10, 0, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] EmptyLittle = [.. "vlm\0"u8, 0x10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public async Task Volumes_of_the_collision_are_emptied_in_every_archive(Endianness byteOrder)
    {
        using var temp = new TempDirectory();
        var sounds = Volumes(byteOrder, 5);
        // An archive of an update has the volumes again, and the game uses those.
        var folder = WriteStage(temp, "n001a",
            ("cache.dar", Dar(("n001a.vlm", Volumes(byteOrder, 8)), ("sd_n001a.vlm", sounds))),
            ("cache_013000.dar", Dar(("n001a.vlm", Volumes(byteOrder, 6)), ("crate.mdn", [1, 2, 3]))));
        var stage = await OpenAsync(folder, byteOrder);

        var update = StageVolumes.UpdateForOneGroup(stage, groupsBefore: 8);

        Assert.Null(update.Warning);
        Assert.Contains("emptied n001a.vlm", update.Notice);
        stage.Apply(update.Changes);
        var saved = await OpenAsync(folder, byteOrder);
        var empty = byteOrder == Endianness.Big ? EmptyBig : EmptyLittle;
        Assert.Equal(empty, Read(saved, "cache.dar", "n001a.vlm"));
        Assert.Equal(empty, Read(saved, "cache_013000.dar", "n001a.vlm"));
        Assert.Equal(sounds, Read(saved, "cache.dar", "sd_n001a.vlm"));
        Assert.Equal([1, 2, 3], Read(saved, "cache_013000.dar", "crate.mdn"));
    }

    [Fact]
    public async Task Volumes_that_are_empty_already_stay_as_they_are()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n002a", ("cache.dar", Dar(("n002a.vlm", EmptyBig)))), Endianness.Big);

        var update = StageVolumes.UpdateForOneGroup(stage, groupsBefore: 1);

        Assert.Equal((0, null, null), (update.Changes.Count, update.Notice, update.Warning));
    }

    [Fact]
    public async Task A_stage_without_volumes_that_can_be_read_gets_a_warning()
    {
        using var temp = new TempDirectory();
        // The size in the header does not fit the file, so nobody knows what it is.
        var damaged = Volumes(Endianness.Big, 8)[..^1];
        var stage = await OpenAsync(WriteStage(temp, "n001a",
            ("cache.dar", Dar(("n001a.vlm", damaged), ("sd_n001a.vlm", Volumes(Endianness.Big, 5))))), Endianness.Big);

        var update = StageVolumes.UpdateForOneGroup(stage, groupsBefore: 8);

        Assert.Empty(update.Changes);
        Assert.Null(update.Notice);
        Assert.Contains("The stage had 8 collision groups", update.Warning);
        Assert.Null(StageVolumes.UpdateForOneGroup(stage, groupsBefore: 1).Warning);
    }

    /// <summary>A file with a header that says how many volumes follow.</summary>
    internal static byte[] Volumes(Endianness byteOrder, int count)
    {
        using var stream = new MemoryStream();
        using (var writer = new EndianBinaryWriter(stream, byteOrder, leaveOpen: true))
        {
            var volumes = new byte[count * 0x30];
            writer.Write("vlm\0"u8.ToArray());
            writer.Write((uint)(0x10 + volumes.Length));
            writer.Write(0u);
            writer.Write((uint)count);
            writer.Write(volumes);
        }
        return stream.ToArray();
    }

    private static async Task<WorkspaceCatalog> OpenAsync(string folder, Endianness byteOrder)
    {
        var stage = new WorkspaceCatalog(folder, byteOrder);
        await stage.ScanAsync();
        return stage;
    }

    private static byte[] Read(WorkspaceCatalog stage, string archive, string name) =>
        stage.ReadAllBytes(WorkspacePath.ArchiveEntry(Path.Combine(stage.RootPath, archive), name));
}
