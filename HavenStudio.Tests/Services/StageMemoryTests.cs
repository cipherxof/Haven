using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dci;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Platform;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

public sealed class StageMemoryTests
{
    /// <summary>The size of one image of <see cref="TextureData"/>.</summary>
    private const int Image = 8;

    [Theory]
    [InlineData(".dld")]
    [InlineData(".dlz")]
    public async Task Textures_count_as_video_memory(string extension)
    {
        using var temp = new TempDirectory();
        var stage = await OpenStageAsync(temp, "stage", [$"cache{extension}"],
            ($"cache{extension}", TextureData(extension,
                ("wall", 0, DldPriority.Main, 1), ("wall", 0, DldPriority.Mipmaps, 1), ("wall", 1, DldPriority.Main, 1))));

        Assert.Equal((3 * Image, 0), Sizes(new StageMemoryReader().Read(stage)!));
    }

    /// <summary>Most maps have an image in two pieces with a priority each. sm_dd and sm_ll have more of them.</summary>
    [Fact]
    public async Task Every_piece_of_an_image_counts()
    {
        using var temp = new TempDirectory();
        var data = new DldFile();
        data.Textures.AddRange(new uint[] { 0b0001, 0b0010, 0b0100 }.Select(levels =>
            new DldTexture(2, DldPriority.Main, Hash("wall"), 8, Image, levels, 0, new byte[Image])));
        using var bytes = new MemoryStream();
        data.Save(bytes, Endianness.Big);
        var stage = await OpenStageAsync(temp, "stage", ["cache.dld"], ("cache.dld", bytes.ToArray()));

        Assert.Equal(3 * Image, new StageMemoryReader().Read(stage)!.Video.Used);
    }

    [Fact]
    public async Task Textures_that_the_game_does_not_load_do_not_count()
    {
        using var temp = new TempDirectory();
        var dci = new DciFile();
        var entry = new DciEntry(Hash("wall"), (ushort)DldPriority.Main);
        // The update has a new version of image 0, and the old one is not used any more.
        entry.Set(0, -1);
        entry.Set(5, 0);
        dci.Entries.Add(entry);
        using var dciData = new MemoryStream();
        dci.Save(dciData, Endianness.Big);
        var stage = await OpenStageAsync(temp, "stage", ["cache.dci", "cache_012000.dld", "cache.dld"],
            ("cache.dci", dciData.ToArray()),
            ("cache_012000.dld", TextureData(".dld", ("wall", 5, DldPriority.Main, 1), ("sky", 0, DldPriority.Main, 1))),
            ("cache.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1), ("sky", 0, DldPriority.Main, 1))),
            ("backup.dld", TextureData(".dld", ("old", 0, DldPriority.Main, 1))));

        Assert.Equal(2 * Image, new StageMemoryReader().Read(stage)!.Video.Used);
    }

    [Fact]
    public async Task Other_files_count_as_main_memory()
    {
        using var temp = new TempDirectory();
        var stage = await OpenStageAsync(temp, "stage", ["@cache.qar", "cache_012000.dar", "cache.dar", "n001a.geom", "missing.ptl"],
            ("cache.qar", Qar(("wall.txn", new byte[10]))),
            ("cache_012000.dar", Dar(("tree.mdn", new byte[300]))),
            ("cache.dar", Dar(("tree.mdn", new byte[5000]), ("rock.mdn", new byte[70]))),
            ("n001a.geom", new byte[1000]),
            ("notes.txt", new byte[9999]));

        Assert.Equal((0, 10 + 300 + 70 + 1000), Sizes(new StageMemoryReader().Read(stage)!));
    }

    [Fact]
    public async Task Edits_count_before_they_are_saved()
    {
        using var temp = new TempDirectory();
        var stage = await OpenStageAsync(temp, "stage", ["cache.dld", "n001a.geom"],
            ("cache.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1))), ("n001a.geom", new byte[100]));
        var reader = new StageMemoryReader();
        Assert.Equal((Image, 100), Sizes(reader.Read(stage)!));

        stage.Edit([
            new WorkspaceChange(PathOf(stage, "cache.dld"), TextureData(".dld",
                ("wall", 0, DldPriority.Main, 1), ("wall", 1, DldPriority.Main, 1))),
            new WorkspaceChange(PathOf(stage, "n001a.geom"), new byte[250])
        ]);

        Assert.Equal((2 * Image, 250), Sizes(reader.Read(stage)!));
        stage.SaveEdits();
        Assert.Equal((2 * Image, 250), Sizes(reader.Read(stage)!));
    }

    [Fact]
    public async Task A_stage_without_a_list_of_its_files_has_no_result()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "stage", ("n001a.geom", [1])));

        Assert.Null(new StageMemoryReader().Read(stage));
    }

    [Theory]
    [InlineData(60, MemoryLevel.Good)]
    // The map of the game with the most textures, n006a.
    [InlineData(71.76, MemoryLevel.Caution)]
    [InlineData(72, MemoryLevel.Danger)]
    public void A_map_must_not_need_more_than_the_largest_one_of_the_game(double megabytes, MemoryLevel level) =>
        Assert.Equal(level, new MemoryUse((long)(megabytes * StageMemory.Megabyte), StageMemory.VideoLimit).Level);

    [Fact]
    public async Task Maps_of_the_native_version_count_with_their_size_on_the_PS3()
    {
        using var temp = new TempDirectory();
        var model = ModelWithNormals();
        var folder = WriteStage(temp, "stage",
            ("data.cnf", ".cache\r\ncache.dar\r\nn001a.geom\r\nn001a.nv2\r\nn001a.zon\r\n"u8.ToArray()),
            ("cache.dar", Dar(("tree.mdn", MdnByteOrder.Swap(model, Endianness.Big)))),
            ("n001a.geom", new byte[1000]),
            ("n001a.nv2", new byte[500]),
            ("n001a.zon", new byte[500]));
        var stage = new WorkspaceCatalog(folder, Endianness.Little);
        await stage.ScanAsync();
        // The native version has normals of three times the size.
        Assert.True(stage.Snapshot!.Files.Single(file => file.Name == "tree.mdn").Length > model.Length);

        var reader = new StageMemoryReader();
        var memory = reader.Read(stage)!;

        Assert.Equal(model.Length + 1000 + StageMemory.ShaderSize, memory.Main.Used);
        Assert.Equal(StageMemory.MainLimit, memory.Main.Limit);
        Assert.Equal(memory, reader.Read(stage));
    }

    [Fact]
    public void The_bars_follow_the_open_stage() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var first = await OpenStageAsync(temp, "first", ["n001a.geom"], ("n001a.geom", new byte[3 << 20]));
        var second = await OpenStageAsync(temp, "second", ["n002a.geom"], ("n002a.geom", new byte[7 << 20]));
        using var memory = new StageMemoryViewModel();

        await Task.WhenAll(memory.ShowAsync(first), memory.ShowAsync(second));

        Assert.Equal("7.0 / 28.2 MB", memory.Main!.Text);
        second.Edit([new WorkspaceChange(PathOf(second, "n002a.geom"), new byte[8 << 20])]);
        await memory.ShowAsync(second);
        Assert.Equal("8.0 / 28.2 MB", memory.Main!.Text);
        memory.Clear();
        Assert.False(memory.HasBars);
    });

    [Fact]
    public void Only_maps_have_bars() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        using var memory = new StageMemoryViewModel();

        await memory.ShowAsync(await OpenAsync(WriteStage(temp, "loose", ("n001a.geom", [1]))));
        Assert.False(memory.HasBars);
        Assert.Contains("data.cnf", memory.Problem);

        // The title screen is not a map.
        await memory.ShowAsync(await OpenStageAsync(temp, "nttitle", []));
        Assert.False(memory.HasBars || memory.HasProblem);
    });

    private static byte[] ModelWithNormals()
    {
        var model = Square((int)Hash("wall"));
        var normals = model.VertexBuffers[0].GetElementByType(MdnVertexBuffer.TypeNormals);
        normals.Format = MdnVertexBuffer.FormatDecTri;
        normals.GetIntData().AddRange([1023, 1023, 1023, 1023]);
        model.VertexBuffers[0].Elements.Add(normals);
        using var stream = new MemoryStream();
        MdnFile.Write(stream, model, Endianness.Big);
        return stream.ToArray();
    }

    private static (long Video, long Main) Sizes(StageMemory memory) => (memory.Video.Used, memory.Main.Used);

    private static WorkspacePath PathOf(WorkspaceCatalog stage, string name) =>
        stage.Snapshot!.Files.Single(file => file.Name == name).Path;

    private static Task<WorkspaceCatalog> OpenStageAsync(
        TempDirectory temp, string folder, string[] manifest, params (string Name, byte[] Data)[] files) =>
        OpenAsync(WriteStage(temp, folder,
            [("data.cnf", System.Text.Encoding.Latin1.GetBytes(string.Join("\r\n", [".cache", .. manifest, ""]))), .. files]));
}
