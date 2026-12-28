using Avalonia3DControl.Rendering;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class CharacterLightSamplerTests
{
    private static readonly StageHemisphere Script = new()
    {
        Direction = Vector3.UnitX, FrontColor = new Vector3(0.8f), BackColor = new Vector3(0.4f)
    };

    [Fact]
    public void Places_without_a_box_have_the_light_of_the_script()
    {
        var file = File(Group(0, Box(Vector3.Zero, 255)));

        Assert.Null(CharacterLightSampler.Sample([file], new Vector3(5000, 0, 0), Script));
        Assert.Equal(1, CharacterLightSampler.Sample([file], Vector3.Zero, Script)!.FrontColor.X);
    }

    [Fact]
    public void The_edge_of_a_box_mixes_its_light_with_that_of_the_script()
    {
        var light = CharacterLightSampler.Sample([File(Group(0, Box(Vector3.Zero, 0)))], new Vector3(150, 0, 0), Script)!;

        Assert.Equal(0.4f, light.FrontColor.X, 0.001f);
        Assert.Equal(0.2f, light.BackColor.X, 0.001f);
        Assert.True((light.Direction - Vector3.Normalize(new Vector3(1, -1, 0))).Length < 0.001f, light.Direction.ToString());
    }

    [Fact]
    public void A_higher_layer_covers_a_lower_one_as_far_as_it_reaches()
    {
        var file = File(Group(1, Box(Vector3.Zero, 255)), Group(2, Box(new Vector3(200, 0, 0), 51)));

        // The upper box is full, then half, then not there.
        Assert.Equal(0.2f, Front(100), 0.001f);
        Assert.Equal(0.6f, Front(50), 0.001f);
        Assert.Equal(1f, Front(-50), 0.001f);

        float Front(float x) => CharacterLightSampler.Sample([file], new Vector3(x, 0, 0), Script)!.FrontColor.X;
    }

    [Fact]
    public void Boxes_of_one_layer_are_mixed_also_from_several_files()
    {
        var light = CharacterLightSampler.Sample(
            [File(Group(1, Box(Vector3.Zero, 255))), File(Group(1, Box(Vector3.Zero, 51)))], Vector3.Zero, Script)!;

        Assert.Equal(0.6f, light.FrontColor.X, 0.001f);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(LitLight.FlagStage)]
    [InlineData(LitLight.FlagCharacters | LitLight.FlagOff)]
    public void Lights_that_are_off_or_for_the_stage_do_nothing(uint flag)
    {
        var box = Box(Vector3.Zero, 255);
        box.Flag = flag;

        Assert.Null(CharacterLightSampler.Sample([File(Group(0, box))], Vector3.Zero, Script));
    }

    [Fact]
    public void The_fourth_byte_multiplies_a_color()
    {
        var box = Box(Vector3.Zero, 100);
        box.BackColor = new LitColor(51, 0, 0, 3);

        Assert.Equal(0.6f, CharacterLightSampler.GetLight(box).BackColor.X, 0.001f);
    }

    /// <summary>200 wide, and it fades over 100.</summary>
    private static LitCharacterLight Box(Vector3 center, byte brightness) => new()
    {
        Area = new LitCharacterArea
        {
            Center = new Vector4(center, 1),
            HalfSize = new Vector4(100),
            FadeMax = new Vector4(0.01f),
            FadeMin = new Vector4(0.01f),
            Rotation = Vector4.UnitW
        }.WithBounds(),
        Direction = new Vector4(0, -1, 0, 1),
        Color = new LitColor(brightness, brightness, brightness, 1),
        BackColor = new LitColor(0, 0, 0, 1),
        Flag = LitLight.FlagCharacters
    };

    private static LitGroup Group(uint layer, params LitCharacterLight[] lights)
    {
        var group = new LitGroup { Type = 64, Pad = layer };
        group.Lights.AddRange(lights);
        return group;
    }

    private static LitFile File(params LitGroup[] groups)
    {
        var file = new LitFile { Variant = LitVariant.Prefixed };
        file.Groups.AddRange(groups);
        return file;
    }
}
