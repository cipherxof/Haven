using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Scripting;
using HavenStudio.Tests.TestSupport;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

/// <summary>Which markers belong to a game mode, with scripts that are built like those of the game.</summary>
public sealed class StageModesTests
{
    private const string Rule = "{\n command [f576c7]\n}";
    private const string IsSmallRoom = "{\n command [47e592]\n}";

    private const string Spawns = $$"""
        proc 1 {
            switch ({{Rule}}) {
                case 0 {
                    if (0 == {{IsSmallRoom}}) {
                        command [4ef1f0] \
                            -off_init $res:0 \
                            -sne_init snake
                    } else {
                        command [4ef1f0] \
                            -off_init $res:1 \
                            -sne_init snake_small
                    }
                }
                case 4 {
                    if (0 == {{IsSmallRoom}}) {
                        command [4ef1f0] \
                            -off_init team \
                            -sne_init snake
                    } else {
                        command [4ef1f0] \
                            -off_init team \
                            -sne_init snake_small
                    }
                }
                default {
                    command [4ef1f0] \
                        -off_init team \
                        -sne_init snake
                }
            }
        }

        main {
            @proc1
        }
        """;

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public void Spawns_follow_the_mode_and_the_size_of_the_room(Endianness endianness)
    {
        var modes = Read(Spawns, $"0 v hex:{List(endianness, "dm_1", "dm_2")}\n1 v hex:{List(endianness, "mini_1")}\n");
        var markers = Markers("dm_1", "dm_2", "mini_1", "team", "snake", "snake_small");

        Assert.Equal(["dm_1", "dm_2"], Used(modes, markers, GameMode.Deathmatch));
        Assert.Equal(["mini_1"], Used(modes, markers, GameMode.Deathmatch, isSmallRoom: true));
        Assert.Equal(["team"], Used(modes, markers, GameMode.TeamDeathmatch));
        // Every mode names the spawns of Snake, but only one has a team for him.
        Assert.Equal(["team", "snake"], Used(modes, markers, GameMode.SneakingMission));
        Assert.Equal(["team", "snake_small"], Used(modes, markers, GameMode.SneakingMission, isSmallRoom: true));
    }

    [Fact]
    public void Spawns_belong_to_the_sides_of_a_mode()
    {
        var modes = Read($$"""
            main {
                if ({{Rule}} == 1) {
                    command [4ef1f0] \
                        -off_init $res:0 \
                        -off_resp a_1 \
                        -def_init b_1 \
                        -sne_init snake
                } else if ({{Rule}} == 4) {
                    command [4ef1f0] \
                        -off_init a_1 \
                        -def_init {
                            command [123456]
                        } \
                        -sne_init snake
                }
            }
            """, $"0 v hex:{List(Endianness.Big, "a_1", "a_2")}\n");

        foreach (var name in new[] { "a_1", "a_2", "b_1", "snake" })
        {
            Hash(name);
        }

        // Snake only plays in one mode, although others name his spawns, too. The rest is only known in the game.
        Assert.Equal(["A start: a_1 a_2", "A: a_1", "B start: b_1", "B:"], Describe(GameMode.TeamDeathmatch));
        Assert.Equal(["A start: a_1", "A:", "B:", "Snake start: snake", "Snake:"], Describe(GameMode.SneakingMission));
        // The script starts no spawns for the other modes.
        Assert.Empty(Describe(GameMode.Deathmatch));

        string[] Describe(GameMode mode) => modes.Spawns
            .Where(list => list.Mode == mode && !list.IsSmallRoom)
            .Select(list =>
                $"{list.Side}{(list.IsRespawn ? "" : " start")}: {string.Join(' ', list.Markers.Select(name => KnownNames[name]))}".TrimEnd())
            .ToArray();
    }

    [Fact]
    public void Conditions_are_decided_through_procs_operators_and_arguments()
    {
        var modes = Read($$"""
            proc 1 {
                if ((7 == {{Rule}}) || (12 == {{Rule}})) {
                    return 1
                } else {
                    return 0
                }
            }

            proc 2 {
                if ({{Rule}} == $arg1) {
                    call $arg2
                }
            }

            proc 3 {
                command [495c46] \
                    -prop circle
            }

            proc 4 {
                @proc2 $arg1 $arg2
            }

            main {
                if (! {
                    @proc1
                }) {
                    command [0a0828] \
                        -prop camo
                }
                if ((! (4 == {{Rule}})) && {
                    command [3dc855]
                }) {
                    command [0a0828] \
                        -prop drum
                }
                @proc4 12 p:proc3
            }
            """);
        var markers = Markers("camo", "drum", "circle");

        Assert.Equal(["camo", "drum"], Used(modes, markers, GameMode.Deathmatch));
        Assert.Equal(["camo"], Used(modes, markers, GameMode.SneakingMission));
        Assert.Equal(["drum"], Used(modes, markers, GameMode.TeamSneaking));
        Assert.Equal(["drum", "circle"], Used(modes, markers, GameMode.StealthDeathmatch));
    }

    [Fact]
    public void Targets_depend_on_the_room_and_the_game_knows_the_goals_itself()
    {
        var modes = Read($$"""
            main {
                if ({{Rule}} == 3) {
                    command [43f375] \
                        -propM target_small \
                        -prop0 target_1 \
                        -prop1 target_2
                } else if ({{Rule}} == 14) {
                    command [6c4ab5] \
                        -atk_goal PRP_RUGBY_GOAL_A1
                }
            }
            """);
        var markers = Markers("target_small", "target_1", "target_2", "PRP_RUGBY_GOAL_A0", "PRP_RUGBY_GOAL_A1", "PRP_RES_GOAL_01");

        Assert.Equal(["target_1", "target_2", "PRP_RUGBY_GOAL_A1"], Used(modes, markers, GameMode.CaptureMission));
        Assert.Equal(["target_small", "PRP_RUGBY_GOAL_A0"], Used(modes, markers, GameMode.CaptureMission, isSmallRoom: true));
        Assert.Equal(["PRP_RES_GOAL_01"], Used(modes, markers, GameMode.RescueMission));
        Assert.Empty(Used(modes, markers, GameMode.Deathmatch));
    }

    [Fact]
    public void Markers_that_the_script_does_not_name_are_only_hidden_among_spawns()
    {
        var modes = Read($$"""
            main {
                command [b577cd] \
                    -props boxes
                if ({{Rule}} == 0) {
                    if ({{IsSmallRoom}}) {
                        command [4ef1f0] \
                            -off_init mini_1
                    } else {
                        command [4ef1f0] \
                            -off_init dm_1
                    }
                }
                if ({{Rule}} == 12) {
                    command [5edf6a] \
                        -prop_dir circles
                } else {
                    command [0a0828] \
                        -prop camo
                }
            }
            """);
        GeoEffect[] markers =
        [
            Folder("start", Folder("all", Marker("dm_1"), Marker("dm_left_out")), Folder("small", Marker("mini_1"))),
            Folder("item", Folder("boxes", Marker("box")), Folder("envg", Marker("camo")), Folder("fire", Marker("flame"))),
            Folder("circles", Marker("circle")),
            Folder("sound", Marker("wind")),
            Marker("stage_size")
        ];

        Assert.Equal(["dm_1", "camo"], Used(modes, markers, GameMode.Deathmatch));
        Assert.Equal(["circle"], Used(modes, markers, GameMode.StealthDeathmatch));
        Assert.Equal(
            ["dm_1", "box", "camo", "flame", "wind", "stage_size"],
            Used(modes, markers, GameMode.Deathmatch, withShared: true));
        Assert.Equal(
            ["box", "flame", "circle", "wind", "stage_size"],
            Used(modes, markers, GameMode.StealthDeathmatch, withShared: true));
        // A folder without anything for the mode is left out too.
        Assert.Equal(
            ["start", "all", "dm_1", "dm_left_out", "small", "mini_1", "envg", "camo"],
            Names(modes.FindOthers(markers, GameMode.StealthDeathmatch, isSmallRoom: false, withShared: true), markers));
    }

    [Fact]
    public void Choosing_a_mode_shows_its_effects_on_the_map_and_in_the_list() => MapFixture.Run(
        $$"""
        main {
            chara [07a516] [222222] -model crate -pos 1 2 3
            if ({{Rule}} == 0) {
                command [4ef1f0] \
                    -off_init dm_1
            } else {
                command [4ef1f0] \
                    -off_init team_1
            }
        }
        """,
        GeomFixtures.BuildWithMarkers(EndianBinaryReader.DefaultEndianness, Folder("start", Marker("dm_1"), Marker("team_1")), Marker("sound")),
        async (map, gcx, collision) =>
        {
            Assert.True(map.HasGameModes);
            Assert.False(map.HasGameMode);
            Assert.False(map.EffectsVisible);
            using var tree = new SceneTreeViewModel(map) { Filter = "0x" };
            var start = collision.Effects[0];
            var team = start.Children[1];
            collision.SelectedEffect = team;

            await Choose(GameMode.Deathmatch);
            Assert.True(map.EffectsVisible);
            Assert.Equal(["start", "dm_1"], Shown());
            Assert.Equal(["start", "dm_1"], Listed());
            Assert.Equal(2, map.Outline.Single(group => group.Layer == OutlineLayer.Effects).Count);
            // What is not on the map any more cannot stay selected.
            Assert.False(map.HasSelection);

            await Choose(GameMode.TeamDeathmatch);
            Assert.Equal(["start", "team_1"], Shown());
            map.ShowSharedEffects = true;
            Assert.Equal(["start", "team_1", "sound"], Shown());
            map.ShowSharedEffects = false;

            // What the user hides stays hidden, and a new effect is always shown.
            team.IsVisible = false;
            Assert.Equal(["start"], Shown());
            map.AddEffect(Vector3.Zero);
            Assert.Equal(["start", "new"], Shown());
            map.Undo();

            await Choose(null);
            Assert.Equal(["start", "dm_1", "sound"], Shown());
            Assert.Equal(["start", "dm_1", "team_1", "sound"], Listed());

            async Task Choose(GameMode? mode)
            {
                map.SelectedGameMode = map.GameModes.Single(option => option.Mode == mode);
                await MapFixture.Pump(map.GameModeUpdateTask);
            }

            string[] Shown() => Effects()
                .Where(effect => collision.FindEffectModels(effect).Any(model => model.Visible))
                .Select(effect => Name(effect.Effect))
                .ToArray();

            string[] Listed()
            {
                tree.Rebuild();
                return tree.Rows.OfType<SceneTreeRow>()
                    .Select(row => row.Item)
                    .OfType<CollisionEffectViewModel>()
                    .Select(effect => Name(effect.Effect))
                    .ToArray();
            }

            IEnumerable<CollisionEffectViewModel> Effects() =>
                TreeTraversal.Flatten(collision.Effects, effect => effect.Children);
        });

    [Fact]
    public void Script_that_never_asks_for_the_mode_has_no_modes() => MapFixture.Run(
        "main {\n command [0a0828] \\\n -prop drum\n}",
        GeomFixtures.BuildWithMarkers(EndianBinaryReader.DefaultEndianness, Marker("drum")),
        (map, _, collision) =>
        {
            Assert.False(map.HasGameModes);
            map.SelectedGameMode = map.GameModes[1];
            Assert.True(collision.FindEffectModels(collision.Effects[0])[0].Visible);
            return Task.CompletedTask;
        });

    private static StageModes Read(string script, string resources = "") =>
        StageModes.Read(ScriptText.Compile(script, resources), GclLanguageStore.Current.Names);

    private static string[] Used(
        StageModes modes,
        GeoEffect[] markers,
        GameMode mode,
        bool isSmallRoom = false,
        bool withShared = false)
    {
        var others = modes.FindOthers(markers, mode, isSmallRoom, withShared);
        return Flatten(markers)
            .Where(marker => marker.Children.Count == 0 && !others.Contains(marker))
            .Select(Name)
            .ToArray();
    }

    private static string[] Names(IReadOnlySet<GeoEffect> effects, GeoEffect[] markers) =>
        Flatten(markers).Where(effects.Contains).Select(Name).ToArray();

    private static IEnumerable<GeoEffect> Flatten(IEnumerable<GeoEffect> markers) =>
        TreeTraversal.Flatten(markers, marker => marker.Children);

    private static readonly Dictionary<uint, string> KnownNames = [];

    private static GeoEffect[] Markers(params string[] names) => names.Select(name => Marker(name)).ToArray();

    private static GeoEffect Marker(string name) => GeomFixtures.Marker(Hash(name), 2, Vector3.One);

    private static GeoEffect Folder(string name, params GeoEffect[] children) =>
        GeomFixtures.Marker(Hash(name), 0, Vector3.Zero, children);

    private static string Name(GeoEffect marker) => KnownNames.GetValueOrDefault((uint)marker.Name, "new");

    private static uint Hash(string name)
    {
        var hash = Utils.String.HashString(name);
        lock (KnownNames)
        {
            KnownNames[hash] = name;
        }
        return hash;
    }

    private static string List(Endianness endianness, params string[] names) => string.Concat(names
        .Select(Hash)
        .Append(0u)
        .Select(BitConverter.GetBytes)
        .Select(bytes => Convert.ToHexString(endianness == Endianness.Big ? bytes.Reverse().ToArray() : bytes)));
}
