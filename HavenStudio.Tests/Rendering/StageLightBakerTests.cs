using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

/// <summary>
/// The vertex of these tests is at the origin. Its normal points up and its tangent along X, so its three directions
/// lean towards +X and +Z, -X and +Z, and -Z.
/// </summary>
public sealed class StageLightBakerTests
{
    private static readonly Vector4 BoxMin = new(-100, -100, -100, 0);
    private static readonly Vector4 BoxMax = new(100, 100, 100, 0);

    [Fact]
    public void Point_light_above_a_vertex_reaches_all_three_directions()
    {
        var light = Bake(Point(new Vector3(0, 5, 0), new LitColor(200, 100, 50, 1)));

        // Half of the range is left, and every direction leans 0.5774 towards the normal.
        foreach (var direction in new[] { 4, 8, 12 })
        {
            Assert.Equal(new byte[] { 57, 28, 14, 255 }, light[direction..(direction + 4)]);
        }
    }

    [Fact]
    public void Light_from_the_side_reaches_only_the_direction_that_leans_towards_it()
    {
        var light = Bake(Point(new Vector3(5, 0, 0), new LitColor(200, 200, 200, 1)));

        Assert.Equal(70, light[4]);
        Assert.Equal(0, light[8]);
        Assert.Equal(0, light[12]);
    }

    [Fact]
    public void Light_brighter_than_white_keeps_its_color_and_says_how_bright_it_is()
    {
        var light = Bake(Point(new Vector3(0, 5, 0), new LitColor(200, 100, 50, 10)));

        Assert.Equal(new byte[] { 255, 127, 63, 112 }, light[4..8]);
    }

    [Fact]
    public void Lights_out_of_range_or_out_of_their_box_do_not_count()
    {
        var far = Point(new Vector3(0, 11, 0), new LitColor(200, 200, 200, 1));
        var boxed = Point(new Vector3(0, 5, 0), new LitColor(200, 200, 200, 1));
        boxed.BoxRange = 4;

        Assert.All(Bake(far, boxed)[4..7], value => Assert.Equal(0, value));
    }

    [Fact]
    public void Line_light_shines_from_its_nearest_point()
    {
        var light = Bake(new LitLineLight
        {
            BoundsMin = BoxMin,
            BoundsMax = BoxMax,
            Point = new Vector4(-20, 5, 0, 0),
            Direction = new Vector4(1, 0, 0, 0),
            Length = 40,
            Range = 10,
            Color = new LitColor(200, 200, 200, 1)
        });

        Assert.All(new[] { 4, 8, 12 }, direction => Assert.Equal(57, light[direction]));
    }

    [Theory]
    [InlineData(0f, 57)]
    [InlineData(1f, 0)]
    public void Spot_light_shines_only_inside_its_cone(float sideways, byte expected)
    {
        var light = Bake(new LitSpotLight
        {
            BoundsMin = BoxMin,
            BoundsMax = BoxMax,
            Point = new Vector4(0, 5, 0, 0),
            Direction = new Vector4(new Vector3(sideways, sideways - 1, 0)),
            Umbra = 0.9f,
            Penumbra = 0.8f,
            Range = 10,
            Color = new LitColor(200, 200, 200, 1)
        });

        Assert.Equal(expected, light[4]);
    }

    [Fact]
    public void Black_point_darkens_the_light_but_not_the_ambient_color()
    {
        var lamp = Point(new Vector3(0, 5, 0), new LitColor(200, 200, 200, 1));
        var dark = new LitBlackPoint { BoundsMin = BoxMin, BoundsMax = BoxMax, Point = new Vector4(0, 0, 4, 0), Range = 8 };

        var light = Bake(dark, lamp);

        Assert.Equal(28, light[4]);
        Assert.Equal(128, light[0]);
    }

    [Fact]
    public void Painted_colors_count_as_light_in_the_first_direction_and_get_darker_too()
    {
        var dark = new LitBlackPoint { BoundsMin = BoxMin, BoundsMax = BoxMax, Point = new Vector4(0, 0, 4, 0), Range = 8 };
        var input = new StageLightBaker.Input(
            Mesh(colors: [200, 100, 50, 255]), Matrix4.Identity, new(Vector3.One, 0.5f, null));

        var light = StageLightBaker.Bake(File(dark), input)!;

        Assert.Equal(new byte[] { 50, 25, 12, 255 }, light[4..8]);
        Assert.Equal(new byte[] { 0, 0, 0, 255 }, light[8..12]);
    }

    [Fact]
    public void Box_of_a_line_light_limits_height_and_depth_but_not_the_width()
    {
        // The box has to reach the mesh, but not the vertex.
        var mesh = Mesh(size: 60);

        Assert.Equal(57, StageLightBaker.Bake(File(Line(new Vector4(50, -100, -100, 0))), At(Vector3.Zero, mesh))![4]);
        Assert.Equal(0, StageLightBaker.Bake(File(Line(new Vector4(-100, 1, -100, 0))), At(Vector3.Zero, mesh))![4]);

        static LitLineLight Line(Vector4 min) => new()
        {
            BoundsMin = min,
            BoundsMax = BoxMax,
            Point = new Vector4(-20, 5, 0, 0),
            Direction = new Vector4(1, 0, 0, 0),
            Length = 40,
            Range = 10,
            Color = new LitColor(200, 200, 200, 1)
        };
    }

    [Fact]
    public void Last_area_around_a_vertex_gives_its_ambient_color()
    {
        var light = Bake(
            Area(new LitColor(10, 20, 30, 0), BoxMin, BoxMax),
            Area(new LitColor(40, 50, 60, 0), BoxMin, BoxMax),
            Area(new LitColor(70, 80, 90, 0), new Vector4(50, 50, 50, 0), BoxMax));

        Assert.Equal(new byte[] { 40, 50, 60, 255 }, light[..4]);
    }

    [Fact]
    public void Ambient_color_is_multiplied_by_the_colors_of_the_mesh_and_of_the_placed_model()
    {
        var file = File(Area(new LitColor(100, 100, 100, 0), BoxMin, BoxMax));
        var mesh = Mesh(colors: [255, 128, 0, 77]);

        var light = StageLightBaker.Bake(file, new StageLightBaker.Input(mesh, Matrix4.Identity, new(new Vector3(0.5f, 1, 1), 0, null)))!;

        Assert.Equal(new byte[] { 50, 50, 0, 77 }, light[..4]);
    }

    [Fact]
    public void Groups_that_the_game_skips_give_no_light()
    {
        var file = File(Point(new Vector3(0, 5, 0), new LitColor(200, 200, 200, 1)));
        file.Groups[0].Type |= LitGroup.TypeSkipped;

        Assert.Equal(0, StageLightBaker.Bake(file, At(Vector3.Zero, Mesh()))![4]);
    }

    [Fact]
    public void Lights_that_are_off_or_only_for_characters_give_no_light()
    {
        var off = Point(new Vector3(0, 5, 0), new LitColor(200, 200, 200, 1));
        off.Flag = LitLight.FlagOff;
        var file = File(off, Point(new Vector3(0, 5, 0), new LitColor(200, 200, 200, 1)));
        file.Groups[0].Lights[1].Flag = 0;

        Assert.Equal(0, StageLightBaker.Bake(file, At(Vector3.Zero, Mesh()))![4]);
    }

    [Fact]
    public void Placed_mesh_is_lit_where_it_stands()
    {
        var file = File(Point(new Vector3(50, 5, 0), new LitColor(200, 200, 200, 1)));

        Assert.Equal(0, StageLightBaker.Bake(file, At(Vector3.Zero, Mesh()))![4]);
        Assert.Equal(57, StageLightBaker.Bake(file, At(new Vector3(50, 0, 0), Mesh()))![4]);
    }

    [Fact]
    public void Mesh_without_tangents_or_without_the_flag_keeps_its_own_colors()
    {
        var file = File(Point(new Vector3(0, 5, 0), new LitColor(200, 200, 200, 1)));

        Assert.Null(StageLightBaker.Bake(file, At(Vector3.Zero, Mesh(tangents: []))));
        Assert.Null(StageLightBaker.Bake(file, At(Vector3.Zero, Mesh(takesLights: false))));
    }

    private static byte[] Bake(params LitLight[] lights) => StageLightBaker.Bake(File(lights), At(Vector3.Zero, Mesh()))!;

    private static StageLightBaker.Input At(Vector3 position, StageMesh mesh) =>
        new(mesh, Matrix4.CreateTranslation(position), new(Vector3.One, 0, null));

    private static StageMesh Mesh(
        float[]? tangents = null, byte[]? colors = null, bool takesLights = true, float size = 0) => new()
    {
        VertexCount = 1,
        Positions = [0, 0, 0],
        Normals = [0, 1, 0],
        Tangents = tangents ?? [1, 0, 0],
        Colors = colors ?? [],
        TakesStageLights = takesLights,
        BoundsMin = new Vector3(-size),
        BoundsMax = new Vector3(size)
    };

    private static LitFile File(params LitLight[] lights)
    {
        var group = new LitGroup { BoundsMin = BoxMin, BoundsMax = BoxMax };
        foreach (var light in lights)
        {
            light.Flag |= LitLight.FlagStage;
            group.Lights.Add(light);
        }
        var file = new LitFile();
        file.Groups.Add(group);
        return file;
    }

    private static LitPointLight Point(Vector3 position, LitColor color) =>
        new() { Point = new Vector4(position), Color = color, Range = 10, BoxRange = 10 };

    private static LitParallelLight Area(LitColor ambient, Vector4 min, Vector4 max) =>
        new() { BoundsMin = min, BoundsMax = max, Ambient = ambient };
}
