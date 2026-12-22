using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class StageModelLightsTests
{
    [Fact]
    public void Command_gives_its_values_to_the_model_that_it_names()
    {
        var lights = StageModelLights.Parse(["""
            chara NewPutStageModelSet ladder \
                -model n006a_ladder \
                -light n006a_outside \
                -a[C7932A] 279 542 653 \
                -coltolsc 500
            """]);

        Assert.Equal(
            new StageModelLight(new Vector3(0.279f, 0.542f, 0.653f), 0.5f, Hash("n006a_outside")),
            lights.Find(Hash("n006a_ladder")));
        Assert.Null(lights.Find(Hash("another_model")));
    }

    [Fact]
    public void Models_of_a_list_get_the_values_of_the_command_after_it()
    {
        var lights = StageModelLights.Parse(["""
            command NewForeach \
                -argc 2 \
                -data [F81201] outside_a [F81202] outside_b \
                -exec proc {
                    [6592A7] NewPutStageModelSet $arg1 \
                        -model $arg2 \
                        -l[F6297A] [A63E5D] \
                        -c[7C7362] 1000
                }
            command NewForeach \
                -argc 2 \
                -data [A57211] inside_a \
                -exec proc {
                    [6592A7] NewPutStageModelSet $arg1 \
                        -model $arg2 \
                        -l[F6297A] [548944]
                }
            """]);

        Assert.Equal(new StageModelLight(Vector3.One, 1, 0xA63E5D), lights.Find(Hash("outside_a")));
        Assert.Equal(0xA63E5Du, lights.Find(Hash("outside_b"))!.LightFile);
        Assert.Equal(0x548944u, lights.Find(Hash("inside_a"))!.LightFile);
        Assert.Null(lights.Find(0xF81201));
    }

    [Fact]
    public void Model_without_a_light_file_gets_no_lights()
    {
        var lights = StageModelLights.Parse(["chara NewPutStageModelSet far -model far_view -a[C7932A] 1354 1354 1354"]);

        Assert.Null(lights.Find(Hash("far_view"))!.LightFile);
    }

    private static uint Hash(string name) => HavenStudio.Utils.String.HashString(name);
}
