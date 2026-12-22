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
        using var prefabs = new PrefabListViewModel(library);
        Assert.True(prefabs.NeedsGame);

        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);
        Assert.False(prefabs.NeedsGame);
        Assert.Equal(3, prefabs.Rows.Count);

        prefabs.Selected = prefabs.Rows.Single(row => row.Title == "crate");
        prefabs.Filter = "s01a";
        Assert.Equal("crate", Assert.Single(prefabs.Rows).Title);
        Assert.Equal("s01a", prefabs.Rows[0].Source.Stage.Name);
        prefabs.Filter = "cra";
        Assert.Equal("crate", prefabs.Selected?.Title);

        prefabs.Filter = string.Empty;
        prefabs.SetStageModels([Hash("crate")]);
        Assert.True(prefabs.Rows.Single(row => row.Title == "crate").IsInStage);
        prefabs.ShowsOnlyNew = true;
        Assert.DoesNotContain(prefabs.Rows, row => row.Title == "crate");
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
