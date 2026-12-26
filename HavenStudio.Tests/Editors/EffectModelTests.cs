using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

/// <summary>What the game shows at the markers of a stage.</summary>
public sealed class EffectModelTests
{
    private const string Rule = "{\n command [f576c7]\n}";

    /// <summary>A stage has thousands of markers, and moving many of them would upload all of them every time.</summary>
    [Fact]
    public void Moving_a_marker_leaves_the_others_alone() => MapFixture.Run(
        "main {\n    chara 1\n}\n",
        MapFixture.Markers(
            GeomFixtures.Marker(0xAAAAAA, 2, Vector3.Zero),
            GeomFixtures.Marker(0xBBBBBB, 2, new Vector3(500, 0, 0))),
        (_, _, collision) =>
        {
            var moved = Assert.Single(collision.FindEffectModels(collision.Effects[0]));
            var other = Assert.Single(collision.FindEffectModels(collision.Effects[1]));
            other.VerticesNeedUpdate = false;

            collision.Effects[0].SetPosition(100, 0, 0);

            Assert.Equal(100, moved.Position.X);
            Assert.False(other.VerticesNeedUpdate);
            collision.Effects[0].IsVisible = false;
            Assert.False(moved.Visible);
            return Task.CompletedTask;
        });

    [Fact]
    public void Commands_of_the_script_say_what_the_game_shows_at_a_marker()
    {
        var models = Find("""
            proc 1 {
                command [0a0828] \
                    -prop $arg1 \
                    -id $arg2
            }

            main {
                @proc1 drum 113
                @proc1 camo 140
                @proc1 rifle 3
                command [43f375] \
                    -propM target_small \
                    -prop0 target_1 \
                    -prop1 target_2
                chara [bed7a5] [111111] \
                    -team 1 \
                    -prp home
                chara [bed7a5] [222222] \
                    -weaponbase 1 \
                    -team 0 \
                    -prp weapons
                chara [ea81ab] [333333] \
                    -weapon 65 \
                    -prop mine
                command [b577cd] \
                    -props boxes
                chara [be7af5] [444444] \
                    -prp base
                command [2b1307] \
                    -prop gate
            }
            """);

        Assert.Equal([("ibox_item_large", 250)], Shown("drum"));
        Assert.Equal([("ibox_item_small", 250)], Shown("camo"));
        Assert.Equal([("ibox_item_mid", 250)], Shown("rifle"));
        Assert.Equal([("kerotan_sk", 900)], Shown("target_small"));
        Assert.Equal([("kerotan_sk", 900)], Shown("target_1"));
        Assert.Equal([("gako_sk", 900)], Shown("target_2"));
        Assert.Equal([("mgs2_goal_sphere_sk", 2300), ("mgo2_goal_line_red_sk", 0)], Shown("PRP_RUGBY_GOAL_A1"));
        Assert.Equal([("mgs2_goal_sphere_sk", 2300), ("mgo2_goal_line_blue_sk", 0)], Shown("PRP_RUGBY_GOAL_B1"));
        Assert.Equal([("mgo2_main_t_blue_sk", 2300), ("mgo2_terminal_line_blue_sk", 0)], Shown("home"));
        Assert.Equal([("mgo2_terminal_line_red_sk", 0)], Shown("weapons"));
        Assert.Equal([("smin_put_def_sub", 0)], Shown("mine"));
        Assert.Equal([("cbox_a_sk", 0)], Shown("any", "boxes"));
        // A checkpoint of Race Mission looks like a base that no team has.
        Assert.Equal([("mgs2_goal_sphere_sk", 2300), ("mgo2_terminal_line_gray_sk", 0)], Shown("base"));
        Assert.Equal(Shown("base"), Shown("gate"));
        Assert.Empty(Shown("any"));

        (string, float)[] Shown(string marker, string? folder = null) =>
            models[Marker(marker), folder == null ? null : Marker(folder)]
                .Select(model => (Names.Single(name => GclNames.Hash(name) == model.Hash), model.Height))
                .ToArray();
    }

    [Fact]
    public void Marker_can_have_another_model_in_another_mode()
    {
        var modes = StageModes.Read(ScriptText.Compile($$"""
            main {
                if ({{Rule}} == 3) {
                    command [43f375] \
                        -propM target
                } else if ({{Rule}} == 13) {
                    command [04b041] \
                        -propM target
                }
            }
            """), GclLanguageStore.Current.Names);

        Assert.Equal(GclNames.Hash("kerotan_sk"), Assert.Single(Shown(GameMode.CaptureMission)).Hash);
        Assert.Equal(GclNames.Hash("tmbm_put_def"), Assert.Single(Shown(GameMode.Interval)).Hash);
        Assert.Empty(Shown(GameMode.Deathmatch));

        IReadOnlyList<EffectModel> Shown(GameMode mode) => modes.GetModels(mode, isSmallRoom: true)[Marker("target"), null];
    }

    [Fact]
    public void Model_is_selected_moved_and_hidden_with_the_effect() => MapFixture.Run(
        """
        main {
            command [0a0828] \
                -prop drum \
                -id 113
            command [0a0828] \
                -prop camo \
                -id 140
        }
        """,
        GeomFixtures.BuildWithMarkers(EndianBinaryReader.DefaultEndianness, Marker("drum"), Marker("camo")),
        async (map, _, collision) =>
        {
            await MapFixture.Pump(map.GameModelUpdateTask);
            map.EffectsVisible = true;
            var drum = collision.Effects[0];
            var shown = collision.FindEffectModels(drum);
            Assert.Equal(2, shown.Count);
            Assert.All(shown, model => Assert.True(model.Visible));
            var box = shown[1];
            Assert.True(Assert.IsType<EffectMarker>(shown[0]).HasGameModel);
            // The model of the fixture is 200 high, and the game shows items 250 above their marker.
            Assert.Equal((new Vector3(-99, 251, 1), new Vector3(101, 451, 1)), box.GetBoundingBox());

            // The files of the stage lack the other model.
            var pin = Assert.Single(collision.FindEffectModels(collision.Effects[1]));
            Assert.False(Assert.IsType<EffectMarker>(pin).HasGameModel);

            collision.SelectedEffect = drum;
            Assert.True(box.HasOutline);
            drum.SetPosition(1000, 0, 0);
            Assert.Equal(new Vector3(1000, 0, 0), box.Position);
            drum.IsVisible = false;
            Assert.All(shown, model => Assert.False(model.Visible));
        },
        ("ibox_item_large.mdn", Model(0x77)));

    [Fact]
    public async Task Models_come_from_the_shared_stage_first_and_are_loaded_once()
    {
        using var stage = new TempDirectory();
        using var shared = new TempDirectory();
        // The copies in the stages name textures that do not exist.
        File.WriteAllBytes(stage.GetPath("kerotan_sk.mdn"), Model(0x1));
        File.WriteAllBytes(shared.GetPath("kerotan_sk.mdn"), Model(0x2));
        var workspace = new WorkspaceCatalog(stage.Path, EndianBinaryReader.DefaultEndianness);
        var snapshot = await workspace.ScanAsync();
        var sharedWorkspace = new WorkspaceCatalog(shared.Path, EndianBinaryReader.DefaultEndianness);
        await sharedWorkspace.ScanAsync();
        using var loader = new ProjectModelLoader { OpenShared = _ => Task.FromResult<IWorkspaceCatalog?>(sharedWorkspace) };
        var effects = Find("main {\n command [4b301d] \\\n -prop target\n}");

        var first = Assert.Single((await LoadAsync()).Create(Marker("target"), null));
        var second = Assert.Single((await LoadAsync()).Create(Marker("target"), null));

        Assert.Equal(0x2, first.Source.Document.Textures[0].NameHash);
        Assert.Same(first.Source, second.Source);
        Assert.NotSame(first.Models[0], second.Models[0]);

        Task<EffectModelSet> LoadAsync() => loader.LoadEffectModelsAsync(effects, workspace, snapshot, CancellationToken.None);
    }

    private static readonly string[] Names =
    [
        "ibox_item_small", "ibox_item_mid", "ibox_item_large", "kerotan_sk", "gako_sk", "smin_put_def_sub", "cbox_a_sk",
        "mgs2_goal_sphere_sk", "mgo2_goal_line_red_sk", "mgo2_goal_line_blue_sk", "mgo2_main_t_blue_sk",
        "mgo2_terminal_line_blue_sk", "mgo2_terminal_line_red_sk", "mgo2_terminal_line_gray_sk"
    ];

    private static EffectModels Find(string script) =>
        EffectModels.Find(ScriptWalker.Walk(ScriptText.Compile(script), GclLanguageStore.Current.Names));

    private static GeoEffect Marker(string name) => GeomFixtures.Marker(GclNames.Hash(name), 2, Vector3.One);

    private static byte[] Model(int texture)
    {
        using var stream = new MemoryStream();
        MdnFile.Write(stream, GameFixtures.Square(texture), EndianBinaryReader.DefaultEndianness);
        return stream.ToArray();
    }
}
