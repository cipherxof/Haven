using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.MapCheck;
using HavenStudio.Editors.Navigation;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using HavenStudio.Navigation;
using HavenStudio.Services.Game;
using HavenStudio.Tests.Mcp;
using HavenStudio.Tests.TestSupport;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

public sealed class MapCheckTests
{
    private const string Rule = "{\n command [f576c7]\n}";
    private const ulong Ground = GeoCollisionAttributes.Player | GeoCollisionAttributes.Floor;
    private const float FloorSize = 12000;

    private static readonly Dictionary<GameMode, string> ModeNames = Enum.GetValues<GameMode>()
        .ToDictionary(mode => mode, mode => mode.ToString());

    static MapCheckTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void A_mode_needs_spawns_for_both_teams()
    {
        ModeSpawns[] spawns =
        [
            .. Teams(GameMode.TeamDeathmatch, isSmallRoom: false, a: [1, 2], b: [3]),
            .. Teams(GameMode.TeamDeathmatch, isSmallRoom: true, a: [1], b: [3])
        ];

        Assert.Empty(Find(1, 2, 3));
        // The same mistake in rooms of both sizes is one entry.
        Assert.Equal(["Problem: TeamDeathmatch has no spawns for team B, so it cannot be played."], Find(1, 2));
        Assert.Equal(
            [$"Warning: TeamDeathmatch in large rooms has fewer spawns for team A than the script names. Missing: {Name(2)}."],
            Find(1, 3));
        Assert.Equal(
            [
                "Problem: TeamDeathmatch in small rooms has no spawns for team A, so it cannot be played.",
                $"Warning: TeamDeathmatch in large rooms has fewer spawns for team A than the script names. Missing: {Name(1)}."
            ],
            Find(2, 3));
        Assert.Equal(["Problem: The map has none of the markers where players start, so no game mode works."], Find(9));

        string[] Find(params uint[] markers) => Describe(ModeSpawnCheck.Find(spawns, Markers(markers), ModeNames));
        string Name(uint hash) => DictionaryFile.GetHashString(hash);
    }

    [Fact]
    public void A_mode_needs_its_goals_and_the_spawns_to_come_back()
    {
        ModeSpawns[] spawns =
        [
            new(GameMode.RescueMission, false, SpawnSide.A, IsRespawn: false, [1]),
            new(GameMode.RescueMission, false, SpawnSide.A, IsRespawn: true, []),
            new(GameMode.RescueMission, false, SpawnSide.B, IsRespawn: false, [2]),
            // Without teams, both sides have the same spawns.
            .. Teams(GameMode.Deathmatch, isSmallRoom: true, a: [3], b: [3])
        ];
        var goal = StageModes.GetGoals(GameMode.RescueMission, isSmallRoom: false).Single();

        Assert.Equal(
            [
                "Problem: RescueMission in large rooms has no spawns for team A to come back, so it cannot be played.",
                "Problem: Deathmatch in small rooms has no spawns for the players, so it cannot be played."
            ],
            Find(1, 2, goal));
        Assert.Contains(Find(1, 2, 3), text => text.StartsWith("Problem: RescueMission in large rooms has no goal", StringComparison.Ordinal));

        string[] Find(params uint[] markers) => Describe(ModeSpawnCheck.Find(spawns, Markers(markers), ModeNames));
    }

    [Theory]
    [InlineData(0, 0, null)]
    // Many spawns of the game are a little above or below the ground.
    [InlineData(3000, 0, null)]
    [InlineData(-500, 0, null)]
    [InlineData(5000, 0, "Warning: spawn of Deathmatch is 5.0 m above the ground, so players start with a fall.")]
    [InlineData(-900, 0, "Problem: spawn of Deathmatch has no ground below it, so players who start there fall out of the map.")]
    [InlineData(0, 20000, "Problem: spawn of Deathmatch has no ground below it, so players who start there fall out of the map.")]
    public void Players_need_ground_below_them(float height, float distance, string? expected) =>
        Assert.Equal(expected, FindPlace(new Vector3(distance, height, 0), Floor(0, Ground)));

    [Fact]
    public void Ground_that_lets_players_through_does_not_count()
    {
        Assert.StartsWith("Problem: The collision has no part that stops players", FindPlace(Vector3.Zero, Floor(0, GeoCollisionAttributes.Bullet)));
        Assert.StartsWith(
            "Problem: spawn of Deathmatch has no ground",
            FindPlace(Vector3.Zero, [.. Floor(0, GeoCollisionAttributes.Bullet), .. Floor(3000, Ground)]));
    }

    [Fact]
    public void Only_a_place_that_is_closed_on_all_sides_keeps_players_in()
    {
        const string stuck = "Problem: spawn of Deathmatch is inside something solid, so players who start there cannot get out.";
        var ground = Floor(0, Ground);

        Assert.Equal(stuck, FindPlace(Vector3.Zero, [.. ground, .. Walls(1000, 2000), .. Floor(2000, Ground)]));
        // A wall that is near, a gap in the walls, no roof, and a room are all fine.
        Assert.Null(FindPlace(Vector3.Zero, [.. ground, .. Walls(1000, 2000).Take(6), .. Floor(2000, Ground)]));
        Assert.Null(FindPlace(new Vector3(990, 0, 0), [.. ground, .. Walls(1000, 2000).Take(2)]));
        Assert.Null(FindPlace(Vector3.Zero, [.. ground, .. Walls(1000, 2000)]));
        Assert.Null(FindPlace(Vector3.Zero, [.. ground, .. Walls(4000, 2000), .. Floor(2000, Ground)]));
    }

    [Fact]
    public void The_collision_of_an_object_is_where_the_object_is()
    {
        const uint mesh = 0x222222;
        var geometry = GeomFixtures.Load(GeomFixtures.Build(Endianness.Big, mesh), Endianness.Big);
        foreach (var face in geometry.GeomRefBlocks.Values.SelectMany(blocks => blocks).SelectMany(block => geometry.BlockFaceData[block]))
        {
            face.Attribute = Ground;
        }
        // The mesh is a floor of 100 units with its corner at the object, which is turned by a quarter.
        var placed = new ObjectCopy(
            new PlacedModelReference(), [1], new Vector3(5000, 700, 5000), new Vector3(0, MathF.PI / 2, 0), mesh);

        // The file has the mesh around the middle of the map, where nothing is in the game.
        Assert.True(PlayerCollision.Create(geometry, []).IsEmpty);
        var collision = PlayerCollision.Create(geometry, [placed]);
        Assert.Null(collision.FindFloor(new Vector3(50, 0, 50)));
        Assert.Equal(700f, collision.FindFloor(new Vector3(5050, 900, 4950))!.Value, 0.1f);
        Assert.Null(collision.FindFloor(new Vector3(5250, 900, 5250)));
    }

    [Fact]
    public void Only_bytes_that_say_something_are_a_mistake_in_a_script()
    {
        byte[] script = [0x8D, 2, 0x11, 0x22];

        Assert.Null(ScriptCheck.Check("main", null));
        Assert.Null(ScriptCheck.Check("main", script));
        // The game has zeros behind the end of many scripts.
        Assert.Null(ScriptCheck.Check("main", [.. script, 0, 0]));
        Assert.Equal(FindingSeverity.Warning, ScriptCheck.Check("main", [.. script, 0, 7])!.Severity);
        Assert.Equal(FindingSeverity.Problem, ScriptCheck.Check("main", script[..^1])!.Severity);
    }

    [Fact]
    public void One_check_that_fails_does_not_stop_the_others() => Open("main {\n chara 1\n}\n", async (tools, _) =>
    {
        var map = await MapSnapshot.TakeAsync(tools.Session.Stage.Editors);
        var report = MapChecker.Run(map!,
        [
            new FakeCheck("broken", _ => throw new InvalidDataException("bad bytes")),
            new FakeCheck("good", _ => new MapCheckResult(
                [new MapFinding(FindingSeverity.Warning, "small"), new MapFinding(FindingSeverity.Problem, "big")]))
        ]);

        Assert.Equal(["big", "small"], report.Findings.Select(finding => finding.Text));
        Assert.Equal(["good"], report.Finished);
        Assert.Equal(new SkippedCheck("broken", "A file could not be read: bad bytes"), Assert.Single(report.Skipped));
    });

    [Fact]
    public void Edits_count_before_they_are_saved() => Open(
        $$"""
        main {
            chara [07a516] [222222] -model crate -pos 1 2 3
            if ({{Rule}} == 0) {
                command [4ef1f0] \
                    -off_init [111111] \
                    -off_resp [111111] \
                    -def_init [111111] \
                    -def_resp [111111]
            }
        }
        """,
        async (tools, temp) =>
        {
            var editors = tools.Session.Stage.Editors;
            await tools.Collision.ImportCollision(WorldToolsTests.WriteFloor(temp), "replace");
            Assert.Empty(await Check<ModeSpawnCheck>(tools));
            Assert.Empty(await Check<SpawnPlaceCheck>(tools));

            var spawn = tools.Markers.ListMarkers().Markers.Single();
            await tools.Markers.EditMarker(spawn.Id, [1000, 9500, 1000]);
            Assert.Contains("9.0 m above the ground", Assert.Single(await Check<SpawnPlaceCheck>(tools)).Text);
            await tools.Markers.DeleteMarker(spawn.Id);
            Assert.Contains("none of the markers", Assert.Single(await Check<ModeSpawnCheck>(tools)).Text);
            await tools.Stage.Undo(2);
            Assert.Empty(await Check<ModeSpawnCheck>(tools));

            Assert.Empty(await Check<CollisionMeshCheck>(tools));
            Assert.Empty(await Check<CollisionFileCheck>(tools));
            await editors.MapEditor.PlaceModelAsync(
                GameFixtures.Hash("crate"), "crate", Vector3.One, "main", new PlacedCollision(0x333333));
            var mesh = Assert.Single(await Check<CollisionMeshCheck>(tools));
            Assert.Contains("0x333333 of an object with the model crate", mesh.Text);
            editors.MapEditor.ClearSelection();
            Assert.True(editors.MapEditor.Show(mesh.Target!));
            Assert.Equal(Vector3.One, Assert.IsType<PlacementEntity>(editors.MapEditor.SelectedOutlineItem).Placement.Position);
        },
        GeomFixtures.BuildWithMarkers(Endianness.Big, GeomFixtures.Marker(0x111111, 2, new Vector3(1000, 500, 1000))));

    [Fact]
    public void Models_and_textures_come_from_the_stage_or_the_shared_one() => Open(
        """
        main {
            chara [07a516] [222222] -model crate -pos 1 2 3
            chara [07a516] [222223] -model barrel -pos 4 5 6
            chara [07a516] [222224] -model barrel -pos 7 8 9
            chara [07a516] [222225] -model lamp -pos 7 8 9
        }
        """,
        async (tools, _) =>
        {
            var model = Assert.Single(await Check<ModelCheck>(tools));
            Assert.True(model.IsProblem);
            Assert.Contains($"The model 0x{GameFixtures.Hash("barrel"):X6} is not in the stage", model.Text);
            Assert.Contains("2 times", model.Text);
            // It has nothing to look at, but it is still clear where it would be.
            Assert.True(tools.Session.Stage.Map.Show(model.Target!));

            var texture = Assert.Single(await Check<TextureCheck>(tools));
            Assert.False(texture.IsProblem);
            Assert.Contains("lacks 1 of the 2 textures of lamp", texture.Text);
        },
        files:
        [
            ("crate.mdn", GameFixtures.Model("list", "wood")),
            ("lamp.mdn", GameFixtures.Model("list", "metal", "glass")),
            ("list.txn", GameFixtures.TextureList("list", "wood"))
        ],
        shared: [("common.txn", GameFixtures.TextureList("common", "metal"))]);

    [Fact]
    public void Lights_have_to_reach_the_bounds_of_their_group() => Open("main {\n chara 1\n}\n", async (tools, _) =>
    {
        Assert.Empty(await Check<LightCheck>(tools));
        await tools.Lights.AddLight([0, 0, 0], range: 1000);
        var editors = tools.Session.Stage.Editors;
        var group = editors.MapEditor.LightDocuments.Single().Document.Groups[^1];
        var light = Assert.IsType<LitPointLight>(group.Lights[^1]);
        (group.BoundsMin, group.BoundsMax) = (new Vector4(-500, -500, -500, 0), new Vector4(500, 500, 500, 0));
        Assert.Empty(await Check<LightCheck>(tools));

        // Outside, but near enough to shine into the bounds.
        light.Point = new Vector4(1400, 0, 0, light.Point.W);
        Assert.Empty(await Check<LightCheck>(tools));
        light.Point = new Vector4(2000, 0, 0, light.Point.W);
        var finding = Assert.Single(await Check<LightCheck>(tools));
        Assert.Contains("1.5 m away from the bounds of its group but only shines 1.0 m far", finding.Text);
        Assert.Same(light, Assert.IsType<LightTarget>(finding.Target).Light);
        Assert.True(editors.MapEditor.Show(finding.Target!));
    }, files: [("stage.lt3", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", "n012a.lt3")))]);

    [Fact]
    public void Nodes_that_are_not_connected_well_lead_to_the_node()
    {
        var navigation = NavigationFixtures.Zon();
        // The first link of the second node leads to itself.
        navigation[0x24 + 0x84 + 12] = 1;
        Open("main {\n chara 1\n}\n", async (tools, _) =>
        {
            var findings = await Check<NavigationCheck>(tools);
            Assert.Contains(findings, finding => finding.Text.StartsWith("Node 1 of zone", StringComparison.Ordinal));
            var map = tools.Session.Stage.Map;
            Assert.True(map.Show(findings.First(finding => finding.Target is NavigationTarget { Node: 1 }).Target!));
            Assert.Equal(1, Assert.IsType<NavigationOutlineItem>(map.SelectedOutlineItem).NodeIndex);
        }, files: [("stage.zon", navigation)], game: "arcade");
    }

    [Fact]
    public void Checks_that_cannot_run_say_why()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(temp.GetPath("n001a")).FullName, "notes.txt"), "nothing");
        SingleThreadPump.Run(async () =>
        {
            using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
            using var editors = new MainWindowViewModel(library);
            using var checks = new MapCheckViewModel(editors);
            await MapFixture.Pump(checks.RunAsync());
            Assert.Equal("Open a stage to check it.", checks.Summary);

            await MapFixture.Pump(library.LoadAsync(null, Endianness.Big));
            await MapFixture.Pump(editors.LoadFromFolderAsync(temp.GetPath("n001a")));
            await MapFixture.Pump(checks.RunAsync());

            Assert.Empty(checks.Findings);
            Assert.StartsWith("Nothing was found in n001a.", checks.Summary);
            var reasons = checks.Skipped.ToDictionary(check => check.Name, check => check.Reason);
            Assert.Equal("No script is open.", reasons[new ModelCheck().Name]);
            Assert.Equal("No GEOM is open.", reasons[new ModeSpawnCheck().Name]);
            Assert.Equal("No GEOM is open.", reasons[new CollisionFileCheck().Name]);
            Assert.Equal("No lights are open.", reasons[new LightCheck().Name]);
            Assert.Equal("No ZON is open.", reasons[new NavigationCheck().Name]);
            Assert.Contains($"{MapChecker.Checks.Count - reasons.Count} of {MapChecker.Checks.Count} checks ran", checks.Summary);
        });
    }

    [Fact]
    public void The_list_is_about_the_stage_that_is_open_now() => Open("main {\n chara 1\n}\n", async (tools, temp) =>
    {
        var editors = tools.Session.Stage.Editors;
        var marker = editors.CollisionEditor.Effects.Single();
        var gate = new TaskCompletionSource();
        var other = temp.GetPath("n002a");
        MapFixture.WriteStage(other, "main {\n chara 1\n}\n", GeomFixtures.Build(Endianness.Big, 0x111111));
        using var checks = new MapCheckViewModel(editors,
        [
            new FakeCheck("slow", _ =>
            {
                gate.Task.Wait(TimeSpan.FromSeconds(20));
                return new MapCheckResult([new MapFinding(FindingSeverity.Problem, "wrong", new MarkerTarget(marker.Effect))]);
            })
        ]);

        var first = checks.RunAsync();
        Assert.True(checks.IsRunning);
        gate.SetResult();
        await first;
        Assert.False(checks.IsRunning);
        Assert.Equal("1 problem in n001a. All 1 checks ran.", checks.Summary);
        var finding = Assert.Single(checks.Findings);
        checks.Show(finding);
        Assert.Same(marker, editors.MapEditor.SelectedOutlineItem);
        Assert.False(checks.HasMessage);
        checks.Show(finding with { Target = null });
        Assert.Contains("not at one place", checks.Message);
        editors.MapEditor.DeleteSelected();
        checks.Show(finding);
        Assert.Contains("not on the map any more", checks.Message);
        editors.MapEditor.Undo();

        gate = new TaskCompletionSource();
        var second = checks.RunAsync();
        await editors.LoadFromFolderAsync(other);
        gate.SetResult();
        await second;
        Assert.False(checks.IsRunning);
        Assert.Empty(checks.Findings);
        Assert.StartsWith("Another stage was opened.", checks.Summary);
    }, GeomFixtures.BuildWithMarkers(Endianness.Big, GeomFixtures.Marker(0x123456, 2, Vector3.One)));

    private static async Task<IReadOnlyList<MapFinding>> Check<T>(AgentTools tools) where T : IMapCheck, new()
    {
        var map = await MapSnapshot.TakeAsync(tools.Session.Stage.Editors);
        var result = await Task.Run(() => new T().Run(map!, CancellationToken.None));
        Assert.Null(result.WhyNot);
        return result.Findings;
    }

    /// <summary>Opens a stage of a game whose shared stage has other files.</summary>
    private static void Open(
        string script,
        Func<AgentTools, TempDirectory, Task> test,
        byte[]? geometry = null,
        (string Name, byte[] Data)[]? files = null,
        (string Name, byte[] Data)[]? shared = null,
        string game = "mgo2")
    {
        using var temp = new TempDirectory();
        var folder = temp.GetPath("game/n001a");
        var endianness = game == "arcade" ? Endianness.Little : Endianness.Big;
        MapFixture.WriteStage(folder, script, geometry ?? GeomFixtures.Build(endianness, 0x111111));
        foreach (var (name, data) in files ?? [])
        {
            File.WriteAllBytes(Path.Combine(folder, name), data);
        }
        GameFixtures.WriteStage(
            temp, "game/r_sna01_n", [("data.cnf", ".resident\r\n"u8.ToArray()), ("n.geom", [0]), .. shared ?? []]);
        AgentTools.Run(folder, tools => test(tools, temp), root: temp.GetPath("game"), game: game);
    }

    private static string? FindPlace(Vector3 position, IEnumerable<NavTriangle> collision) => Describe(SpawnPlaceCheck.Find(
        [new ModeSpawns(GameMode.Deathmatch, false, SpawnSide.A, IsRespawn: false, [1])],
        [new MarkerCopy(GeomFixtures.Marker(1, 2, position), 1, "spawn", position)],
        ModeNames,
        new PlayerCollision(collision))).SingleOrDefault();

    private static ModeSpawns[] Teams(GameMode mode, bool isSmallRoom, uint[] a, uint[] b) =>
    [
        new(mode, isSmallRoom, SpawnSide.A, IsRespawn: false, a), new(mode, isSmallRoom, SpawnSide.A, IsRespawn: true, a),
        new(mode, isSmallRoom, SpawnSide.B, IsRespawn: false, b), new(mode, isSmallRoom, SpawnSide.B, IsRespawn: true, b)
    ];

    private static MarkerCopy[] Markers(params uint[] names) => names
        .Select(name => new MarkerCopy(GeomFixtures.Marker(name, 2, Vector3.Zero), name, $"0x{name:X6}", Vector3.Zero))
        .ToArray();

    private static string[] Describe(IEnumerable<MapFinding> findings) =>
        findings.Select(finding => $"{finding.Severity}: {finding.Text}").ToArray();

    private static NavTriangle[] Floor(float height, ulong attribute)
    {
        const float half = FloorSize / 2;
        return
        [
            new(-half, height, -half, -half, height, half, half, height, half, attribute),
            new(-half, height, -half, half, height, half, half, height, -half, attribute)
        ];
    }

    /// <summary>Four walls around the middle, two triangles each.</summary>
    private static NavTriangle[] Walls(float distance, float height)
    {
        (float X, float Z)[] corners = [(-distance, -distance), (distance, -distance), (distance, distance), (-distance, distance)];
        return corners.Zip([.. corners[1..], corners[0]], (from, to) => new NavTriangle[]
        {
            new(from.X, 0, from.Z, to.X, 0, to.Z, to.X, height, to.Z, Ground),
            new(from.X, 0, from.Z, to.X, height, to.Z, from.X, height, from.Z, Ground)
        }).SelectMany(wall => wall).ToArray();
    }

    private sealed class FakeCheck(string name, Func<MapSnapshot, MapCheckResult> run) : IMapCheck
    {
        public string Name => name;
        public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken) => run(map);
    }
}
