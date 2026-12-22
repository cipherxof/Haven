using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class StageModelLightsTests
{
    [Fact]
    public void Command_gives_its_values_to_the_model_that_it_names()
    {
        var lights = StageModelLights.Parse(ScriptText.Commands("""
            chara [7e641f] ladder \
                -model n006a_ladder \
                -light n006a_outside \
                -a[c7932a] 279 542 653 \
                -coltolsc 500
            """));

        Assert.Equal(
            new StageModelLight(new Vector3(0.279f, 0.542f, 0.653f), 0.5f, Hash("n006a_outside")),
            lights.Find(Hash("n006a_ladder")));
        Assert.Null(lights.Find(Hash("another_model")));
    }

    [Fact]
    public void Models_of_a_list_get_the_values_of_the_command_after_it()
    {
        var lights = StageModelLights.Parse(ScriptText.Commands("""
            command foreach \
                -argc 2 \
                -data [f81201] outside_a [f81202] outside_b \
                -exec {
                    chara [7e641f] $arg1 \
                        -model $arg2 \
                        -l[f6297a] [a63e5d] \
                        -c[7c7362] 1000
                }
            command foreach \
                -argc 2 \
                -data [a57211] inside_a \
                -exec {
                    chara [7e641f] $arg1 \
                        -model $arg2 \
                        -l[f6297a] [548944]
                }
            """));

        Assert.Equal(new StageModelLight(Vector3.One, 1, 0xA63E5D), lights.Find(Hash("outside_a")));
        Assert.Equal(0xA63E5Du, lights.Find(Hash("outside_b"))!.LightFile);
        Assert.Equal(0x548944u, lights.Find(Hash("inside_a"))!.LightFile);
        Assert.Null(lights.Find(0xF81201));
    }

    [Fact]
    public void Model_without_a_light_file_gets_no_lights()
    {
        var lights = StageModelLights.Parse(ScriptText.Commands("""
            chara [7e641f] far \
                -model far_view \
                -a[c7932a] 1354 1354 1354
            """));

        Assert.Null(lights.Find(Hash("far_view"))!.LightFile);
    }

    private static uint Hash(string name) => HavenStudio.Utils.String.HashString(name);
}
