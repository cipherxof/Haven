using System.Text;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Platform;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

/// <summary>Models and textures that come from files of the user.</summary>
public sealed class ModelFileImportTests
{
    [Fact]
    public async Task A_model_comes_with_a_new_list_for_its_textures()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(HouseStage(temp));

        var import = ModelFileImport.Prepare(
            stage,
            // "face" is a number too, and yet the name of a texture.
            Write(temp, "crate.mdn", Model("props", "wood", "nails", "face")),
            [Picture(temp, "wood", 5), Picture(temp, $"{Hash("nails"):X8}", 6), Picture(temp, "face", 7)]);

        Assert.Equal(("crate", "cache.dar", false, false), (import.Name, import.FileName, import.IsReplacement, import.IsConverted));
        Assert.Equal((3, 0), (import.NewTextures, import.ReplacedTextures));
        Assert.Empty(import.Warnings);
        stage.Edit(import.BuildChanges());
        Assert.Equal(["cache.dar::crate.mdn", "cache.dlz"], Edited(stage).Where(path => !path.Contains(".txn")));
        stage.SaveEdits();

        var reopened = await OpenAsync(stage.RootPath);
        Assert.Equal([5, 6, 7], Fills(reopened, "crate.mdn", "wood", "nails", "face"));
        Assert.Equal([9], Fills(reopened, "house.mdn", "brick"));
        // The game names lists after the hash when nobody knows the name.
        var list = Assert.Single(reopened.Snapshot!.WithExtension(".txn"), file => file.Name != "house.txn");
        Assert.Contains(list.Name, new[] { "props.txn", $"{Hash("props"):x6}.txn" });
        Assert.All(
            new TxnTextureEditorService(list.Path, reopened).Entries,
            entry => Assert.Equal(Hash("props"), entry.Info.TriId));

        var again = ModelFileImport.Prepare(reopened, temp.GetPath("in/crate.mdn"), [temp.GetPath("in/wood.dds")]);
        Assert.Equal((true, 0, 1), (again.IsReplacement, again.NewTextures, again.ReplacedTextures));
        Assert.Empty(again.BuildChanges());
    }

    [Fact]
    public async Task A_texture_of_the_stage_is_replaced_in_all_lists_and_new_ones_join_the_list_of_the_model()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "stage",
            ("cache.dar", Dar(("house.mdn", Model("house", "brick")), ("wall.mdn", Model("wall", "brick", "sand")))),
            ("cache.qar", Qar(("house.txn", TextureList("house", "brick")), ("wall.txn", TextureList("wall", "sand", "brick")))),
            ("cache.dlz", TextureData(".dlz",
                ("house", 0, DldPriority.Main, 1), ("wall", 0, DldPriority.Main, 2), ("wall", 1, DldPriority.Main, 3)))));

        var import = ModelFileImport.Prepare(
            stage,
            Write(temp, "crate.mdn", Model("house", "brick", "wood")),
            [Picture(temp, "brick", 7), Picture(temp, "wood", 8)]);
        stage.Edit(import.BuildChanges());

        Assert.Equal((1, 1), (import.NewTextures, import.ReplacedTextures));
        Assert.Equal([7, 8], Fills(stage, "crate.mdn", "brick", "wood"));
        Assert.Equal([7, 8], Entries(stage, "house.txn"));
        Assert.Equal([2, 7], Entries(stage, "wall.txn"));
        Assert.Equal(2, stage.Snapshot!.WithExtension(".txn").Count());
    }

    [Fact]
    public async Task Texture_data_of_another_list_is_never_replaced()
    {
        using var temp = new TempDirectory();
        // The data of "props" is there, but its list has another name.
        var stage = await OpenAsync(WriteStage(temp, "stage",
            ("cache.dar", Dar(("house.mdn", Model("house", "brick")))),
            ("cache.qar", Qar(("house.txn", TextureList("props", "brick")))),
            ("cache.dlz", TextureData(".dlz", ("props", 0, DldPriority.Main, 9)))));

        var import = ModelFileImport.Prepare(
            stage, Write(temp, "crate.mdn", Model("props", "wood")), [Picture(temp, "wood", 5)]);
        stage.Edit(import.BuildChanges());

        Assert.Equal([5], Fills(stage, "crate.mdn", "wood"));
        Assert.Equal([9], Fills(stage, "house.mdn", "brick"));
    }

    [Fact]
    public async Task What_does_not_fit_is_reported()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(HouseStage(temp));
        var shared = await OpenAsync(WriteStage(temp, "shared",
            ("resident.dar", Dar(("crate.mdn", Model("etc")))),
            ("resident.qar", Qar(("etc.txn", TextureList("etc", "metal"))))));

        var import = ModelFileImport.Prepare(
            stage,
            Write(temp, "crate.mdn", Model("props", "wood", "brick", "metal", "lost")),
            [Picture(temp, "wood", 5), Picture(temp, "wod", 6)],
            shared);

        Assert.Equal(3, import.Warnings.Count);
        Assert.Contains("another model with the name crate", import.Warnings[0]);
        Assert.StartsWith("wod.dds is left out", import.Warnings[1]);
        Assert.Contains(TxnTextureDumpService.GetName(Hash("lost")), import.Warnings[2]);
        foreach (var known in new[] { "wood", "brick", "metal" })
        {
            Assert.DoesNotContain(TxnTextureDumpService.GetName(Hash(known)), import.Warnings[2]);
        }

        Assert.Throws<InvalidDataException>(() => Prepare("damaged.mdn", [1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => Prepare("my crate.mdn", Model("props")));
        Assert.Throws<InvalidDataException>(() => Prepare("crate.mdn", Model("props", "bad"), Write(temp, "bad.dds", [1])));
        var empty = await OpenAsync(WriteStage(temp, "empty", ("empty.gcx", [1])));
        Assert.Throws<InvalidOperationException>(() => ModelFileImport.Prepare(empty, temp.GetPath("in/crate.mdn"), []));
        Assert.Empty(stage.UnsavedFiles);

        void Prepare(string name, byte[] data, params string[] pictures) =>
            ModelFileImport.Prepare(stage, Write(temp, name, data), pictures);
    }

    [Fact]
    public async Task A_model_of_the_other_game_gets_the_byte_order_of_the_stage()
    {
        using var temp = new TempDirectory();
        var house = MdnByteOrder.Swap(Model("house"), Endianness.Big);
        var folder = WriteStage(temp, "stage",
            ("data.cnf", Encoding.Latin1.GetBytes("house.mdn\nstage.geom\n")), ("house.mdn", house));
        var stage = new WorkspaceCatalog(folder, Endianness.Little);
        await stage.ScanAsync();
        var crate = Model("house");

        var import = ModelFileImport.Prepare(stage, Write(temp, "crate.mdn", crate), []);
        stage.Apply(import.BuildChanges());

        Assert.True(import.IsConverted);
        Assert.Equal(MdnByteOrder.Swap(crate, Endianness.Big), File.ReadAllBytes(Path.Combine(folder, "crate.mdn")));
        // The game does not load loose files that are not listed.
        Assert.Equal("house.mdn\ncrate.mdn\nstage.geom\n", File.ReadAllText(Path.Combine(folder, "data.cnf")));
    }

    [Fact]
    public async Task A_model_has_a_picture_before_it_is_saved()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(HouseStage(temp));
        using var stream = new MemoryStream();
        MdnFile.Write(stream, Square(0x77), EndianBinaryReader.DefaultEndianness);
        stage.Edit(ModelFileImport.Prepare(stage, Write(temp, "crate.mdn", stream.ToArray()), []).BuildChanges());
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        using var tray = new PrefabTrayViewModel(
            library, new ModelThumbnails(temp.GetPath("thumbnails"), openStage: () => stage));
        tray.SetStage(
            new GameStage("stage", stage.RootPath, string.Empty),
            stage.Snapshot!.WithExtension(".mdn").ToDictionary(
                file => Hash(Path.GetFileNameWithoutExtension(file.Name)), file => file.Path),
            stage.Snapshot);

        tray.Filter = "house";
        tray.Show(Hash("crate"));

        Assert.Equal(("crate", ""), (tray.Selected?.Title, tray.Filter));
        var picture = await tray.Thumbnails.GetPictureAsync(tray.Selected!.Source).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, picture?.TriangleCount);
    }

    private static string HouseStage(TempDirectory temp) => WriteStage(temp, "stage",
        ("cache.dar", Dar(("house.mdn", Model("house", "brick")))),
        ("cache.qar", Qar(("house.txn", TextureList("house", "brick")))),
        ("cache.dlz", TextureData(".dlz", ("house", 0, DldPriority.Main, 9))));

    private static string Write(TempDirectory temp, string name, byte[] data)
    {
        Directory.CreateDirectory(temp.GetPath("in"));
        var path = temp.GetPath($"in/{name}");
        File.WriteAllBytes(path, data);
        return path;
    }

    private static string Picture(TempDirectory temp, string name, byte fill)
    {
        Directory.CreateDirectory(temp.GetPath("in"));
        var path = temp.GetPath($"in/{name}.dds");
        DdsFile.Create(path, 4, 4, "DXT1", 1, Enumerable.Repeat(fill, 8).ToArray());
        return path;
    }

    private static string[] Edited(IWorkspaceCatalog stage) => stage.UnsavedFiles
        .Select(path => path.IsArchiveEntry ? $"{Path.GetFileName(path.PhysicalPath)}::{path.FileName}" : path.FileName)
        .Order(StringComparer.Ordinal)
        .ToArray();

    private static WorkspacePath Find(IWorkspaceCatalog stage, string name) =>
        stage.Snapshot!.Files.Single(file => file.Name == name).Path;

    /// <summary>The first byte of the data that the viewport finds for textures of a model.</summary>
    private static int[] Fills(IWorkspaceCatalog stage, string model, params string[] textures)
    {
        using var stream = stage.OpenRead(Find(stage, model));
        Assert.True(new MdnTextureResolver().TryResolveAll(MdnFile.Read(stream), stage, out var resolved));
        return textures.Select(name => (int)resolved[Hash(name)].Data[0]).ToArray();
    }

    private static int[] Entries(IWorkspaceCatalog stage, string list) =>
        new TxnTextureEditorService(Find(stage, list), stage).Entries.Select(entry => (int)entry.MainTexture!.Data[0]).ToArray();
}
