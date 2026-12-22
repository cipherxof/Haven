using System.Text;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dlt;
using HavenStudio.Mcp.Tools;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Services.FileOpening;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

/// <summary>MGO2 keeps the files of its updates in o/dl/p/stage, apart from those of the release in o/stage.</summary>
public sealed class StageFoldersTests
{
    private const string Name = "n002a";
    private const string Released = $"game/o/stage/{Name}";
    private const string Updated = $"game/o/dl/p/stage/{Name}";
    private const string List = "game/o/dl/.p";

    static StageFoldersTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void The_update_list_names_its_files_with_their_folders()
    {
        string[] files = ["bgm/a.bgm", "stage/n001a/data.cnf", "stage/n002a/data.cnf", "stage/n001a/late.dar", "kit"];

        Assert.Equal(files.Order(), UpdateList.Read(BuildUpdateList(files)).Order());
        Assert.Throws<InvalidDataException>(() => UpdateList.Read("DLT1"u8));
        Assert.Throws<InvalidDataException>(() => UpdateList.Read(BuildUpdateList(files)[..^1]));
    }

    [Theory]
    [InlineData(Released)]
    [InlineData(Updated)]
    public async Task Both_folders_open_as_one_stage(string opened)
    {
        using var temp = new TempDirectory();
        WriteStages(temp);

        var stage = await OpenAsync(temp.GetPath(opened));

        Assert.Equal(temp.GetPath(Updated), stage.RootPath);
        Assert.Equal(
            ["cache.dar: released", "data.cnf: updated", "n002a.geom: released", "new.dar: updated", "scenerio.gcx: updated"],
            Describe(stage));
    }

    [Fact]
    public async Task The_update_list_decides_which_copy_the_game_uses()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        // The script beside the updated files was left there, and the game never opens it.
        File.WriteAllBytes(temp.GetPath(List), BuildUpdateList($"stage/{Name}/data.cnf", $"stage/{Name}/new.dar"));

        var stage = await OpenAsync(temp.GetPath(Released));

        Assert.Equal("released script", Read(stage, "scenerio.gcx"));
        Assert.Equal("scenerio.gcx: released", Describe(stage)[^1]);
    }

    [Fact]
    public async Task A_damaged_update_list_is_ignored()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        File.WriteAllBytes(temp.GetPath(List), "DLT2 but no more"u8.ToArray());

        Assert.Equal("updated script", Read(await OpenAsync(temp.GetPath(Released)), "scenerio.gcx"));
    }

    [Fact]
    public async Task Changes_go_to_the_copy_that_the_game_uses_and_stay_encrypted()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        File.WriteAllBytes(temp.GetPath(List), BuildUpdateList(
            $"stage/{Name}/data.cnf", $"stage/{Name}/new.dar", $"stage/{Name}/scenerio.gcx"));
        var before = Snapshot(temp);
        var stage = await OpenAsync(temp.GetPath(Released));
        Assert.True(stage.Snapshot!.TryGetFile(PathOf(stage, "n002a.geom"), out _));

        stage.Edit(
        [
            new(PathOf(stage, "scenerio.gcx"), "my script"u8.ToArray()),
            new(PathOf(stage, "n002a.geom"), "my collision"u8.ToArray()),
            new(WorkspacePath.ArchiveEntry(PathOf(stage, "cache.dar").PhysicalPath, "a.mdn"), "my model"u8.ToArray()),
            new(PathOf(stage, "own.dld"), "my textures"u8.ToArray())
        ]);
        Assert.Equal(before, Snapshot(temp));
        stage.SaveEdits();

        var after = Snapshot(temp);
        Assert.Equal(
            [$"{Updated}/scenerio.gcx", $"{Released}/cache.dar", $"{Released}/n002a.geom", $"{Released}/own.dld"],
            after.Where(file => before.GetValueOrDefault(file.Key) != file.Value).Select(file => file.Key)
                .Order(StringComparer.Ordinal));
        var crypto = new CryptoService();
        Assert.Equal(
            "my textures"u8.ToArray(),
            crypto.TryDecrypt(File.ReadAllBytes(temp.GetPath($"{Released}/own.dld")), $"stage/{Name}"));
        var again = await OpenAsync(temp.GetPath(Updated));
        Assert.Equal(
            ["my script", "my collision", "my textures"],
            new[] { "scenerio.gcx", "n002a.geom", "own.dld" }.Select(name => Read(again, name)));
    }

    [Fact]
    public async Task A_new_file_of_a_stage_without_a_released_folder_is_put_where_the_game_finds_it()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        Directory.Delete(temp.GetPath(Released), recursive: true);
        File.WriteAllBytes(temp.GetPath(List), BuildUpdateList(
            $"stage/{Name}/data.cnf", $"stage/{Name}/new.dar", $"stage/{Name}/scenerio.gcx"));
        var stage = await OpenAsync(temp.GetPath(Updated));

        stage.Create(PathOf(stage, "own.dld"), "my textures"u8);

        Assert.Equal(
            "my textures"u8.ToArray(),
            new CryptoService().TryDecrypt(File.ReadAllBytes(temp.GetPath($"{Released}/own.dld")), $"stage/{Name}"));
        Assert.Contains("own.dld: released", Describe(stage));
        // The stage is still the same one.
        Assert.Equal(stage.RootPath, (await OpenAsync(temp.GetPath(Released))).RootPath);
    }

    [Fact]
    public async Task A_new_file_is_encrypted_when_the_released_folder_is_empty()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        Directory.Delete(temp.GetPath(Released), recursive: true);
        Directory.CreateDirectory(temp.GetPath(Released));
        File.WriteAllBytes(temp.GetPath(List), BuildUpdateList($"stage/{Name}/data.cnf"));
        var stage = await OpenAsync(temp.GetPath(Updated));

        stage.Create(PathOf(stage, "own.dld"), "my textures"u8);

        Assert.Equal(
            "my textures"u8.ToArray(),
            new CryptoService().TryDecrypt(File.ReadAllBytes(temp.GetPath($"{Released}/own.dld")), $"stage/{Name}"));
    }

    [Fact]
    public async Task Both_folders_can_be_renamed_when_one_has_the_collision()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        Directory.Move(temp.GetPath(Released), temp.GetPath("game/o/stage/mymap"));
        Directory.Move(temp.GetPath(Updated), temp.GetPath("game/o/dl/p/stage/mymap"));
        var stage = await OpenAsync(temp.GetPath("game/o/stage/mymap"));
        var script = PathOf(stage, "scenerio.gcx");
        Assert.Equal("updated script", Read(stage, "scenerio.gcx"));

        stage.Replace(script, "my script"u8);

        Assert.Equal(
            "my script"u8.ToArray(), new CryptoService().TryDecrypt(File.ReadAllBytes(script.PhysicalPath), $"stage/{Name}"));
    }

    [Fact]
    public async Task The_folders_can_be_in_capitals()
    {
        using var temp = new TempDirectory();
        var folder = WriteStage(temp, "game/O/DL/P/STAGE/n002a", ("scenerio.gcx", "script"u8.ToArray()));

        Assert.Equal("script", Read(await OpenAsync(folder), "scenerio.gcx"));
    }

    [Fact]
    public async Task Opening_a_replaced_file_opens_the_one_that_the_game_uses()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        WriteStage(temp, Updated, Encrypt(("cache.dar", Dar(("b.mdn", [1])))));
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);
        var stage = await library.OpenAsync(library.Stages.Single(), Endianness.Big);
        var actions = new FileOpenCoordinatorTests.RecordingFileOpenActions();
        var coordinator = new FileOpenCoordinator(actions);
        Task<FileOpenResult> Open(WorkspacePath path) => coordinator.OpenAsync(path, stage);

        await Open(WorkspacePath.Physical(temp.GetPath($"{Released}/scenerio.gcx")));
        Assert.Equal(temp.GetPath($"{Updated}/scenerio.gcx"), actions.Path?.PhysicalPath);
        await Open(WorkspacePath.Physical(temp.GetPath($"{Released}/n002a.geom")));
        Assert.Equal(temp.GetPath($"{Released}/n002a.geom"), actions.Path?.PhysicalPath);
        await Open(WorkspacePath.ArchiveEntry(temp.GetPath($"{Released}/cache.dar"), "b.mdn"));
        Assert.Equal(WorkspacePath.ArchiveEntry(temp.GetPath($"{Updated}/cache.dar"), "b.mdn"), actions.Path);

        // The archive of the update does not have this one any more.
        var gone = await Open(WorkspacePath.ArchiveEntry(temp.GetPath($"{Released}/cache.dar"), "a.mdn"));
        Assert.Equal(FileOpenStatus.Failed, gone.Status);
        Assert.Equal(3, actions.CallCount);

        using var browser = new GameBrowserViewModel(library);
        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);
        browser.Filter = "scenerio";
        Assert.Equal([Name, "not used by the game"], browser.Nodes.Select(node => node.Detail).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("game")]
    [InlineData("game/o")]
    [InlineData("game/o/stage")]
    [InlineData("game/o/dl")]
    [InlineData("game/o/dl/p")]
    [InlineData("game/o/dl/p/stage")]
    [InlineData($"game/o/stage/{Name}")]
    public async Task The_originals_of_both_folders_are_kept_for_any_game_folder(string root)
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        var before = Snapshot(temp);
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        await library.LoadAsync(temp.GetPath(root), Endianness.Big);
        var stage = await library.OpenAsync(library.Stages.Single(), Endianness.Big);

        foreach (var name in new[] { "scenerio.gcx", "n002a.geom" })
        {
            stage.Edit([new(PathOf(stage, name), "mine"u8.ToArray())]);
        }
        stage.SaveEdits();

        Assert.True(stage.Folders.All(library.Originals!.Covers));
        Assert.Equal(
            [temp.GetPath($"{Updated}/scenerio.gcx"), temp.GetPath($"{Released}/n002a.geom")],
            stage.Folders.SelectMany(library.Originals.GetChangedFiles));
        Assert.Equal("released collision"u8.ToArray(), stage.ReadOriginal(temp.GetPath($"{Released}/n002a.geom")));
        foreach (var folder in stage.Folders)
        {
            library.Originals.Restore(folder);
        }
        Assert.Equal(before, Snapshot(temp));
        Assert.False(library.Originals.Covers(temp.GetPath("elsewhere/a.txt")));
    }

    [Fact]
    public async Task The_released_file_is_back_when_the_updated_one_is_deleted()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        var stage = await OpenAsync(temp.GetPath(Released));
        var updated = PathOf(stage, "scenerio.gcx");
        var data = stage.ReadAllBytes(updated);

        stage.Edit([new(updated, null)]);
        Assert.Contains("scenerio.gcx: released", Describe(stage));
        Assert.Equal(updated, PathOf(stage, "scenerio.gcx"));

        stage.Edit([new(updated, data)]);
        Assert.Contains("scenerio.gcx: updated", Describe(stage));
        Assert.Empty(stage.UnsavedFiles);
    }

    [Fact]
    public async Task Files_are_in_the_order_in_which_the_game_loads_them()
    {
        using var temp = new TempDirectory();
        var folder = WriteStage(temp, "stage/n007a",
            ("cache.dar", Dar(("a.mdn", [1]))),
            ("cache_013000.dar", Dar(("a.mdn", [2]))),
            ("a (8)(1).gcx", [1]),
            ("scenerio.gcx", [2]),
            ("data.cnf", ".cache\n@cache_013000.dar\ncache.dar\nscenerio.gcx\n"u8.ToArray()));

        var stage = await OpenAsync(folder);

        Assert.Equal("scenerio.gcx", stage.Snapshot!.WithExtension(".gcx").First().Name);
        Assert.Equal([2], stage.ReadAllBytes(stage.Snapshot.WithExtension(".mdn").First().Path));
    }

    [Fact]
    public async Task Only_the_lights_that_the_game_uses_are_shown()
    {
        using var temp = new TempDirectory();
        var lights = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", "n012a.lt3"));
        WriteStage(temp, "game/o/stage/n012a", ("cache.dar", Dar(("n012a.lt3", lights))));
        WriteStage(temp, "game/o/dl/p/stage/n012a",
            ("cache_013000.dar", Dar(("n012a.lt3", lights))),
            ("data.cnf", "cache_013000.dar\ncache.dar\n"u8.ToArray()));
        var stage = await OpenAsync(temp.GetPath("game/o/stage/n012a"));
        var host = new SceneHost();
        var collision = new CollisionEditorViewModel(host);
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, collision, gcx);

        await map.DiscoverLightsAsync(stage, "n012a");

        Assert.Equal("cache_013000.dar", Path.GetFileName(Assert.Single(map.LightDocuments).Path.PhysicalPath));
    }

    [Fact]
    public async Task The_dci_of_an_update_belongs_to_the_textures_of_the_release()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, Released, ("cache.dlz", [1])));
        Assert.Null(new DciSet(stage).For(PathOf(stage, "cache.dlz")));

        var dci = new HavenStudio.Formats.Dci.DciFile();
        using var data = new MemoryStream();
        dci.Save(data, Endianness.Big);
        WriteStage(temp, Updated, ("cache.dci", data.ToArray()));
        stage = await OpenAsync(temp.GetPath(Released));

        Assert.NotNull(new DciSet(stage).For(PathOf(stage, "cache.dlz")));
    }

    [Fact]
    public async Task The_game_lists_one_stage_without_the_files_that_were_replaced()
    {
        using var temp = new TempDirectory();
        WriteStages(temp);
        WriteStage(temp, Released, ("new.dar", Dar(("old.mdn", [1]))));
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));

        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);

        var stage = Assert.Single(library.Stages);
        Assert.Equal((temp.GetPath(Updated), "o/dl/p/stage"), (stage.Folder, stage.Location));
        Assert.Equal(stage, library.Index!.GetStage(temp.GetPath(Released)));
        Assert.Equal(["a", "b"], library.Prefabs.Select(prefab => prefab.Title));
        var source = library.Prefabs[0].Sources.Single();
        var files = await library.OpenAsync(source.Stage, Endianness.Big);
        Assert.Equal("released model"u8.ToArray(), files.ReadAllBytes(source.Path));
    }

    [Fact]
    public void An_agent_works_on_both_folders_as_one()
    {
        using var temp = new TempDirectory();
        WriteStage(temp, Released,
            ("stage.geom", GeomFixtures.Build(Endianness.Big, 0x111111)), ("a.txt", "released"u8.ToArray()),
            ("cache.dar", Dar(("b.txt", [1]))));
        WriteStage(temp, Updated,
            ("a.txt", "updated"u8.ToArray()), ("data.cnf", "cache.dar\na.txt\nstage.geom\n"u8.ToArray()));
        File.WriteAllBytes(temp.GetPath(List), BuildUpdateList($"stage/{Name}/data.cnf", $"stage/{Name}/a.txt"));

        AgentTools.Run(temp.GetPath(Released), async tools =>
        {
            Assert.Equal(
                ["a.txt", "cache.dar", "cache.dar::b.txt", "data.cnf", "stage.geom"],
                tools.Files.ListFiles().Files.Select(file => file.Path).Order(StringComparer.Ordinal));
            await AgentTools.Fails(
                () => tools.Files.ExportFiles(["a.txt"], temp.GetPath($"{Released}/out")), "which the game reads");

            var source = temp.GetPath("in/c.txt");
            File.WriteAllText(source, "new");
            await tools.Files.WriteFiles(source, "c.txt");
            var deleted = await tools.Files.DeleteFiles(["a.txt"]);
            Assert.Contains("Delete a.txt again", Assert.Single(deleted.Warnings!));
            await tools.Stage.SaveStage();

            Assert.Equal("new", File.ReadAllText(temp.GetPath($"{Released}/c.txt")));
            Assert.False(File.Exists(temp.GetPath($"{Updated}/a.txt")));
            Assert.Equal("cache.dar\nc.txt\nstage.geom\n", File.ReadAllText(temp.GetPath($"{Updated}/data.cnf")));
            Assert.Null((await tools.Files.DeleteFiles(["a.txt"])).Warnings);
        }, game: "mgo2");
    }

    [Fact]
    public void An_agent_gets_both_copies_of_a_file_back()
    {
        using var temp = new TempDirectory();
        WriteStage(temp, Released,
            ("stage.geom", GeomFixtures.Build(Endianness.Big, 0x111111)),
            ("a.txt", "released"u8.ToArray()), ("b.txt", "released"u8.ToArray()));
        WriteStage(temp, Updated,
            ("a.txt", "updated"u8.ToArray()), ("b.txt", "updated"u8.ToArray()),
            ("data.cnf", "a.txt\nb.txt\nstage.geom\n"u8.ToArray()));
        var before = Snapshot(temp);

        AgentTools.Run(temp.GetPath(Released), async tools =>
        {
            await tools.Files.DeleteFiles(["b.txt"]);
            await tools.Files.DeleteFiles(["b.txt"]);
            Assert.Equal(["b.txt", "data.cnf"], (await tools.Files.RestoreFiles(["b.txt"])).Files.Select(file => file.Path));
            await tools.Stage.SaveStage();
            Assert.Equal("released", File.ReadAllText(temp.GetPath($"{Released}/b.txt")));
            Assert.Equal("updated", File.ReadAllText(temp.GetPath($"{Updated}/b.txt")));

            await tools.Files.DeleteFiles(["a.txt"]);
            await tools.Stage.SaveStage();
            await tools.Files.RestoreFiles(["a.txt", "data.cnf"], original: true);
            await tools.Stage.SaveStage();
            Assert.Equal(before, Snapshot(temp));
        }, root: temp.GetPath("game"), game: "mgo2");
    }

    /// <summary>An encrypted stage. The update replaces the script and the manifest, and adds an archive.</summary>
    private static void WriteStages(TempDirectory temp)
    {
        WriteStage(temp, Released, Encrypt(
            ("data.cnf", "cache.dar\nn002a.geom\nscenerio.gcx\n"u8.ToArray()),
            ("cache.dar", Dar(("a.mdn", "released model"u8.ToArray()))),
            ("n002a.geom", "released collision"u8.ToArray()),
            ("scenerio.gcx", "released script"u8.ToArray())));
        WriteStage(temp, Updated, Encrypt(
            ("data.cnf", "new.dar\ncache.dar\nn002a.geom\nscenerio.gcx\n"u8.ToArray()),
            ("new.dar", Dar(("b.mdn", "updated model"u8.ToArray()))),
            ("scenerio.gcx", "updated script"u8.ToArray())));
    }

    private static (string, byte[])[] Encrypt(params (string Name, byte[] Data)[] files)
    {
        var crypto = new CryptoService();
        return files.Select(file => (file.Name, crypto.Encrypt(file.Data, $"stage/{Name}"))).ToArray();
    }

    private static WorkspacePath PathOf(IWorkspaceCatalog stage, string name) =>
        WorkspacePath.Physical(stage.GetPhysicalPath(name));

    private static string Read(WorkspaceCatalog stage, string name) =>
        Encoding.UTF8.GetString(stage.ReadAllBytes(stage.Snapshot!.Files.Single(file => file.RelativePath == name && !file.IsArchiveEntry).Path));

    private static string[] Describe(WorkspaceCatalog stage) => stage.Snapshot!.Files
        .Where(file => !file.IsArchiveEntry)
        .Select(file => $"{file.RelativePath}: {(file.Path.PhysicalPath.StartsWith(stage.Folders[0], StringComparison.Ordinal) ? "updated" : "released")}")
        .Order(StringComparer.Ordinal)
        .ToArray();

    private static Dictionary<string, string> Snapshot(TempDirectory temp) => Directory
        .GetFiles(temp.GetPath("game"), "*", SearchOption.AllDirectories)
        .ToDictionary(
            path => Path.GetRelativePath(temp.Path, path).Replace('\\', '/'),
            path => Convert.ToHexString(File.ReadAllBytes(path)));
}
