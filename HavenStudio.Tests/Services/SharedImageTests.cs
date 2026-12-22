using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Txn;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

/// <summary>Several textures of a list can be parts of one image. The numbers of the data are those of the images.</summary>
public sealed class SharedImageTests
{
    [Fact]
    public async Task The_viewport_and_the_export_find_the_data_by_image()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteHud(temp, "stage"));

        Assert.Equal([10, 11, 11, 12], Fills(stage));
        var folder = temp.GetPath("out");
        Assert.Equal(new TxnTextureDumpService.DumpSummary(4, 4, 0), TxnTextureDumpService.DumpAll(List(stage), stage, folder));
        var half = DdsFile.Read(Path.Combine(folder, $"{Hash("right"):X8}.dds"));
        Assert.Equal((8, 8, 11), (half.Width, half.Height, half.MainData[0]));
        Assert.Equal((1 + 1 + 1) * 8, half.MipData.Length);
        Assert.Single(DumpOne(stage, temp.GetPath("one")));
    }

    [Fact]
    public async Task A_new_image_keeps_the_parts_and_the_kind_of_data()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteHud(temp, "stage"));
        var service = new TxnTextureEditorService(List(stage), stage);

        service.ReplaceTexture(1, WriteDds(temp, 16, fill: 50));
        service.Save();

        var textures = new TxnTextureEditorService(List(stage), stage);
        Assert.Equal(
            [(0, 0, 8, 8), (0, 0, 8, 16), (8, 0, 8, 16), (0, 0, 8, 8)],
            textures.Entries.Select(entry => ((int)entry.Info.OffsetX, (int)entry.Info.OffsetY, (int)entry.Info.Width, (int)entry.Info.Height)));
        Assert.Equal([10, 50, 50, 12], Fills(stage));
        // This one had all its levels in one record.
        var data = Assert.Single(textures.Containers.Single().Dld.Textures, texture => texture.EntryNumber == 1);
        Assert.Equal(((byte)DldPriority.Mipmaps, 0xFu, 0u, 128u + 32 + 8 + 8 + 8), (data.Priority, data.MipmapCount, data.ParentDataSize, data.DataSize));
    }

    [Theory]
    [InlineData(0, new[] { 11, 11, 12 }, 2)]
    [InlineData(1, new[] { 10, 11, 12 }, 3)]
    [InlineData(3, new[] { 10, 11, 11 }, 2)]
    public async Task The_other_textures_keep_their_data_when_one_is_deleted(int index, int[] left, int images)
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteHud(temp, "stage"));
        var service = new TxnTextureEditorService(List(stage), stage);

        service.DeleteTexture(index);
        service.Save();

        Assert.Equal(left, Fills(stage));
        Assert.Equal(images, new TxnTextureEditorService(List(stage), stage).Containers.Single().Dld.Textures
            .Select(texture => texture.EntryNumber).Distinct().Count());
    }

    [Fact]
    public async Task An_added_texture_gets_the_number_of_its_image()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteHud(temp, "stage"));
        var service = new TxnTextureEditorService(List(stage), stage);

        service.AddTexture(WriteDds(temp, 4, fill: 60), Hash("new"), service.Containers.Single().Path, null);
        service.Save();

        Assert.Equal([10, 11, 11, 12, 60], Fills(stage));
        Assert.Contains(new TxnTextureEditorService(List(stage), stage).Containers.Single().Dld.Textures, texture => texture.EntryNumber == 3);
    }

    [Fact]
    public async Task A_model_brings_an_image_only_once()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(WriteHud(temp, "source"));
        var target = await OpenAsync(WriteStage(temp, "target",
            ("cache.dar", Dar(("other.mdn", Model("other", "brick")))),
            ("cache.qar", Qar(("other.txn", TextureList("other", "brick")))),
            ("cache.dld", TextureData(".dld", ("other", 0, DldPriority.Main, 9)))));

        var import = ModelImporter.Prepare(source, source.Snapshot!.Files.Single(file => file.Name == "hud.mdn").Path, target);
        target.Apply(import.Changes);

        Assert.Empty(import.Warnings);
        Assert.Equal([10, 11, 11, 12], Fills(target));
        Assert.Equal([0u, 1u, 2u], new TxnTextureEditorService(List(target), target).Containers.Single().Dld.Textures
            .Where(texture => texture.HashId == Hash("hud"))
            .Select(texture => texture.EntryNumber).Distinct());
    }

    private static string[] DumpOne(IWorkspaceCatalog stage, string folder)
    {
        TxnTextureDumpService.DumpAll(List(stage), stage, folder, info => info.TexId == Hash("last"));
        return Directory.GetFiles(folder);
    }

    private static WorkspacePath List(IWorkspaceCatalog stage) => stage.Snapshot!.Files.Single(file => file.Name == "hud.txn").Path;

    /// <summary>The first byte of the data that the viewport finds for every texture of the list.</summary>
    private static int[] Fills(IWorkspaceCatalog stage)
    {
        using var stream = stage.OpenRead(List(stage));
        var textures = new TxnFile(stream, Endianness.Big).ImageInfo.Select(info => info.TexId).ToArray();
        var model = new Mdn { TxnFilenameHash = (int)Hash("hud"), Bounds = new MdnBounds() };
        model.Textures.AddRange(textures.Select(texture => new MdnTexture { NameHash = (int)texture }));
        Assert.True(new MdnTextureResolver().TryResolveAll(model, stage, out var resolved));
        var fills = textures.Select(texture => (int)resolved[texture].Data[0]).ToArray();
        Assert.Equal(fills, textures.Select(texture =>
            (int)new MdnTextureResolver().FindStageTexture(stage, texture)!.Faces[0][0].Span[0]));
        return fills;
    }

    /// <summary>Four textures in three images of 8x8. The second and the third are the halves of one image.</summary>
    private static string WriteHud(TempDirectory temp, string folder)
    {
        var list = new TxnFile();
        for (var image = 0; image < 3; image++)
        {
            list.Images.Add(new TxnImage(8, 8, 9, 0xF1, 0, 0));
        }
        Add("first", 0, 0, 8);
        Add("left", 1, 0, 4);
        Add("right", 1, 4, 4);
        Add("last", 2, 0, 8);
        using var text = new MemoryStream();
        list.Save(text, Endianness.Big);

        var data = new DldFile();
        AddData(0, DldPriority.Main, 1, 0, 32);
        AddData(0, DldPriority.Mipmaps, 0xE, 32, 24);
        AddData(1, DldPriority.Mipmaps, 0xF, 0, 56);
        AddData(2, DldPriority.Main, 1, 0, 32);
        AddData(2, DldPriority.Mipmaps, 0xE, 32, 24);
        return WriteStage(temp, folder,
            ("cache.dar", Dar(("hud.mdn", Model("hud", "first", "left", "right", "last")))),
            ("cache.qar", Qar(("hud.txn", text.ToArray()))),
            ("cache.dld", TextureContainer.Build(data, WorkspacePath.Physical("/cache.dld"), Endianness.Big)));

        void Add(string name, int image, ushort x, ushort width)
        {
            var info = new TxnInfo(Hash(name), Hash("hud"), width, 8, x, 0, 0, width / 8f, 1, x / 8f, 0);
            list.ImageInfo.Add(info);
            list.IndexLookup[info] = image;
        }

        void AddData(int image, DldPriority priority, uint levels, uint parentSize, int size) => data.Textures.Add(new DldTexture(
            2, priority, Hash("hud"), parentSize, (uint)size, levels, (uint)image, Enumerable.Repeat((byte)(10 + image), size).ToArray()));
    }

    private static string WriteDds(TempDirectory temp, int size, byte fill)
    {
        var length = 0;
        var levels = 0;
        for (var level = size; level > 0; level /= 2, levels++)
        {
            length += (level + 3) / 4 * ((level + 3) / 4) * 8;
        }
        var path = temp.GetPath("new.dds");
        DdsFile.Create(path, size, size, "DXT1", levels, Enumerable.Repeat(fill, length).ToArray());
        return path;
    }
}
