using HavenStudio.Formats.Geo;
using HavenStudio.Services;

namespace HavenStudio.Tests.Services;

public sealed class MinimapSpawnsTests
{
    [Fact]
    public void Positions_use_the_calibration_of_the_game()
    {
        var plane = MinimapSpawns.GetPlane([], new MinimapProjection(0.060, 0.060, -17500, 63000, 8192, 8192));

        Assert.Equal(133.625 / 256.0, plane.U(20500), 3);
        Assert.Equal(0.5, plane.V(-63000), 3);
        Assert.Equal(25.8125 / 256.0, plane.U(-37000), 3);
        Assert.Equal(26.75 / 256.0, plane.V(-117000), 3);
    }

    [Fact]
    public void A_wide_map_has_another_canvas()
    {
        var plane = MinimapSpawns.GetPlane([], new MinimapProjection(0.068, 0.068, 7000, 88500, 16384, 8192));

        Assert.Equal(292.125 / 512.0, plane.U(10000), 3);
        Assert.Equal(135.4375 / 256.0, plane.V(-85000), 3);
        Assert.Equal(114.1875 / 256.0, plane.V(-95000), 3);
    }

    [Fact]
    public void The_camera_uses_the_same_calibration_as_the_spawns()
    {
        var plane = MinimapSpawns.GetPlane([], new MinimapProjection(0.060, 0.060, -17500, 63000, 8192, 8192));
        var camera = new Avalonia3DControl.Core.Cameras.Camera
        {
            Position = new(20500, 9000, -63000),
            Target = new(20500, 9000, -62000),
            FieldOfView = MathF.PI / 4,
            AspectRatio = 1
        };

        var marker = MinimapCamera.Create(camera, plane, 1);
        Assert.Equal(133.625 / 256.0, marker.U, 3);
        Assert.Equal(0.5, marker.V, 3);
        // World Z grows downwards on the map.
        Assert.Equal(Math.PI / 2, marker.Angle!.Value, 3);
        Assert.Equal(Math.PI / 4, marker.ViewAngle, 3);

        camera.Target = camera.Position - OpenTK.Mathematics.Vector3.UnitY;
        Assert.Null(MinimapCamera.Create(camera, plane, 1).Angle);
    }

    [Fact]
    public void Without_a_calibration_the_markers_fill_the_map()
    {
        var plane = MinimapSpawns.GetPlane([Spawn(0x1, 0, 0), Spawn(0x2, 100, 200)], null);

        // With a margin of 5 %, the outer ones are just inside. Both directions have the same scale.
        Assert.InRange(plane.V(0), 0.001, 0.1);
        Assert.InRange(plane.V(200), 0.9, 0.999);
        Assert.Equal(plane.ScaleU, plane.ScaleV);
        Assert.Equal(0.5, plane.U(50), 3);
    }

    [Fact]
    public void Markers_for_the_size_of_the_stage_come_first()
    {
        var plane = MinimapSpawns.GetPlane(
            [
                Spawn(Utils.String.HashString("PRP_STAGE_SIZE_01"), -100, -100),
                Spawn(Utils.String.HashString("PRP_STAGE_SIZE_02"), 100, 100),
                Spawn(0x1, 900, 900)
            ],
            null);

        Assert.Equal(0, plane.U(-100), 3);
        Assert.Equal(1, plane.V(100), 3);
    }

    private static GeoEffect Spawn(uint name, float x, float z) => new()
    {
        Name = (int)name,
        Index = 0x0002,
        X = x,
        Z = z,
        W = 1
    };
}
