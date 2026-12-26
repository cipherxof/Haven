using System.Text;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

public sealed class ModelImporterTests
{
    private const string Manifest = "cache.dar\r\ncrate.mdn\r\ncache/crate.mdn\r\nold_crate.mdn\r\nstage.geom";

    [Theory]
    [InlineData("crate.mdn", "cache.dar\r\nold_crate.mdn\r\nstage.geom")]
    [InlineData("CACHE.dar", "crate.mdn\r\ncache/crate.mdn\r\nold_crate.mdn\r\nstage.geom")]
    [InlineData("stage.geom", "cache.dar\r\ncrate.mdn\r\ncache/crate.mdn\r\nold_crate.mdn\r\n")]
    [InlineData("crate.md", Manifest)]
    public void Only_the_lines_of_a_deleted_file_are_removed(string file, string left) =>
        Assert.Equal(left, ModelImporter.RemoveFromManifest(Manifest, file));

    [Fact]
    public async Task A_model_arrives_with_the_textures_it_uses()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(CrateStage(temp));
        var target = await OpenAsync(HouseStage(temp));

        var import = Prepare(source, "crate.mdn", target);

        Assert.Empty(import.Warnings);
        Assert.Equal(2, import.TextureCount);
        Assert.Equal(["cache.dar", "cache.qar", "cache0.dlz", "cache1.dlz"], import.FileNames.Order());
        Assert.DoesNotContain(target.Snapshot!.Files, file => file.Name == "crate.mdn");

        target.Apply(import.Changes);
        var reopened = await OpenAsync(target.RootPath);

        Assert.Equal([1, 3], Fills(reopened, "crate.mdn", ["wood", "nails"]));
        Assert.Equal([9], Fills(reopened, "house.mdn", ["brick"]));
        // Only the used rows of the big list are copied, and both parts of a texture keep their own file.
        var list = reopened.Snapshot!.Files.Single(file => file.Name == "props.txn");
        Assert.True(list.IsArchiveEntry);
        Assert.Equal(1, Count(reopened, "cache0.dlz", DldPriority.Main, "props", 0));
        Assert.Equal(1, Count(reopened, "cache1.dlz", DldPriority.Mipmaps, "props", 0));
        Assert.Empty(Prepare(source, "crate.mdn", reopened).Changes);
    }

    [Fact]
    public async Task Several_models_share_the_textures_that_they_have_in_common()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(WriteStage(temp, "source",
            ("cache.dar", Dar(
                ("crate.mdn", Model("props", "wood", "nails")), ("shelf.mdn", Model("props", "wood", "paint")),
                ("tree.mdn", Model("props", "leaf")))),
            ("cache.qar", Qar(("props.txn", TextureList("props", "paint", "wood", "leaf", "nails")))),
            ("cache.dlz", TextureData(".dlz",
                ("props", 0, DldPriority.Main, 1), ("props", 1, DldPriority.Main, 2),
                ("props", 2, DldPriority.Main, 3), ("props", 3, DldPriority.Main, 4)))));
        var shared = await OpenAsync(WriteStage(temp, "shared", ("resident.dar", Dar(("tree.mdn", Model("props", "leaf"))))));
        var target = await OpenAsync(HouseStage(temp));

        var import = ModelImporter.Prepare(
            source, new[] { "crate", "tree", "shelf", "crate", "unknown" }.Select(Hash), target, shared);
        target.Apply(import.Changes);

        Assert.Empty(import.Warnings);
        Assert.Equal((2, 3), (import.ModelCount, import.TextureCount));
        Assert.Equal(import.Changes.Count, import.Changes.DistinctBy(change => change.Path).Count());
        Assert.Equal([2, 4], Fills(target, "crate.mdn", ["wood", "nails"]));
        Assert.Equal([2, 1], Fills(target, "shelf.mdn", ["wood", "paint"]));
        Assert.Equal([9], Fills(target, "house.mdn", ["brick"]));
        Assert.DoesNotContain(target.Snapshot!.Files, file => file.Name == "tree.mdn");
    }

    [Fact]
    public async Task Textures_join_a_list_that_the_stage_already_has()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(CrateStage(temp));
        var target = await OpenAsync(WriteStage(temp, "target",
            ("cache.dar", Dar(("house.mdn", Model("props", "wood")))),
            ("cache.qar", Qar(("props.txn", TextureList("props", "wood")))),
            ("cache.dlz", TextureData(".dlz", ("props", 0, DldPriority.Main, 7)))));

        target.Apply(Prepare(source, "crate.mdn", target).Changes);

        Assert.Equal([7, 3], Fills(target, "crate.mdn", ["wood", "nails"]));
        Assert.Equal(1, Count(target, "cache.dlz", DldPriority.Main, "props", 1));
    }

    [Fact]
    public async Task Texture_data_moves_to_a_free_object_id()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(CrateStage(temp));
        var target = await OpenAsync(WriteStage(temp, "target",
            ("cache.dar", Dar(("house.mdn", Model("house", "brick")))),
            ("cache.qar", Qar(("house.txn", TextureList("props", "brick")))),
            ("cache.dlz", TextureData(".dlz", ("props", 0, DldPriority.Main, 9)))));

        target.Apply(Prepare(source, "crate.mdn", target).Changes);

        Assert.Equal([1, 3], Fills(target, "crate.mdn", ["wood", "nails"]));
        Assert.Equal([9], Fills(target, "house.mdn", ["brick"]));
    }

    [Fact]
    public async Task Loose_files_are_listed_in_the_manifest()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(CrateStage(temp));
        var target = await OpenAsync(WriteStage(temp, "target",
            ("data.cnf", Encoding.Latin1.GetBytes(".cache\r\ncache/00aaaaaa.mdn\r\ncache/00bbbbbb.txn\r\n.delayload\r\n")),
            ("cache/00aaaaaa.mdn", Model("house")),
            ("cache/00bbbbbb.txn", TextureList("house", "brick")),
            ("cache.dlz", TextureData(".dlz", ("house", 0, DldPriority.Main, 9)))));

        var import = Prepare(source, "crate.mdn", target);
        target.Apply(import.Changes);

        Assert.Empty(import.Warnings);
        Assert.Equal(
            ".cache\r\ncache/00aaaaaa.mdn\r\ncache/crate.mdn\r\ncache/00bbbbbb.txn\r\ncache/props.txn\r\n.delayload\r\n",
            File.ReadAllText(Path.Combine(target.RootPath, "data.cnf")));
        Assert.True(File.Exists(Path.Combine(target.RootPath, "cache", "crate.mdn")));
    }

    [Fact]
    public async Task What_cannot_be_copied_is_reported()
    {
        using var temp = new TempDirectory();
        var source = await OpenAsync(WriteStage(temp, "source",
            ("cache.dar", Dar(("crate.mdn", Model("props", "wood", "lost")))),
            ("cache.qar", Qar(("props.txn", TextureList("props", "wood"))))));
        var target = await OpenAsync(HouseStage(temp));
        var empty = await OpenAsync(WriteStage(temp, "empty", ("empty.gcx", [1])));

        var import = Prepare(source, "crate.mdn", target);

        Assert.Equal(["cache.dar"], import.FileNames);
        Assert.Equal(2, import.Warnings.Count);
        Assert.Throws<InvalidOperationException>(() => Prepare(source, "crate.mdn", empty));

        // Textures of the shared stage are there without a copy.
        var shared = await OpenAsync(WriteStage(temp, "shared", ("resident.qar", Qar(("etc.txn", TextureList("etc", "lost"))))));
        Assert.Single(Prepare(source, "crate.mdn", target, shared).Warnings);
    }

    private static string CrateStage(TempDirectory temp) => WriteStage(temp, "source",
        ("cache.dar", Dar(("other.mdn", Model("props", "paint")), ("crate.mdn", Model("props", "wood", "nails")))),
        ("cache.qar", Qar(("props.txn", TextureList("props", "paint", "wood", "glass", "nails")))),
        ("cache0.dlz", TextureData(".dlz",
            ("props", 0, DldPriority.Main, 0), ("props", 1, DldPriority.Main, 1),
            ("props", 2, DldPriority.Main, 2), ("props", 3, DldPriority.Main, 3))),
        ("cache1.dlz", TextureData(".dlz", ("props", 1, DldPriority.Mipmaps, 101))));

    private static string HouseStage(TempDirectory temp) => WriteStage(temp, "target",
        ("cache.dar", Dar(("house.mdn", Model("house", "brick")))),
        ("cache.qar", Qar(("house.txn", TextureList("house", "brick")))),
        ("cache0.dlz", TextureData(".dlz", ("house", 0, DldPriority.Main, 9))),
        ("cache1.dlz", TextureData(".dlz", ("house", 0, DldPriority.Mipmaps, 109))));

    private static ModelImport Prepare(
        IWorkspaceCatalog source,
        string model,
        IWorkspaceCatalog target,
        IWorkspaceCatalog? shared = null) =>
        ModelImporter.Prepare(source, source.Snapshot!.Files.Single(file => file.Name == model).Path, target, shared);

    /// <summary>The first byte of the texture data that the viewport finds for each texture of a model.</summary>
    private static int[] Fills(IWorkspaceCatalog workspace, string model, string[] textures)
    {
        using var stream = workspace.OpenRead(workspace.Snapshot!.Files.Single(file => file.Name == model).Path);
        Assert.True(new MdnTextureResolver().TryResolveAll(MdnFile.Read(stream), workspace, out var resolved));
        return textures.Select(name => (int)resolved[Hash(name)].Data[0]).ToArray();
    }

    private static int Count(IWorkspaceCatalog workspace, string container, DldPriority priority, string list, int row) =>
        HavenStudio.Services.TextureContainer
            .Read(workspace, workspace.Snapshot!.Files.Single(file => file.Name == container).Path).Textures
            .Count(texture => texture.Priority == (byte)priority && texture.HashId == Hash(list) && texture.EntryNumber == row);
}
