using Avalonia3DControl.Rendering;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class StageLookParserTests
{
    [Fact]
    public void Stage_without_commands_has_the_values_of_the_game_and_no_sun()
    {
        var look = StageLookParser.Parse([], null);

        Assert.Equal(new StageExposure(), look.Exposure);
        Assert.Equal(new StageBloom(), look.Bloom);
        Assert.Equal(new StageColorFilter(), look.ColorFilter);
        Assert.Null(look.Fog);
        Assert.Equal(Vector3.Zero, look.Sun.Color);
    }

    [Fact]
    public void Sun_comes_from_the_script_or_else_from_the_light_file()
    {
        var file = new LitFile { Color = new LitColor(255, 0, 51, 2), Direction = new Vector4(0, 0, 5, 0) };

        var fromScript = StageLookParser.Parse(
            ScriptText.Commands("""
                command [71e7d6] \
                    -dir 0 -1000 0 \
                    -color 1500 1000 500 \
                    -chara_color 100 200 300
                """),
            file).Sun;
        var fromFile = StageLookParser.Parse([], file).Sun;

        Assert.Equal(-Vector3.UnitY, fromScript.Direction);
        Assert.Equal(new Vector3(1.5f, 1, 0.5f), fromScript.Color);
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), fromScript.ObjectColor);
        Assert.Equal(Vector3.UnitZ, fromFile.Direction);
        Assert.Equal(new Vector3(2, 0, 0.4f), fromFile.Color);
    }

    [Fact]
    public void First_command_sets_the_stage_up_and_names_can_be_hashes()
    {
        var look = StageLookParser.Parse(
            ScriptText.Commands("""
                chara [66b099] [66b099] \
                    -near 100 \
                    -far 400000 \
                    -rgb 745 756 509 \
                    -limit 0 371
                command [71e7d6] \
                    -d[019d92] 0 0 1000 \
                    -c[693e58] 1000 1000 1000
                command [71e7d6] \
                    -d[019d92] 1000 0 0
                """),
            null);

        Assert.Equal(new StageFog(100, 400000, new Vector3(0.745f, 0.756f, 0.509f), 0, 0.371f), look.Fog);
        Assert.Equal(Vector3.UnitZ, look.Sun.Direction);
    }

    [Fact]
    public void Light_of_the_surroundings_goes_down_and_then_around()
    {
        // n005a. The light has the direction of the sun there.
        var look = StageLookParser.Parse(
            ScriptText.Commands("""
                command [71e7d6] \
                    -dir 241 -939 -241 \
                    -hemispherelight_rot 70 135
                """),
            null);

        Assert.True((look.Hemisphere.Direction - look.Sun.Direction).Length < 0.01f, look.Hemisphere.Direction.ToString());
    }

    [Fact]
    public void Objects_have_one_color_towards_the_light_of_the_surroundings_and_another_behind()
    {
        var light = StageLookParser.Parse(
            ScriptText.Commands("""
                command [71e7d6] \
                    -hemispherelight_rot 90 0 \
                    -hemispherelight_frontcolor 374 400 300 600 \
                    -hemispherelight_backcolor 100 200 300 600
                """),
            null).Hemisphere;

        Assert.True((light.GetLight(Vector3.UnitY) - new Vector3(0.374f, 0.4f, 0.3f)).Length < 0.001f);
        Assert.True((light.GetLight(-Vector3.UnitY) - new Vector3(0.1f, 0.2f, 0.3f)).Length < 0.001f);
        Assert.True((light.GetLight(Vector3.UnitX) - new Vector3(0.237f, 0.3f, 0.3f)).Length < 0.001f);
    }

    [Theory]
    [InlineData("-dir 0 -1 0", 0.5f, 0.5f)]
    [InlineData("-hemispherelight_frontcolor 400 400 400 0", 0.4f, 0)]
    [InlineData("-hemispherelight_backcolor 400 400 400 0", 0, 0.4f)]
    public void A_color_that_the_script_leaves_out_is_only_black_when_it_has_others(string options, float front, float back)
    {
        var light = StageLookParser.Parse(ScriptText.Commands($"command [71e7d6] {options}"), null).Hemisphere;

        Assert.Equal((new Vector3(front), new Vector3(back)), (light.FrontColor, light.BackColor));
    }

    [Fact]
    public void Fog_can_also_be_set_by_the_command_that_most_stages_use()
    {
        var look = StageLookParser.Parse(
            ScriptText.Commands("""
                command [dde914] \
                    -near 10000 \
                    -far 90000 \
                    -rgb 109 125 137 \
                    -limit 0 875
                """),
            null);

        Assert.Equal(new StageFog(10000, 90000, new Vector3(0.109f, 0.125f, 0.137f), 0, 0.875f), look.Fog);
    }

    [Theory]
    [InlineData("eedc7a", 0.4f)]
    [InlineData("000000", 1f)]
    public void Command_of_a_kind_that_the_game_does_not_know_is_skipped(string kind, float expected)
    {
        // n020a. The object still has the name that it has in other stages.
        var commands = ScriptText.Commands($"chara [{kind}] [d8204f] \\\n -t[dd2735] 102 \\\n -u[0e60d9] 0");

        Assert.Equal(expected, StageLookParser.Parse(commands, null).Glare.Threshold);
        Assert.Equal(kind == "eedc7a", commands.Any(StageLookParser.IsLookCommand));
    }

    [Theory]
    [InlineData(40, null)]
    [InlineData(300, 3f)]
    public void Glow_is_wide_only_from_half_a_pixel_on(int value, float? expected)
    {
        var look = StageLookParser.Parse(
            ScriptText.Commands($"command [736d11] \\\n -t[dd2735] 800 \\\n -g[f08179] {value}"), null);

        Assert.Equal(0.8f, look.Bloom.Threshold);
        Assert.Equal(expected, look.Bloom.Width);
    }
}
