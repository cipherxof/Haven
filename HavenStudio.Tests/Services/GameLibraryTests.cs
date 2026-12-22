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
            ["n001a @ o/stage", "n001a @ o/dl/p/stage", "n002a @ o/stage", "s01a @ ww/stage/stage01"],
            library.Stages.OrderBy(stage => stage.Name).ThenByDescending(stage => stage.Location, StringComparer.Ordinal)
                .Select(stage => $"{stage.Name} @ {stage.Location}")
                .OrderBy(text => text.StartsWith("s")).ThenBy(text => text.StartsWith("n002a")));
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
