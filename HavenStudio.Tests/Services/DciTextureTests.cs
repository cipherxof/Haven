using HavenStudio.Extensions;
using HavenStudio.Formats.Dci;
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

/// <summary>
/// An update of the game replaces an image with an entry of a new number in a file of its own. A .dci file says which.
/// </summary>
public sealed class DciTextureTests
{
    private const string Dci = "cache.dci";
    private const string Base = "cache.dld";
    private const string Update = "cache_012000.dld";

    [Fact]
    public async Task The_viewport_and_the_export_find_the_data_that_the_dci_names()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteUpdatedStage(temp, "stage"));

        Assert.Equal([22, 11], Fills(stage));
        var folder = temp.GetPath("out");
        TxnTextureDumpService.DumpAll(List(stage), stage, folder);
        Assert.Equal(22, DdsFile.Read(Path.Combine(folder, $"{Hash("first"):X8}.dds")).MainData[0]);
    }

    [Fact]
    public async Task A_replaced_image_is_written_where_the_dci_says()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteUpdatedStage(temp, "stage"));
        var service = new TxnTextureEditorService(List(stage), stage);

        service.ReplaceTexture(0, WriteDds(temp, levels: 1, fill: 50));

        Assert.DoesNotContain(service.BuildChanges(), change => change.Path.FileName is Base or Dci);
        service.Save();
        Assert.Equal([50, 11], Fills(stage));
        Assert.Equal([(0u, 10), (1u, 11)], Records(stage, Base, DldPriority.Main));
        Assert.Equal([(2u, 50)], Records(stage, Update, DldPriority.Main));
    }

    [Fact]
    public async Task A_replaced_image_with_new_mipmaps_is_named_in_the_dci()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteUpdatedStage(temp, "stage"));
        var service = new TxnTextureEditorService(List(stage), stage);

        service.ReplaceTexture(1, WriteDds(temp, levels: 3, fill: 50));
        service.Save();

        // The dci does not name the mipmaps of this list, so they have the number of the image.
        Assert.Equal([(1u, 50)], Records(stage, Update, DldPriority.Mipmaps).Concat(Records(stage, Base, DldPriority.Mipmaps)));
        var entry = new TxnTextureEditorService(List(stage), stage).Entries[1];
        Assert.Equal((50, 50), (entry.MainTexture!.Data[0], entry.MipTexture!.Data[0]));
    }

    [Fact]
    public async Task A_deleted_texture_leaves_the_others_their_data()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteUpdatedStage(temp, "stage"));
        var service = new TxnTextureEditorService(List(stage), stage);

        service.DeleteTexture(0);
        service.Save();

        Assert.Equal([11], Fills(stage));
        // The numbers of the entries stay, the dci moves instead.
        Assert.Equal([(0u, 10), (1u, 11)], Records(stage, Base, DldPriority.Main));
        Assert.Empty(Records(stage, Update, DldPriority.Main));
        Assert.Equal([new DciAlias(2, -1), new DciAlias(1, 0), new DciAlias(0, -1)], Table(stage));
    }

    [Fact]
    public async Task A_deleted_texture_moves_images_that_the_dci_does_not_name()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteUpdatedStage(temp, "stage", new DciAlias(2, 0), new DciAlias(0, -1)));
        var service = new TxnTextureEditorService(List(stage), stage);
        Assert.Equal([22, 11], Fills(stage));

        service.DeleteTexture(0);
        service.Save();

        Assert.Equal([11], Fills(stage));
        Assert.Equal([(0u, 10), (1u, 11)], Records(stage, Base, DldPriority.Main));
    }

    [Fact]
    public async Task Data_of_a_list_that_the_dci_switches_off_is_not_used()
    {
        using var temp = new TempDirectory();
        var folder = WriteUpdatedStage(temp, "stage");
        var dci = new DciFile();
        dci.Entries.Add(new DciEntry(Hash("hud"), (ushort)DldPriority.Main) { Offset = DciEntry.DropAll });
        File.WriteAllBytes(Path.Combine(folder, Dci), Bytes(dci));
        var stage = await OpenAsync(folder);
        var service = new TxnTextureEditorService(List(stage), stage);
        Assert.All(service.Entries, entry => Assert.Null(entry.MainTexture));

        service.ReplaceTexture(1, WriteDds(temp, levels: 1, fill: 50));
        service.Save();

        var entries = new TxnTextureEditorService(List(stage), stage).Entries;
        Assert.Null(entries[0].MainTexture);
        Assert.Equal(50, entries[1].MainTexture!.Data[0]);
    }

    [Fact]
    public async Task The_order_of_the_manifest_says_which_dci_counts()
    {
        using var temp = new TempDirectory();
        var folder = WriteUpdatedStage(temp, "stage");
        File.WriteAllBytes(Path.Combine(folder, "cache_d.dci"), WriteDci(new DciAlias(0, 0), new DciAlias(2, -1)));
        File.WriteAllText(Path.Combine(folder, "data.cnf"), ".cache\r\ncache_d.dci\r\ncache.dci\r\n");

        var stage = await OpenAsync(folder);
        Assert.Equal([10, 11], Fills(stage));
    }

    [Fact]
    public async Task An_added_texture_gets_an_entry_of_its_own()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteUpdatedStage(temp, "stage"));
        var service = new TxnTextureEditorService(List(stage), stage);
        var container = service.Containers.Single(found => found.WorkspacePath.FileName == Base).Path;

        service.AddTexture(WriteDds(temp, levels: 1, fill: 60), Hash("new"), container, null);
        service.Save();

        Assert.Equal([22, 11, 60], Fills(stage));
        Assert.Equal([(0u, 10), (1u, 11), (3u, 60)], Records(stage, Base, DldPriority.Main));
        Assert.Contains(new DciAlias(3, 2), Table(stage));
    }

    [Fact]
    public async Task Restored_textures_leave_no_image_in_the_dci_that_the_list_does_not_have()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteUpdatedStage(temp, "stage"));
        var folder = Directory.CreateDirectory(temp.GetPath("textures")).FullName;
        DdsFile.Create(Path.Combine(folder, "only.dds"), 4, 4, "DXT1", 1, Enumerable.Repeat((byte)70, 8).ToArray());
        var service = new TxnTextureEditorService(List(stage), stage);

        service.RestoreFromFolder(folder);
        service.Save();

        Assert.Equal([70], Fills(stage));
        Assert.DoesNotContain(Table(stage), alias => alias.ImageIndex > 0);
    }

    [Fact]
    public async Task A_model_brings_the_data_that_the_dci_names()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(WriteUpdatedStage(temp, "source"));
        var target = await OpenAsync(WriteStage(temp, "target",
            ("cache.dar", Dar(("other.mdn", Model("other", "brick")))),
            ("cache.qar", Qar(("other.txn", TextureList("other", "brick")))),
            (Base, TextureData(".dld", ("other", 0, DldPriority.Main, 9)))));

        Import(source, target);

        Assert.Equal([22, 11], Fills(target));
    }

    [Fact]
    public async Task A_model_that_arrives_in_a_stage_with_a_dci_is_named_in_it()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(WriteUpdatedStage(temp, "source"));
        // The target knows the list already, with an image that has its data in an entry of another number.
        var target = await OpenAsync(WriteStage(temp, "target",
            ("cache.dar", Dar(("other.mdn", Model("hud", "brick")))),
            ("cache.qar", Qar(("hud.txn", TextureList("hud", "brick")))),
            (Base, TextureData(".dld", ("hud", 1, DldPriority.Main, 9))),
            (Dci, WriteDci(new DciAlias(1, 0)))));

        Import(source, target);

        using var stream = target.OpenRead(List(target));
        Assert.Equal(3, new TxnFile(stream, Endianness.Big).ImageInfo.Count);
        Assert.Equal([(1u, 9), (2u, 22), (3u, 11)], Records(target, Base, DldPriority.Main));
        Assert.Equal(
            [new DciAlias(1, 0), new DciAlias(2, 1), new DciAlias(3, 2)],
            Table(target));
    }

    private static void Import(IWorkspaceCatalog source, IWorkspaceCatalog target)
    {
        var model = source.Snapshot!.Files.Single(file => file.Name == "hud.mdn").Path;
        var import = ModelImporter.Prepare(source, model, target);
        Assert.Empty(import.Warnings);
        target.Apply(import.Changes);
    }

    /// <summary>Two textures. The first one was replaced: its data is in entry 2 of the update, not in entry 0.</summary>
    private static string WriteUpdatedStage(TempDirectory temp, string folder, params DciAlias[] aliases) => WriteStage(temp, folder,
        ("cache.dar", Dar(("hud.mdn", Model("hud", "first", "second")))),
        ("cache.qar", Qar(("hud.txn", TextureList("hud", "first", "second")))),
        (Base, TextureData(".dld", ("hud", 0, DldPriority.Main, 10), ("hud", 1, DldPriority.Main, 11))),
        (Update, TextureData(".dld", ("hud", 2, DldPriority.Main, 22))),
        (Dci, WriteDci(aliases.Length > 0 ? aliases : [new DciAlias(2, 0), new DciAlias(1, 1), new DciAlias(0, -1)])));

    private static byte[] WriteDci(params DciAlias[] aliases)
    {
        var dci = new DciFile();
        var entry = new DciEntry(Hash("hud"), (ushort)DldPriority.Main);
        foreach (var alias in aliases)
        {
            entry.Set(alias.EntryNumber, alias.ImageIndex);
        }
        dci.Entries.Add(entry);
        return Bytes(dci);
    }

    private static byte[] Bytes(DciFile dci)
    {
        using var stream = new MemoryStream();
        dci.Save(stream, Endianness.Big);
        return stream.ToArray();
    }

    /// <summary>The table of the main data of the list.</summary>
    private static IReadOnlyList<DciAlias> Table(IWorkspaceCatalog stage)
    {
        using var stream = stage.OpenRead(stage.Snapshot!.Files.Single(file => file.Name == Dci).Path);
        return DciFile.Read(stream, Endianness.Big).Entries.Single(entry => entry.ListHash == Hash("hud")).Aliases;
    }

    /// <summary>The entry numbers of a file with the first byte of their data.</summary>
    private static (uint, int)[] Records(IWorkspaceCatalog stage, string name, DldPriority priority)
    {
        using var stream = stage.OpenRead(stage.Snapshot!.Files.Single(file => file.Name == name).Path);
        return new DldFile(stream, Endianness.Big).Textures
            .Where(texture => texture.Priority == (byte)priority)
            .Select(texture => (texture.EntryNumber, (int)texture.Data[0]))
            .Order()
            .ToArray();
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

    private static string WriteDds(TempDirectory temp, int levels, byte fill)
    {
        var path = temp.GetPath("new.dds");
        DdsFile.Create(path, 4, 4, "DXT1", levels, Enumerable.Repeat(fill, levels * 8).ToArray());
        return path;
    }
}
