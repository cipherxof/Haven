using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Editors;

public sealed class StageSelectorTests
{
    static StageSelectorTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public async Task The_maps_of_the_game_are_listed_and_a_search_finds_the_other_stages()
    {
        using var game = await Game.LoadAsync();
        var selector = game.Select(GameType.MetalGearOnline2, open: "n002a");

        selector.Open();

        // The map of n099a is inside an archive.
        Assert.Equal(["Maps", "Forest Firefight n001a", "Ambush Alley n002a", "n099a"], Describe(selector));
        Assert.Equal("Ambush Alley", selector.Selected?.Title);
        Assert.True(selector.Selected?.IsOpen);
        Assert.Equal("1 stage has no map. Type a name to find it.", selector.Message);

        selector.Filter = "LOB";
        Assert.Equal(["lobby"], Describe(selector));
        Assert.Equal(game.Folder("lobby"), selector.Selected?.Folder);
        Assert.Empty(selector.Message);

        selector.Filter = "alley";
        Assert.Equal(["Ambush Alley n002a"], Describe(selector));

        selector.Filter = "no such stage";
        Assert.Null(selector.Selected);
        Assert.Equal("No stage matches.", selector.Message);

        selector.Open();
        Assert.Empty(selector.Filter);
        Assert.Equal(4, selector.Rows.Count);
    }

    [Fact]
    public async Task Recent_stages_come_first_and_can_be_outside_the_game()
    {
        using var game = await Game.LoadAsync();
        var copy = Directory.CreateDirectory(game.Temp.GetPath("mods/town/stage/n001a")).FullName;
        var selector = game.Select(
            GameType.MetalGearOnline2, open: "n002a", game.Folder("n002a"), copy, game.Temp.GetPath("gone"), game.Folder("n099a"));

        selector.Open();

        Assert.Equal(["Recent", "Forest Firefight n001a · town/stage", "n099a", "Maps"], Describe(selector).Take(4));
        // It is in the list of the game as well, and that one is not repeated by a search.
        selector.Filter = "n0";
        Assert.Equal(
            ["Forest Firefight n001a", "Ambush Alley n002a", "n099a", "Forest Firefight n001a · town/stage"], Describe(selector));
        Assert.Equal(copy, selector.Rows[^1].Folder);
    }

    [Fact]
    public async Task The_open_stage_is_not_opened_again_unless_another_one_is_on_its_way()
    {
        using var game = await Game.LoadAsync();
        string? open = game.Folder("n002a");
        using var selector = new StageSelectorViewModel(game.Library, () => GameType.MetalGearOnline2, () => open, () => []);
        selector.Open();
        Assert.Equal("Ambush Alley", selector.Selected?.Title);
        Assert.Null(selector.GetFolderToOpen());

        // The list can be older than the stage that is open.
        open = null;
        Assert.Equal(game.Folder("n002a"), selector.GetFolderToOpen());
        open = game.Folder("n001a");
        Assert.Equal(game.Folder("n002a"), selector.GetFolderToOpen());
    }

    [Fact]
    public async Task The_arrow_keys_skip_headings_and_stop_at_the_ends()
    {
        using var game = await Game.LoadAsync();
        var selector = game.Select(GameType.MetalGearOnline2, open: null, game.Folder("n099a"));
        selector.Open();
        Assert.Equal(["Recent", "n099a", "Maps", "Forest Firefight n001a"], Describe(selector).Take(4));
        Assert.Equal(1, selector.SelectedIndex);

        selector.MoveSelection(-1);
        Assert.Equal(1, selector.SelectedIndex);
        selector.MoveSelection(1);
        Assert.Equal("Forest Firefight", selector.Selected?.Title);
        for (var i = 0; i < 9; i++)
        {
            selector.MoveSelection(1);
        }
        Assert.Equal(selector.Rows.Count - 1, selector.SelectedIndex);
    }

    [Fact]
    public async Task Only_the_maps_of_mgo2_have_titles()
    {
        using var game = await Game.LoadAsync();
        var selector = game.Select(GameType.MetalGearArcade, open: null);

        selector.Open();

        Assert.Equal(["Maps", "n001a", "n002a", "n099a"], Describe(selector));
        Assert.Equal("MGAC & MGO2 Native PC", selector.GameName);
    }

    [Fact]
    public async Task Stages_with_the_same_name_show_where_they_are()
    {
        using var game = await Game.LoadAsync(("game/ww/stage/n002a", "n002a.geom"));
        var selector = game.Select(GameType.MetalGearSolid4, open: null);

        selector.Open();

        Assert.Equal(["Maps", "n001a", "n002a o/stage", "n002a ww/stage", "n099a"], Describe(selector));
    }

    [Fact]
    public async Task A_game_without_maps_shows_all_of_its_stages()
    {
        using var temp = new TempDirectory();
        WriteStage(temp, "game/stage/s001a", ("scenerio.gcx", [1]));
        WriteStage(temp, "game/stage/s002a", ("scenerio.gcx", [1]));
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        using var selector = new StageSelectorViewModel(library, () => GameType.MetalGearSolid3GcxOnly, () => null, () => []);
        selector.Open();
        Assert.True(selector.NeedsGame);
        Assert.Contains("Choose the folder of", selector.Message);

        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);

        // The list fills itself when the game was read while it is open.
        Assert.False(selector.NeedsGame);
        Assert.Equal(["Maps", "s001a", "s002a"], Describe(selector));
        Assert.Empty(selector.Message);
    }

    [Fact]
    public void Recent_stages_of_other_games_are_left_out()
    {
        string Full(string path) => Path.GetFullPath(path, AppContext.BaseDirectory);
        string[] recent = [Full("mgo2/o/stage/n001a"), Full("arcade/game/stage/n001a"), Full("mods/n001a"), Full("arcade2/n001a")];

        Assert.Equal(
            [recent[0], recent[2], recent[3]],
            StageSelectorViewModel.WithoutOtherGames(recent, Full("mgo2"), [Full("arcade"), null]));
        // A game folder can be inside that of another game.
        Assert.Equal(recent, StageSelectorViewModel.WithoutOtherGames(recent, Full("arcade/game"), [Full("arcade")]));
    }

    private static string[] Describe(StageSelectorViewModel selector) =>
        selector.Rows.Select(row => $"{row.Title} {row.Detail}".Trim()).ToArray();

    private sealed class Game : IDisposable
    {
        private readonly List<StageSelectorViewModel> _selectors = [];

        public required TempDirectory Temp { get; init; }
        public required GameLibrary Library { get; init; }

        public static async Task<Game> LoadAsync(params (string Folder, string File)[] more)
        {
            var temp = new TempDirectory();
            var manifest = ("data.cnf", "cache.dar\n"u8.ToArray());
            WriteStage(temp, "game/o/stage/n001a", manifest, ("n001a.geom", []));
            WriteStage(temp, "game/o/stage/n002a", manifest, ("n002a.geom", []));
            WriteStage(temp, "game/o/stage/n099a", manifest, ("cache.dar", Dar(("n099a.geom", [1]))));
            WriteStage(temp, "game/o/stage/lobby", manifest, ("cache.dar", Dar(("a.mdn", [1]))));
            foreach (var (folder, file) in more)
            {
                WriteStage(temp, folder, manifest, (file, []));
            }
            var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
            await library.LoadAsync(temp.GetPath("game"), Endianness.Big);
            return new Game { Temp = temp, Library = library };
        }

        public string Folder(string stage) => Temp.GetPath($"game/o/stage/{stage}");

        public StageSelectorViewModel Select(GameType game, string? open, params string[] recent)
        {
            var selector = new StageSelectorViewModel(
                Library, () => game, () => open == null ? null : Folder(open), () => recent);
            _selectors.Add(selector);
            return selector;
        }

        public void Dispose()
        {
            _selectors.ForEach(selector => selector.Dispose());
            Library.Dispose();
            Temp.Dispose();
        }
    }
}
