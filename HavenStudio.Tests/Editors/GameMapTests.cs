using Avalonia;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Game;
using HavenStudio.Services.Scripting;
using HavenStudio.Tests.TestSupport;
using HavenStudio.Views;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

/// <summary>The map with the signs of the game, on scripts that are built like those of the game.</summary>
public sealed class GameMapTests
{
    private const string Rule = "{\n command [f576c7]\n}";
    private const string IsSmallRoom = "{\n command [47e592]\n}";

    private static readonly string Script = $$"""
        main {
            if ({{Rule}} == 1) {
                command [4ef1f0] -off_init red_1 red_2 -off_resp red_3 -def_init blue_1 -def_resp blue_1
                chara [bed7a5] [111111] -weaponbase 1 -team 0 -prp home_red
                chara [bed7a5] [222222] -weaponbase 1 -team 1 -prp home_blue
                command [0a0828] -prop drum -id 113
            } else if ({{Rule}} == 3) {
                command [43f375] -propM small_frog -prop0 frog -prop1 duck
            } else if ({{Rule}} == 5) {
                chara [be7af5] [333333] -prp {{Base("not_placed")}}
                if (0 == {{IsSmallRoom}}) {
                    chara [be7af5] [333333] -prp {{Base("base_1")}}
                } else {
                    chara [be7af5] [333333] -prp {{Base("mini_1")}}
                }
                chara [be7af5] [333333] -prp {{Base("base_1")}}
                chara [be7af5] [333333] -prp {{Base("base_2")}}
            } else if ({{Rule}} == 16) {
                command [2b1307] -prop start_red
                command [2b1307] -prop start_blue
                command [2b1307] -prop gate_1
            }
        }
        """;

    private static readonly string[] Placed =
    [
        "red_1", "red_2", "red_3", "blue_1", "home_red", "home_blue", "drum", "small_frog", "frog", "duck",
        "base_1", "base_1_near", "base_2", "base_2_near", "mini_1", "mini_1_near", "start_red", "start_blue", "gate_1",
        "PRP_RUGBY_GOAL_A1", "PRP_RUGBY_GOAL_B1", "PRP_RUGBY_GOAL_A0", "PRP_RUGBY_GOAL_B0"
    ];

    [Theory]
    [InlineData(GameMode.TeamDeathmatch, false, "RedTerminal home_red, BlueTerminal home_blue")]
    [InlineData(GameMode.CaptureMission, false, "Kerotan frog, GaKo duck, RedGoal PRP_RUGBY_GOAL_A1, BlueGoal PRP_RUGBY_GOAL_B1")]
    [InlineData(GameMode.CaptureMission, true, "Kerotan small_frog, RedGoal PRP_RUGBY_GOAL_A0, BlueGoal PRP_RUGBY_GOAL_B0")]
    // The bases have the order of the script. One without a marker has no number.
    [InlineData(GameMode.BaseMission, false, "Base base_1 1, Base base_2 2")]
    // The other bases are for more players than a small room has.
    [InlineData(GameMode.BaseMission, true, "Base mini_1 1")]
    // The teams start at the first two checkpoints. The numbers are those in the 3D view.
    [InlineData(GameMode.RaceMission, false, "RedTerminal start_red, BlueTerminal start_blue, Base gate_1 2")]
    [InlineData(GameMode.Deathmatch, false, "")]
    public void Signs_are_those_of_the_mode(GameMode mode, bool isSmallRoom, string expected)
    {
        var modes = StageModes.Read(ScriptText.Compile(Script), GclLanguageStore.Current.Names);

        var signs = modes.FindMapObjectives(Placed.Select(name => GclNames.Hash(name)).ToHashSet(), mode, isSmallRoom);

        Assert.Equal(expected, string.Join(", ", signs.Select(sign => $"{sign.Sign} {NameOf(sign.Marker)} {sign.Number}".Trim())));
    }

    [Fact]
    public void Spawns_have_the_colours_of_the_teams() => Open(async (editors, map) =>
    {
        await Choose(map, GameMode.TeamDeathmatch);

        Assert.Equal(
            ["Red team, start: A red_1 red_2", "Red team, respawn: A red_3", "Blue team: B blue_1"],
            map.Spawns.Select(group => $"{group.Name}: {group.Side} {string.Join(" ", group.Places.Select(NameOf))}"));
        Assert.Equal(["Red terminal", "Blue terminal"], map.Signs.Select(sign => sign.Name));

        // What is switched off stays off in other modes.
        map.Spawns[0].IsShown = false;
        Assert.DoesNotContain(map.Places, place => NameOf(place) == "red_1");
        await Choose(map, GameMode.BaseMission);
        Assert.Equal(["Around the bases: base_1_near base_2_near"], map.Spawns.Select(group => $"{group.Name}: {string.Join(" ", group.Places.Select(NameOf))}"));
        await Choose(map, GameMode.TeamDeathmatch);
        Assert.False(map.Spawns[0].IsShown);
    });

    [Fact]
    public void The_map_and_the_3D_view_show_the_same_mode() => Open(async (editors, map) =>
    {
        // Opening the map changes nothing in the 3D view.
        Assert.Null(editors.MapEditor.SelectedGameMode.Mode);
        Assert.Equal(GameMode.TeamDeathmatch, map.SelectedMode.Mode);

        await Choose(map, GameMode.CaptureMission);
        Assert.Equal(GameMode.CaptureMission, editors.MapEditor.SelectedGameMode.Mode);

        editors.MapEditor.SelectedGameMode = map.Modes.Single(option => option.Mode == GameMode.BaseMission);
        await Settle(editors, map);
        Assert.Equal(GameMode.BaseMission, map.SelectedMode.Mode);
        Assert.Equal(["Base 1", "Base 2"], map.Signs.Select(sign => sign.Name));

        editors.MapEditor.ShowAllGameModes();
        await Settle(editors, map);
        Assert.Equal(GameMode.BaseMission, map.SelectedMode.Mode);
        Assert.Equal(2, map.Signs.Count);
    });

    [Fact]
    public void Pins_in_the_3D_view_have_the_signs_of_the_map() => Open(async (editors, map) =>
    {
        // In all modes together, a base can have several numbers.
        Assert.Equal(
            "RedTerminal home_red, BlueTerminal home_blue, Kerotan small_frog, Kerotan frog, GaKo duck, Base base_1, " +
            "Base base_2, Base mini_1, Base start_red, Base start_blue, Base gate_1, RedGoal PRP_RUGBY_GOAL_A1, " +
            "BlueGoal PRP_RUGBY_GOAL_B1, RedGoal PRP_RUGBY_GOAL_A0, BlueGoal PRP_RUGBY_GOAL_B0",
            PinsOf(editors));

        foreach (var mode in new[] { GameMode.TeamDeathmatch, GameMode.CaptureMission, GameMode.BaseMission, GameMode.Deathmatch })
        {
            foreach (var isSmallRoom in new[] { false, true })
            {
                map.IsSmallRoom = isSmallRoom;
                editors.MapEditor.SelectedGameMode = map.Modes.Single(option => option.Mode == mode);
                await Settle(editors, map);
                Assert.Equal(
                    map.Signs.Select(sign => $"{sign.Sign} {NameOf(sign)} {sign.Number}".Trim()).Order(),
                    PinsOf(editors).Split(", ", StringSplitOptions.RemoveEmptyEntries).Order());
            }
        }

        // Changes of the models and the markers keep them.
        await Choose(map, GameMode.TeamDeathmatch);
        map.IsSmallRoom = false;
        map.Show(map.Signs[0]);
        editors.MapEditor.DeleteSelected();
        await Settle(editors, map);
        Assert.Equal("BlueTerminal home_blue", PinsOf(editors));
        editors.MapEditor.Undo();
        await Settle(editors, map);
        Assert.Equal("RedTerminal home_red, BlueTerminal home_blue", PinsOf(editors));
    });

    [Fact]
    public void Checkpoints_have_one_sign_with_and_without_the_lines_of_the_race() => Open(async (editors, map) =>
    {
        await Choose(map, GameMode.RaceMission);
        await Settle(editors, map);
        Assert.NotEmpty(editors.MapEditor.RaceLines);
        Assert.Equal("", PinsOf(editors));

        editors.MapEditor.ShowRaceLinks = false;
        editors.MapEditor.ShowNextGoals = false;

        Assert.Empty(editors.MapEditor.RaceLines);
        Assert.Equal("RedTerminal start_red, BlueTerminal start_blue, Base gate_1 2", PinsOf(editors));
    });

    [Fact]
    public void A_sign_can_be_clicked_through_what_is_in_front_of_it() => SingleThreadPump.Run(async () =>
    {
        SettingsStore.Current.IsTemporary = true;
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        var folder = temp.GetPath("n001a");
        MapFixture.WriteStage(
            folder,
            "main {\n    chara [07a516] [222222] -model crate -pos 0 350 2500\n    command [43f375] -prop0 frog\n}",
            MapFixture.Markers(GeomFixtures.Marker(GclNames.Hash("frog"), 2, Vector3.Zero)));
        File.WriteAllBytes(Path.Combine(folder, "kerotan_sk.mdn"), MapFixture.Barrel());
        using var editors = new MainWindowViewModel(library);
        await MapFixture.Pump(editors.LoadFromFolderAsync(folder));
        await MapFixture.WaitFor(() => editors.MapEditor.Outline.Single(group => group.Layer == OutlineLayer.Placements).Children is [PlacementEntity { Models.Count: > 0 }]);
        await MapFixture.Pump(editors.MapEditor.GameModelUpdateTask);
        var (map, viewport) = (editors.MapEditor, editors.ViewportControl);
        map.EffectsVisible = true;
        viewport.Arrange(new Rect(0, 0, 1200, 800));
        var pin = Assert.IsType<EffectMarker>(editors.CollisionEditor.FindEffectModels(editors.CollisionEditor.Effects[0])[0]);
        Assert.True(pin.HasGameModel);

        // The crate is between the camera and the sign.
        LookFrom(5000);
        Assert.True(pin.IsReplacedByModel);
        ClickSign();
        Assert.Same(editors.CollisionEditor.Effects[0], Assert.IsType<EffectEntity>(map.SelectedEntity).Effect);

        // Without it, only the model of the game is there, and that is higher.
        map.SelectedOutlineItem = map.Outline.Single(group => group.Layer == OutlineLayer.Placements).Children[0];
        map.HideSelected();
        map.ClearSelection();
        ClickSign();
        Assert.Null(map.SelectedEntity);

        LookFrom(15000);
        ClickSign();
        Assert.IsType<EffectEntity>(map.SelectedEntity);

        void LookFrom(float distance)
        {
            var camera = editors.SceneHost.Scene.Camera;
            (camera.Position, camera.Target) = (new Vector3(0, 378, distance), new Vector3(0, 378, 0));
            camera.AspectRatio = 1.5f;
        }

        void ClickSign()
        {
            var head = Vector3.TransformPosition(new Vector3(0, 0.39f, 0), pin.GetHiddenModelMatrix());
            map.SelectAt(MapGestures.PointAt(viewport, head), viewport);
        }
    });

    [Fact]
    public void A_click_selects_the_marker_and_moves_the_camera_above_it() => Open(async (editors, map) =>
    {
        await Choose(map, GameMode.TeamDeathmatch);
        var view = new GameMapView { DataContext = map };
        view.Measure(new Size(800, 600));
        view.Arrange(new Rect(0, 0, 800, 600));
        var blue = map.Signs[1];

        var found = view.FindPlace(view.FindPoint(blue)!.Value);
        Assert.Same(blue, found);
        // The camera looks up, so it would come out below the ground.
        editors.ViewportControl.EditorCamera!.SetView(Vector3.Zero, 0, 0.5f);
        map.Show(found!);

        Assert.Same(blue.Marker, map.SelectedMarker);
        var (position, direction) = editors.SceneHost.CurrentView;
        var marker = new Vector3(blue.Marker.X, blue.Marker.Y, blue.Marker.Z);
        Assert.True(position.Y > marker.Y + 1000);
        Assert.InRange((position - marker).Length, 2000, 20000);
        Assert.True(Vector3.Dot(direction, Vector3.Normalize(marker - position)) > 0.95f);
    });

    [Fact]
    public void The_map_follows_edits() => Open(async (editors, map) =>
    {
        await Choose(map, GameMode.TeamDeathmatch);
        var drawn = 0;
        map.MapChanged += () => drawn++;

        map.Signs[0].Marker.SetPosition(5000, 0, 0);
        Assert.True(drawn > 0);

        map.Show(map.Signs[0]);
        editors.MapEditor.DeleteSelected();
        await Settle(editors, map);
        Assert.Equal(["Blue terminal"], map.Signs.Select(sign => sign.Name));

        editors.MapEditor.Undo();
        await Settle(editors, map);
        Assert.Equal(["Red terminal", "Blue terminal"], map.Signs.Select(sign => sign.Name));
    });

    [Fact]
    public void A_closed_map_no_longer_follows_the_stage() => Open(async (editors, map) =>
    {
        await Choose(map, GameMode.TeamDeathmatch);
        map.Dispose();
        map.MapChanged += () => Assert.Fail("The window is closed.");

        editors.MapEditor.SelectedGameMode = map.Modes.Single(option => option.Mode == GameMode.BaseMission);
        await MapFixture.Pump(editors.MapEditor.GameModeUpdateTask);

        Assert.Equal(2, map.Signs.Count);
        Assert.Equal(GameMode.TeamDeathmatch, map.SelectedMode.Mode);
    });

    [Theory]
    [InlineData("map_n001a_alp", "1F", false)]
    [InlineData("map_n005a_B1F_alp", "B1", false)]
    [InlineData("map_n013a_2F2_alp", "2F", false)]
    [InlineData("map_n004a_3F_mini_alp", "3F", true)]
    public void Pictures_have_the_names_of_their_floors(string label, string floor, bool isForSmallRooms)
    {
        var level = new MinimapViewModel.MinimapLevel(label, null!, null);

        Assert.Equal((floor, isForSmallRooms), (level.Floor, level.IsForSmallRooms));
    }

    /// <summary>The signs of all pins, in the order of the markers.</summary>
    private static string PinsOf(MainWindowViewModel editors) => string.Join(", ", editors.CollisionEditor.Effects
        .Select(effect => editors.CollisionEditor.FindEffectModels(effect)[0])
        .Cast<EffectMarker>()
        .Select(pin => pin.Objective)
        .OfType<MapObjective>()
        .Select(sign => $"{sign.Sign} {NameOf(sign.Marker)} {sign.Number}".Trim()));

    private static string Base(string name) => $"{name} -resp1 {name}_near";

    private static void Open(Func<MainWindowViewModel, MinimapWindowViewModel, Task> test) => SingleThreadPump.Run(async () =>
    {
        SettingsStore.Current.IsTemporary = true;
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        var folder = temp.GetPath("n001a");
        MapFixture.WriteStage(folder, Script, MapFixture.Markers(
            [.. Placed.Select((name, index) => GeomFixtures.Marker(GclNames.Hash(name), 2, new Vector3(index * 3000, 100, index * 1000)))]));
        using var editors = new MainWindowViewModel(library);
        await MapFixture.Pump(editors.LoadFromFolderAsync(folder));
        using var map = new MinimapWindowViewModel(editors);
        await Settle(editors, map);
        await test(editors, map);
    });

    private static async Task Choose(MinimapWindowViewModel map, GameMode mode)
    {
        map.SelectedMode = map.Modes.Single(option => option.Mode == mode);
        await MapFixture.Pump(map.RefreshTask);
    }

    private static async Task Settle(MainWindowViewModel editors, MinimapWindowViewModel map)
    {
        await MapFixture.Pump(editors.MapEditor.GameModeUpdateTask);
        await MapFixture.Pump(map.RefreshTask);
    }

    private static string NameOf(MapPlace place) => NameOf(unchecked((uint)place.Marker.Effect.Name));

    private static string NameOf(uint marker) => Placed.Single(name => GclNames.Hash(name) == marker);
}
