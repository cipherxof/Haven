using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Editors;

public sealed class StageScriptTests
{
    [Fact]
    public void Models_of_a_stage_come_from_lists_and_procs()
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
                chara [7e641f] [000017] \
                    -model door \
                    -prop door_marker
                chara [e86c81] [000018] \
                    -model paper
            }
            """);

        Assert.Equal(Hashes("ground", "houses", "hall"), script.StageModels.Select(model => model.Hash));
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

    private static uint Hash(string name) => HavenStudio.Utils.String.HashString(name);

    private static uint[] Hashes(params string[] names) => names.Select(Hash).ToArray();
}
