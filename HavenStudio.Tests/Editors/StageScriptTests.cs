using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

public sealed class StageScriptTests
{
    [Fact]
    public void Models_of_a_stage_come_from_lists_procs_and_every_command_for_ground_water_and_sky()
    {
        var script = ScriptText.Read("""
            proc 1 {
                command foreach \
                    -argc 2 \
                    -repeat 2 \
                    -data [000011] ground [000012] houses \
                    -exec {
                        chara [7e641f] $arg1 \
                            -model $arg2
                    }
            }

            proc 2 {
                chara [7e641f] $arg1 \
                    -model $arg2
            }

            main {
                @proc1
                @proc2 [000013] hall
                chara [b4478d] [000014] \
                    -model wet_floor
                chara [81700d] [000015] \
                    -model_id rain
                chara [81700d] [000019] \
                    -model_id beam \
                    -add_blend
                chara [ce2d24] [000016] \
                    -model night_sky
                chara [7e641f] [000017] \
                    -model door \
                    -prop door_marker
                chara [e86c81] [000018] \
                    -model paper
            }
            """);

        Assert.Equal(
            Hashes("ground", "houses", "hall", "wet_floor", "rain", "beam", "night_sky"),
            script.StageModels.Select(model => model.Hash));
        Assert.Equal(
            Hashes("ground", "houses", "hall"),
            script.StageModels.Where(model => model.IsSolid).Select(model => model.Hash));
        Assert.Equal(Hash("night_sky"), Assert.Single(script.StageModels, model => model.IsSky).Hash);
        Assert.Equal(Hash("beam"), Assert.Single(script.StageModels, model => model.IsLight).Hash);
        Assert.All(script.StageModels, model => Assert.False(model.IsConditional));
    }

    [Fact]
    public void Model_knows_the_conditions_that_load_it_unless_it_is_always_loaded()
    {
        var script = ScriptText.Read("""
            proc 1 {
                if ({
                    command [5e8ea5]
                } & 64) {
                    chara [7e641f] [000001] \
                        -model shutters
                } else {
                    chara [7e641f] [000002] \
                        -model open_gate
                    chara [7e641f] [000003] \
                        -model ground
                }
            }

            main {
                @proc1
                chara [7e641f] [000003] \
                    -model ground
            }
            """);

        var shutters = script.StageModels.Single(model => model.Hash == Hash("shutters"));
        var gate = script.StageModels.Single(model => model.Hash == Hash("open_gate"));
        Assert.Equal(("proc1", "if [5e8ea5] & 64"), Place(shutters));
        Assert.Equal(("proc1", "unless [5e8ea5] & 64"), Place(gate));
        Assert.Equal(shutters.Ways[0][0].Decision, gate.Ways[0][0].Decision);
        Assert.False(script.StageModels.Single(model => model.Hash == Hash("ground")).IsConditional);

        static (string, string) Place(StageModelReference model)
        {
            var branch = Assert.Single(Assert.Single(model.Ways));
            return (branch.Script, branch.Text);
        }
    }

    [Fact]
    public void Switch_over_a_known_value_has_one_way_and_a_proc_can_call_itself()
    {
        var script = ScriptText.Read("""
            proc 1 {
                switch ($arg1) {
                    case 3 {
                        @proc1 4
                    }
                    case 4 {
                        chara [7e641f] [000001] \
                            -model ground
                        @proc1 4
                    }
                    default {
                        chara [7e641f] [000002] \
                            -model nowhere
                    }
                }
            }

            main {
                @proc1 3
            }
            """);

        var ground = Assert.Single(script.StageModels);
        Assert.Equal(Hash("ground"), ground.Hash);
        Assert.False(ground.IsConditional);
    }

    [Fact]
    public void Every_side_of_a_condition_is_a_look_with_only_its_own_values()
    {
        var script = ScriptText.Read("""
            proc 1 {
                command [71e7d6] \
                    -dir 0 -1000 0 \
                    -color 1000 1000 1000
            }

            proc 2 {
                command [71e7d6] \
                    -dir 0 -1000 0 \
                    -color 100 100 200
                chara [98cbce] [bca62d] \
                    -mono 45
            }

            proc 3 {
                chara [98cbce] [bca62d] \
                    -mono 10
            }

            main {
                command [2ba865] \
                    -viewport 0
                if ({
                    command [5e8ea5]
                } & 32) {
                    @proc2
                } else {
                    @proc3
                    @proc1
                }
            }
            """);

        Assert.Equal(
            ["unless [5e8ea5] & 32  (proc3 + proc1)", "if [5e8ea5] & 32  (proc2)"],
            script.Looks.Select(look => look.Name));
        var looks = script.Looks.Select(look => StageLookParser.Parse(look.Commands, null)).ToArray();
        Assert.Equal([1f, 0.1f], looks.Select(look => look.Sun.Color.X));
        Assert.Equal([0.1f, 0.45f], looks.Select(look => look.ColorFilter.Gray));
        Assert.All(script.Looks, look => Assert.Contains(look.Commands, command => command.Kind == 0x2BA865));
    }

    [Fact]
    public void Stage_without_conditions_has_one_look_and_an_unused_proc_is_another()
    {
        const string used = """
            main {
                command [71e7d6] \
                    -dir 0 -1000 0 \
                    -color 1000 1000 1000
            }
            """;
        const string unused = """
            proc 1 {
                command [71e7d6] \
                    -dir 0 -1000 0 \
                    -color 500 500 500
            }


            """;

        Assert.Single(ScriptText.Read(used).Looks);
        Assert.Single(StageScript.Empty.Looks);
        var looks = ScriptText.Read(unused + used).Looks;
        Assert.Equal("never called  (proc1)", looks[1].Name);
        Assert.Equal([1f, 0.5f], looks.Select(look => StageLookParser.Parse(look.Commands, null).Sun.Color.X));
    }

    [Fact]
    public void Fog_belongs_to_a_look()
    {
        var looks = ScriptText.Read("""
            main {
                if ({
                    command [5e8ea5]
                } & 32) {
                    command [dde914] \
                        -near 0 \
                        -far 65000
                } else {
                    command [dde914] \
                        -near 0 \
                        -far 200000
                }
            }
            """).Looks;

        Assert.Equal([200000f, 65000f], looks.Select(look => StageLookParser.Parse(look.Commands, null).Fog!.Far));
    }

    [Fact]
    public void Folder_of_markers_has_an_object_on_each_marker_that_can_be_moved()
    {
        using var stream = new MemoryStream(GeomFixtures.BuildWithMarkers(
            Endianness.Little,
            GeomFixtures.Marker(Hash("windows"), 0, Vector3.Zero,
                GeomFixtures.Marker(1, 2, new Vector3(100, 200, 300)),
                GeomFixtures.Marker(2, 2, new Vector3(400, 500, 600))),
            GeomFixtures.Marker(Hash("jeep"), 0, Vector3.Zero,
                GeomFixtures.Marker(3, 2, new Vector3(10, 20, 30)),
                GeomFixtures.Marker(4, 2, new Vector3(40, 50, 60))),
            GeomFixtures.Marker(Hash("fan_marker"), 2, new Vector3(7, 8, 9))));
        var geometry = new GeomFile(stream, Endianness.Little);

        var placed = new GcxModelReferenceScanner().Scan(
            ScriptText.Compile("""
                main {
                    chara [e9d9a0] [000001] \
                        -prop_dir windows \
                        -frame window_frame \
                        -glass window_glass
                    chara [192604] [000002] \
                        -prop_name fan_marker \
                        -model fan
                    chara [07a516] [000003] \
                        -model jeep \
                        -eftdir jeep
                }
                """),
            geometry,
            isMgs3: false).PlacedModels;

        Assert.Equal(
            [new Vector3(100, 200, 300), new Vector3(400, 500, 600)],
            Positions("window_frame"));
        Assert.Equal([new Vector3(10, 20, 30), new Vector3(40, 50, 60)], Positions("jeep"));
        Assert.Equal([new Vector3(7, 8, 9)], Positions("fan"));
        Assert.All(placed, model => Assert.NotNull(model.Binding));
        Assert.All(
            placed.Where(model => model.ModelHash == Hash("window_frame")),
            model => Assert.Equal([Hash("window_glass")], model.AdditionalModelHashes));
        Assert.Equal((int)Hash("fan_marker"), placed.Single(model => model.ModelHash == Hash("fan")).SourceEffect!.Name);

        IEnumerable<Vector3> Positions(string name) =>
            placed.Where(model => model.ModelHash == Hash(name)).Select(model => model.Position!.Value);
    }

    [Fact]
    public void Stage_model_can_be_hidden_alone_or_with_its_condition_and_stays_hidden_after_an_edit() => MapFixture.Run(
        """
        proc 1 {
            chara [7e641f] [000001] \
                -model crate
        }

        main {
            if ({
                command [5e8ea5]
            } & 64) {
                @proc1
            }
        }
        """,
        GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111),
        async (map, gcx, _) =>
    {
        var branch = Assert.IsType<StageBranchOutline>(Assert.Single(Models(map).Children));
        var crate = Assert.Single(branch.Models);
        Assert.Equal(("crate", "if [5e8ea5] & 64"), (crate.Name, branch.Branch.Text));
        Assert.All(crate.Models, model => Assert.True(model.Visible));

        using var tree = new SceneTreeViewModel(map);
        tree.Rebuild();
        tree.SetExpanded(Row(Models(map)), true);
        tree.SetExpanded(Row(branch), true);
        Row(crate).IsItemVisible = false;
        Assert.False(crate.IsVisible);
        Assert.All(crate.Models, model => Assert.False(model.Visible));
        crate.IsVisible = true;
        Assert.True(Row(crate).IsItemVisible);
        branch.IsVisible = false;
        Assert.All(crate.Models, model => Assert.False(model.Visible));

        await MapFixture.Pump(gcx.Text.RefreshAsync());
        gcx.Text.Script.Text = gcx.Text.Script.Text.Replace("& 64", "& 32");
        Assert.True(await MapFixture.Pump(gcx.Text.ApplyAsync()));
        while (gcx.IsBusy)
        {
            await MapFixture.Pump(Task.Delay(5));
        }
        await MapFixture.Pump(Task.Delay(20));
        var again = Models(map).Children.OfType<StageBranchOutline>().Single();
        Assert.NotSame(branch, again);
        Assert.Equal("if [5e8ea5] & 32", again.Branch.Text);
        Assert.True(again.IsVisible);

        SceneTreeRow Row(object item) => tree.Rows.OfType<SceneTreeRow>().Single(row => ReferenceEquals(row.Item, item));

        static MapOutlineGroup Models(MapEditorViewModel map) =>
            map.Outline.Single(group => group.Layer == OutlineLayer.StageModels);
    });

    [Fact]
    public void Look_can_be_chosen_with_its_own_sky_and_stays_chosen_after_an_edit() => MapFixture.Run(
        """
        main {
            if ({
                command [5e8ea5]
            } & 32) {
                command [71e7d6] \
                    -dir 0 -1000 0 \
                    -color 100 100 200
                chara [ce2d24] [000001] \
                    -model crate
            } else {
                command [71e7d6] \
                    -dir 0 -1000 0 \
                    -color 1000 1000 1000
            }
        }
        """,
        GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111),
        async (map, gcx, _) =>
    {
        Assert.Equal(["unless [5e8ea5] & 32  (main)", "if [5e8ea5] & 32  (main)"], map.Looks.Select(look => look.Name));
        Assert.Same(map.Looks[0], map.SelectedLook);
        Assert.False(Sky(map).Models[0].Visible);

        map.SelectedLook = map.Looks[1];
        Assert.True(Sky(map).Models[0].Visible);

        var shown = new List<string?>();
        map.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(map.SelectedLook))
            {
                shown.Add(map.SelectedLook?.Name);
            }
        };
        await MapFixture.Pump(gcx.Text.RefreshAsync());
        gcx.Text.Script.Text = gcx.Text.Script.Text.Replace("100 100 200", "100 100 300");
        Assert.True(await MapFixture.Pump(gcx.Text.ApplyAsync()));
        while (gcx.IsBusy)
        {
            await MapFixture.Pump(Task.Delay(5));
        }
        await MapFixture.Pump(Task.Delay(20));

        // The view needs the change to nothing to select the look in the new list.
        Assert.Equal([null, "if [5e8ea5] & 32  (main)"], shown.TakeLast(2));
        Assert.Contains(map.SelectedLook, map.Looks);
        Assert.True(Sky(map).Models[0].Visible);

        static StageModelEntity Sky(MapEditorViewModel map) => Assert.IsType<StageModelEntity>(
            Assert.Single(map.Outline.Single(group => group.Layer == OutlineLayer.StageModels).Children));
    });

    private static uint Hash(string name) => HavenStudio.Utils.String.HashString(name);

    private static uint[] Hashes(params string[] names) => names.Select(Hash).ToArray();
}
