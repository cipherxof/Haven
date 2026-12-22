using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Rendering;
using Avalonia3DControl.Rendering.OpenGL;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class StagePictureTests
{
    private static readonly StageExposure Exposure = new();

    [Fact]
    public void Exposure_starts_at_the_brightness_of_the_first_picture_and_then_follows_slowly()
    {
        var meter = new StageExposureMeter();
        meter.Measure(0.25f, 1, Exposure, 0.1f);
        var first = meter.GetCurve(Exposure);
        Assert.Equal(2f, first.X, 4);
        Assert.False(meter.IsSettled);

        meter.Measure(0.125f, 1, Exposure, 0.3f);
        Assert.Equal(2f * MathF.Pow(2, 0.1f), meter.GetCurve(Exposure).X, 4);
        Assert.False(meter.IsSettled);
    }

    [Fact]
    public void Exposure_settles_when_the_picture_stays_the_same()
    {
        var meter = new StageExposureMeter();
        meter.Measure(0.25f, 1, Exposure, 0.1f);
        meter.Measure(0.25f, 1, Exposure, 0.1f);

        Assert.True(meter.IsSettled);
        meter.Reset();
        Assert.False(meter.HasValue);
    }

    [Fact]
    public void Exposure_with_a_fixed_middle_does_not_depend_on_the_mean()
    {
        var settings = Exposure with { FixedMiddle = 0.25f, FixedMiddleShare = 1, Key = 0.5f };
        var (dark, bright) = (new StageExposureMeter(), new StageExposureMeter());
        dark.Measure(0.01f, 1, settings, 0);
        bright.Measure(0.9f, 1, settings, 0);

        Assert.Equal(dark.GetCurve(settings), bright.GetCurve(settings));
        Assert.Equal(2f, dark.GetCurve(settings).X, 4);
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(7.5f)]
    public void Blur_keeps_the_brightness(float width)
    {
        var weights = StagePicture.GetBlurWeights(width);

        Assert.Equal(1f, weights[0] + 2 * weights.Skip(1).Sum(), 4);
        Assert.Equal(weights.OrderDescending(), weights);
    }

    [Fact]
    public void Contrast_of_zero_changes_nothing()
    {
        Assert.Equal(1f, StagePicture.GetContrast(0), 4);
        Assert.True(StagePicture.GetContrast(0.2f) > 1);
        Assert.True(StagePicture.GetContrast(-0.2f) < 1);
    }

    [Fact]
    public void Shadow_map_holds_the_view_and_what_stands_between_it_and_the_sun()
    {
        var caster = (Min: new Vector3(-10, 5000, -10), Max: new Vector3(10, 5010, 10));

        var fit = StageShadowFit.Create(Vector3.Zero, 100, -Vector3.UnitY, 1000, [caster]);

        Assert.Equal(0.2f, fit.TexelSize, 5);
        foreach (var point in new[] { new Vector3(99, 0, 0), new Vector3(0, -99, 0), new Vector3(0, 0, -99), caster.Max })
        {
            var inside = Vector3.TransformPosition(point, fit.Matrix);
            Assert.True(MathF.Abs(inside.X) <= 1 && MathF.Abs(inside.Y) <= 1 && MathF.Abs(inside.Z) <= 1, $"{point}: {inside}");
        }
    }

    [Fact]
    public void Shadow_map_moves_in_whole_texels()
    {
        var first = StageShadowFit.Create(Vector3.Zero, 100, -Vector3.UnitY, 1000, []);
        var second = StageShadowFit.Create(new Vector3(0.33f, 0, 0.71f), 100, -Vector3.UnitY, 1000, []);

        var moved = (Vector3.TransformPosition(Vector3.Zero, second.Matrix) - Vector3.TransformPosition(Vector3.Zero, first.Matrix)) * 500;

        Assert.Equal(MathF.Round(moved.X), moved.X, 2);
        Assert.Equal(MathF.Round(moved.Y), moved.Y, 2);
    }

    [Theory]
    [InlineData(0, -50, true)]
    [InlineData(0, 100, true)]
    [InlineData(0, 900, false)]
    [InlineData(1500, 100, false)]
    public void Sky_that_starts_above_the_ground_is_there_for_a_camera_below_it(float x, float y, bool expected)
    {
        Assert.Equal(expected, SceneRenderer.IsUnderSky(new Vector3(-1000, 22, -1000), new Vector3(1000, 800, 1000), new Vector3(x, y, 0)));
    }

    [Fact]
    public void Shadows_end_with_the_stage()
    {
        var camera = new Camera
        {
            Mode = ProjectionMode.Perspective, Position = new Vector3(0, 0, -300), Target = Vector3.Zero, AspectRatio = 2
        };

        var small = StageRenderer.GetShadowSpheres(camera, [(new Vector3(-50), new Vector3(50))], 1000).ToArray();
        var large = StageRenderer.GetShadowSpheres(camera, [(new Vector3(-9000), new Vector3(9000))], 1000).ToArray();

        Assert.Equal((Vector3.Zero, new Vector3(50).Length), Assert.Single(small));
        Assert.Equal(4, large.Length);
        Assert.Equal((Vector3.Zero, new Vector3(9000).Length), large[^1]);
    }

    [Fact]
    public void Sphere_around_a_view_holds_its_corners()
    {
        var camera = new Camera { Position = new Vector3(1, 2, 3), Target = new Vector3(1, 2, 13), AspectRatio = 2 };

        var (center, radius) = StageShadowFit.GetViewSphere(camera, 10, 1000);

        foreach (var distance in new[] { 10f, 1000f })
        {
            var up = distance * MathF.Tan(camera.FieldOfView / 2);
            var corner = camera.Position + new Vector3(up * 2, up, distance);
            Assert.True((corner - center).Length <= radius * 1.001f);
        }
    }
}
