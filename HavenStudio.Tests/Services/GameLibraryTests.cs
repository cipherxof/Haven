using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

public sealed class GameLibraryTests
{
    [Fact]
    public async Task Stages_and_models_of_the_whole_game_are_listed()
    {
        using var temp = new TempDirectory();
        WriteGame(temp);
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));

        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);

        Assert.False(library.IsLoading);
        Assert.Equal("4 stages, 3 models", library.StatusText);
        Assert.Equal(
            ["n001a @ o/dl/p/stage", "n001a @ o/stage", "n002a @ o/stage", "s01a @ ww/stage/stage01"],
            library.Stages.Select(stage => $"{stage.Name} @ {stage.Location}").Order(StringComparer.Ordinal));
        var crate = library.Prefabs.Single(prefab => prefab.Title == "crate");
        Assert.Equal(Hash("crate"), crate.Hash);
        Assert.Equal(3, crate.Sources.Count);
        Assert.Contains(library.Prefabs, prefab => prefab.Hash == 0x00abcdef && prefab.Title == "00abcdef");
        Assert.Equal("n002a", library.FindStage(temp.GetPath("game/o/stage/n002a/cache/x.mdn"))?.Name);
        Assert.Null(library.FindStage(temp.GetPath("game/o/stage")));
    }

    [Fact]
    public async Task Only_changed_archives_are_listed_again()
    {
        using var temp = new TempDirectory();
        WriteGame(temp);
        var root = temp.GetPath("game");
        var first = GameIndex.Scan(root).ReadArchives(null, Endianness.Big);
        first.Save(temp.GetPath("index/game.json.gz"));
        var archive = temp.GetPath("game/o/stage/n002a/cache.dar");
        File.WriteAllBytes(archive, Dar(("barrel.mdn", [1, 2, 3])));

        var stored = GameIndex.Load(root, temp.GetPath("index/game.json.gz"));
        var steps = new List<double>();
        var second = GameIndex.Scan(root).ReadArchives(stored, Endianness.Big, new Progress(steps));

        Assert.Equal([1.0], steps);
        Assert.Contains(GamePrefab.FindAll(second), prefab => prefab.Title == "barrel");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Reading_the_same_game_again_keeps_the_lists_and_the_originals()
    {
        using var temp = new TempDirectory();
        WriteGame(temp);
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));

        var first = library.LoadAsync(temp.GetPath("game"), Endianness.Big);
        // A stage that is opened while the game is still being read must not lose its originals.
        Assert.NotNull(library.Originals);
        Assert.False(library.HasGame);
        await first;

        var second = library.LoadAsync(temp.GetPath("game") + "/", Endianness.Big);
        Assert.True(library.IsLoading);
        Assert.Equal(3, library.Prefabs.Count);
        Assert.NotNull(library.Originals);
        await second;
        Assert.Equal(3, library.Prefabs.Count);
    }

    [Fact]
    public async Task Prefabs_can_be_filtered_by_model_stage_and_what_the_open_stage_lacks()
    {
        using var temp = new TempDirectory();
        WriteGame(temp);
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        using var tray = new PrefabTrayViewModel(library, new ModelThumbnails(temp.GetPath("thumbnails")));
        Assert.True(tray.NeedsGame);

        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);
        Assert.False(tray.NeedsGame);
        Assert.Equal(3, tray.Cards.Count);

        tray.Selected = tray.Cards.Single(card => card.Title == "crate");
        tray.Filter = "s01a";
        Assert.Equal("crate", Assert.Single(tray.Cards).Title);
        Assert.Equal("s01a", tray.Cards[0].Source.Stage.Name);
        tray.Filter = "cra";
        Assert.Equal("crate", tray.Selected?.Title);
        tray.Filter = string.Empty;

        // The open stage has a crate and a model that nobody else has.
        var folder = WriteStage(temp, "game/ww/stage/stage01/s01a", ("own.mdn", [1, 2]));
        await ShowStageAsync(tray, library.FindStage(folder)!);
        Assert.Equal(4, tray.Cards.Count);
        tray.Scope = PrefabScope.Stage;
        Assert.Equal(["crate", "own"], tray.Cards.Select(card => card.Title));
        Assert.All(tray.Cards, card => Assert.Equal("s01a", card.Source.Stage.Name));
        Assert.All(tray.Cards, card => Assert.True(card.IsInStage));
        tray.Scope = PrefabScope.New;
        Assert.Equal(2, tray.Cards.Count);
        Assert.DoesNotContain(tray.Cards, card => card.Title == "crate");

        // A model that was just copied stays until the list is filtered again, so it can be placed twice.
        tray.Selected = tray.Cards.Single(card => card.Title == "tree");
        File.Copy(temp.GetPath("game/o/stage/n002a/cache.dar"), Path.Combine(folder, "more.dar"));
        await ShowStageAsync(tray, library.FindStage(folder)!);
        Assert.Equal(("tree", true), (tray.Selected?.Title, tray.Selected?.IsInStage));
        tray.Filter = "e";
        Assert.DoesNotContain(tray.Cards, card => card.Title == "tree");
    }

    [Fact]
    public async Task Models_of_the_shared_stage_are_available_everywhere()
    {
        using var temp = new TempDirectory();
        WriteGame(temp);
        WriteSharedStage(temp, "r_sna01_n", ("crate.mdn", Model("props", "wood")), ("rifle.mdn", [1]));
        // It is loaded in every stage too, but has no models.
        WriteStage(temp, "game/o/stage/init_n", ("data.cnf", ".resident\r\n"u8.ToArray()));
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        using var tray = new PrefabTrayViewModel(library, new ModelThumbnails(temp.GetPath("thumbnails")));

        var loading = library.LoadAsync(temp.GetPath("game"), Endianness.Big);
        // A stage that is opened early waits for the list of stages.
        var shared = await library.OpenSharedAsync(Endianness.Big);
        await loading;

        Assert.Equal("r_sna01_n", Path.GetFileName(shared?.RootPath));
        Assert.Equal(["init_n", "r_sna01_n"], library.Stages.Where(stage => stage.IsShared).Select(stage => stage.Name));
        Assert.Equal(["crate", "rifle"], library.Prefabs.Where(prefab => prefab.IsShared).Select(prefab => prefab.Title));

        await ShowStageAsync(tray, library.Stages.Single(stage => stage.Name == "n002a"));
        var rifle = tray.Cards.Single(card => card.Title == "rifle");
        Assert.Equal(("In every stage", false, true), (rifle.Detail, rifle.IsInStage, rifle.IsAvailable));
        Assert.Equal("r_sna01_n", tray.Cards.Single(card => card.Title == "crate").Source.Stage.Name);
        tray.Scope = PrefabScope.Stage;
        Assert.Equal(["00abcdef", "tree", "crate", "rifle"], tray.Cards.Select(card => card.Title));
        tray.Scope = PrefabScope.New;
        Assert.Empty(tray.Cards);
    }

    [Fact]
    public async Task Of_several_shared_stages_only_common_models_count_as_shared()
    {
        using var temp = new TempDirectory();
        WriteSharedStage(temp, "r_one", ("crate.mdn", [1]), ("rifle.mdn", [1]));
        WriteSharedStage(temp, "r_two", ("crate.mdn", [1]));
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));

        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);

        Assert.Equal("crate", Assert.Single(library.Prefabs, prefab => prefab.IsShared).Title);
    }

    [Fact]
    public async Task Without_a_game_there_is_no_shared_stage()
    {
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        Assert.Null(await library.OpenSharedAsync(Endianness.Big));
        await library.LoadAsync(null, Endianness.Big);
        Assert.Null(await library.OpenSharedAsync(Endianness.Big));
    }

    private static void WriteSharedStage(TempDirectory temp, string name, params (string Name, byte[] Data)[] models) =>
        WriteStage(temp, $"game/o/stage/{name}",
            ("data.cnf", ".cache\r\n.resident\r\n@resident.qar\r\n"u8.ToArray()), ("resident.dar", Dar(models)));

    [Fact]
    public async Task Without_a_game_the_tray_lists_the_models_of_the_stage()
    {
        using var temp = new TempDirectory();
        var folder = WriteStage(temp, "n001a", ("crate.mdn", [1, 2, 3]));
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        using var tray = new PrefabTrayViewModel(library, new ModelThumbnails(temp.GetPath("thumbnails")));
        Assert.Contains("Choose the folder", tray.Message);

        await ShowStageAsync(tray, new GameStage("n001a", folder, string.Empty));

        var card = Assert.Single(tray.Cards);
        Assert.Equal(("crate", 3L, "In this stage"), (card.Title, card.Source.Length, card.Detail));
        Assert.False(tray.HasMessage);
        // A damaged model has no picture, and that is not an error.
        Assert.Null(await tray.Thumbnails.GetPictureAsync(card.Source));
    }

    [Fact]
    public async Task Previews_are_made_on_request_and_do_not_wait_for_each_other()
    {
        using var temp = new TempDirectory();
        using var model = new MemoryStream();
        HavenStudio.Formats.Mdn.MdnFile.Write(model, Square(0x77), EndianBinaryReader.DefaultEndianness);
        var folder = WriteStage(temp, "n001a", ("a.mdn", model.ToArray()), ("b.mdn", model.ToArray()));
        using var thumbnails = new ModelThumbnails(temp.GetPath("thumbnails"));

        foreach (var name in new[] { "a.mdn", "b.mdn", "a.mdn" })
        {
            var path = HavenStudio.Services.Workspace.WorkspacePath.Physical(Path.Combine(folder, name));
            var source = new GamePrefabSource(new GameStage("n001a", folder, string.Empty), path, model.Length);
            // The worker has run out of requests in between.
            await Task.Delay(20);
            var picture = await thumbnails.GetPictureAsync(source).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, picture?.TriangleCount);
        }

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => thumbnails.GetPictureAsync(
            new GamePrefabSource(new GameStage("n001a", folder, string.Empty),
                HavenStudio.Services.Workspace.WorkspacePath.Physical(Path.Combine(folder, "a.mdn")), 1),
            cancelled.Token));
    }

    [Fact]
    public void The_target_script_is_kept_until_another_stage_lacks_it()
    {
        using var library = new GameLibrary("index", "backups");
        using var tray = new PrefabTrayViewModel(library, new ModelThumbnails("thumbnails"));
        Assert.Null(tray.TargetProcedure);

        tray.SetProcedures(["main", "proc1", "proc2"], "proc1");
        Assert.Equal("Auto (proc1)", tray.Target.Title);
        Assert.Equal("proc1", tray.TargetProcedure);
        tray.Target = tray.Targets.Single(target => target.Procedure == "proc2");
        tray.SetProcedures(["main", "proc1", "proc2", "proc3"], "proc1");
        Assert.Equal("proc2", tray.TargetProcedure);
        tray.SetProcedures(["main"], "main");
        Assert.Equal("main", tray.TargetProcedure);
    }

    private static async Task ShowStageAsync(PrefabTrayViewModel tray, GameStage stage)
    {
        var catalog = await OpenAsync(stage.Folder);
        tray.SetStage(stage, HavenStudio.Editors.GcxEditing.ProjectModelLoader.BuildPathLookup(catalog.Snapshot!), catalog.Snapshot!);
    }

    [Fact]
    public async Task The_game_tree_opens_at_the_stages_and_can_be_searched()
    {
        using var temp = new TempDirectory();
        WriteGame(temp);
        File.WriteAllBytes(temp.GetPath("game/readme.txt"), [1]);
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        using var browser = new GameBrowserViewModel(library);

        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);

        Assert.Equal(["o", "ww", "readme.txt"], browser.Nodes.Select(node => node.Name));
        var folder = browser.Nodes[0];
        Assert.True(folder.IsExpanded);
        var stages = folder.Children.Single(node => node.Name == "stage");
        Assert.True(stages.IsExpanded);
        var stage = stages.Children.Single(node => node.Name == "n002a");
        Assert.True(stage.IsStage);
        Assert.False(stage.IsExpanded);
        var archive = stage.Children.Single(node => node.Name == "cache.dar");
        Assert.Equal("tree.mdn", Assert.Single(archive.Children).Name);

        browser.Filter = "crate";
        Assert.Equal(
            ["n001a/cache.dar", "n001a/cache.dar", "s01a/cache.dar"],
            browser.Nodes.Select(node => node.Detail).Order(StringComparer.Ordinal));
        browser.Filter = "readme";
        Assert.Equal("readme.txt", Assert.Single(browser.Nodes).Name);
        browser.Filter = "n002";
        Assert.True(browser.Nodes[0].IsStage);
        browser.Filter = "nothing like this";
        Assert.Empty(browser.Nodes);
        Assert.True(browser.HasMessage);
    }

    [Fact]
    public async Task Folders_without_stages_say_why()
    {
        using var temp = new TempDirectory();
        WriteStage(temp, "packed", ("mgs/stage00.dat", [1]));
        WriteStage(temp, "photos", ("a.jpg", [1]));
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));

        await library.LoadAsync(temp.GetPath("packed"), Endianness.Big);
        Assert.Contains("packed in stage .dat files", library.StatusText);
        await library.LoadAsync(temp.GetPath("photos"), Endianness.Big);
        Assert.Equal("No stages were found in this folder.", library.StatusText);
        await library.LoadAsync(temp.GetPath("missing"), Endianness.Big);
        Assert.False(library.HasGame);
        await library.LoadAsync(null, Endianness.Big);
        Assert.Equal(string.Empty, library.StatusText);
    }

    private static void WriteGame(TempDirectory temp)
    {
        var crate = Dar(("crate.mdn", Model("props", "wood")));
        WriteStage(temp, "game/o/stage/n001a", ("data.cnf", [1]), ("cache.dar", crate));
        WriteStage(temp, "game/o/dl/p/stage/n001a", ("data.cnf", [1]), ("cache.dar", crate));
        // The arcade version keeps files that are named by hash in a folder of the stage.
        WriteStage(temp, "game/o/stage/n002a",
            ("n002a.geom", [1]), ("cache.dar", Dar(("tree.mdn", [1]))), ("cache/00abcdef.mdn", [1]), ("cache/a.dar", [0, 0, 0, 0]));
        WriteStage(temp, "game/ww/stage/stage01/s01a", ("scenerio.gcx", [1]), ("cache.dar", crate));
    }

    private sealed class Progress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
