using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Putting the spawns and bases of the game modes where a map needs them.</summary>
public sealed class GameplayMarkerTests
{
    /// <summary>The ground covers 200 units along X and Z from here on. The spawns are one meter apart, so most miss it.</summary>
    private const string Script = """
        main {
            chara [07a516] [111111] -model crate -pos 0 50 0 -dir 16384 0 0
            if ({
                command [f576c7]
            } == 1) {
                command [4ef1f0] \
                    -off_init [a00001] [a00002] \
                    -off_resp [a00001] [a00002] \
                    -def_init [b00001] \
                    -def_resp [b00002]
            }
            if ({
                command [f576c7]
            } == 5) {
                command [4ef1f0] \
                    -off_init [a00001] \
                    -def_init [b00001]
                command [bed7a5] \
                    -prp [c00001] \
                    -resp1 [c00002] \
                    -resp2 [c00003]
            }
        }
        """;

    [Fact]
    public void The_script_says_what_a_mode_needs() => Run(Script, SomeMarkers(), async (map, _, _) =>
    {
        var gameplay = await map.FindGameplayMarkersAsync();

        Assert.Equal(
            [
                "Spawns of team A: 2, 1 missing, also Base Mission",
                "Spawns of team B at the start: 1, 0 missing, also Base Mission",
                "Spawns of team B to come back: 1, 1 missing, also "
            ],
            Describe(GameMode.TeamDeathmatch));
        Assert.Equal("[c00001]: 3, 2 missing, also ", Describe(GameMode.BaseMission)[^1]);
        Assert.Empty(Describe(GameMode.Deathmatch));

        string[] Describe(GameMode mode) => gameplay
            .Where(markers => markers.Mode == mode && !markers.IsSmallRoom)
            .Select(markers =>
                $"{markers.Title}: {markers.Names.Count}, {markers.Missing} missing, also {string.Join(", ", markers.OtherModes)}")
            .ToArray();
    });

    [Fact]
    public void Spawns_move_to_the_place_and_missing_ones_are_added() => Run(Script, SomeMarkers(), async (map, _, collision) =>
    {
        var before = collision.CopyDocument();
        var spawns = (await map.FindGameplayMarkersAsync())
            .First(markers => markers is { Mode: GameMode.TeamDeathmatch, Title: "Spawns of team A" });

        map.PlaceGameplayMarkers(spawns, new Vector3(550, 500, 100));

        var folder = collision.Effects[0];
        Assert.Equal([0xA00001, 0xA00002, 0xB00001], folder.Children.Select(marker => marker.Effect.Name));
        // The first one stands on the ground. There is none under the other one.
        Assert.Equal(new Vector3(50, 50, 100), PositionOf(folder.Children[0]));
        Assert.Equal(new Vector3(1050, 500, 100), PositionOf(folder.Children[1]));
        Assert.Equal(folder.Children[0].Effect.Index, folder.Children[1].Effect.Index);
        Assert.Equal("There is no ground near 1 marker, so more space around the place is needed. Also used by Base Mission.", map.Notice);
        Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
        Assert.True(collision.IsDirty);

        map.Undo();
        Assert.Equal(before, collision.CopyDocument());
        Assert.False(map.CanUndo);
        map.Redo();
        Assert.Equal(new Vector3(1050, 500, 100), PositionOf(folder.Children[1]));
    });

    [Fact]
    public void Spawns_do_not_fall_off_an_edge() => Run(Script, SomeMarkers(), async (map, _, collision) =>
    {
        var spawns = (await map.FindGameplayMarkersAsync())
            .First(markers => markers is { Mode: GameMode.TeamDeathmatch, Title: "Spawns of team B at the start" });

        // The ground is two meters below.
        map.PlaceGameplayMarkers(spawns, new Vector3(100, 2050, 100));

        Assert.Equal(new Vector3(100, 2050, 100), PositionOf(collision.Effects[0].Children[1]));
        Assert.Contains("no ground near 1 marker", map.Notice);
    });

    [Fact]
    public void A_base_has_its_spawns_around_it() => Run(Script, SomeMarkers(), async (map, _, collision) =>
    {
        var homeBase = (await map.FindGameplayMarkersAsync()).First(markers => markers.Title == "[c00001]");

        map.PlaceGameplayMarkers(homeBase, new Vector3(100, 0, 100));

        var markers = collision.Effects.Where(effect => effect.Effect.Name >> 16 == 0xC0).ToArray();
        Assert.Equal([0xC00001, 0xC00002, 0xC00003], markers.Select(marker => marker.Effect.Name).Order());
        Assert.Equal(new Vector3(100, 50, 100), PositionOf(markers.Single(marker => marker.Effect.Name == 0xC00001)));
        Assert.All(
            markers.Where(marker => marker.Effect.Name != 0xC00001),
            marker => Assert.Equal(2000, (PositionOf(marker) - new Vector3(100, 0, 100)).Length, 0.1f));
    });

    [Fact]
    public void Stages_without_modes_have_nothing_to_place() => Run("main {\n}\n", SomeMarkers(), async (map, _, _) =>
        Assert.Empty(await map.FindGameplayMarkersAsync()));

    private static byte[] SomeMarkers() => Markers(
        GeomFixtures.Marker(0x5000, 0, Vector3.Zero,
            GeomFixtures.Marker(0xA00001, 2, new Vector3(9000, 0, 0)),
            GeomFixtures.Marker(0xB00001, 2, new Vector3(8000, 0, 0))),
        GeomFixtures.Marker(0xC00001, 2, new Vector3(7000, 0, 0)));

    private static Vector3 PositionOf(CollisionEffectViewModel marker) => new(marker.X, marker.Y, marker.Z);
}
