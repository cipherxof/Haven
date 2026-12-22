using Avalonia;
using Avalonia3DControl.Core.Cameras;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class MapGizmoTests
{
    private static readonly Size Viewport = new(1200, 800);

    [Fact]
    public void Arrows_point_along_the_axes_and_keep_their_size()
    {
        var camera = Camera(new Vector3(6000, 5000, 8000), Vector3.Zero);
        var near = MapGizmo.Create(camera, Viewport, Vector3.Zero)!;
        Assert.Equal(new Point(600, 400), Round(near.Center));
        Assert.Equal([MapDragAxis.X, MapDragAxis.Y, MapDragAxis.Z], near.Arrows.Select(arrow => arrow.Axis));
        Assert.Equal(3, near.Planes.Count);
        var up = near.Arrows[1];
        Assert.Equal(600, up.Tip.X, 1);
        Assert.InRange(400 - up.Tip.Y, 60, 100);

        camera.Position *= 20;
        var far = MapGizmo.Create(camera, Viewport, Vector3.Zero)!;
        Assert.Equal(near.Arrows[1].Tip.Y, far.Arrows[1].Tip.Y, 1);
    }

    [Fact]
    public void Every_part_can_be_grabbed()
    {
        var gizmo = MapGizmo.Create(Camera(new Vector3(6000, 5000, 8000), Vector3.Zero), Viewport, Vector3.Zero)!;
        foreach (var arrow in gizmo.Arrows)
        {
            Assert.Equal(arrow.Axis, gizmo.HitTest(arrow.Start + (arrow.Tip - arrow.Start) * 0.9));
        }
        foreach (var plane in gizmo.Planes)
        {
            var middle = new Point(plane.Corners.Average(corner => corner.X), plane.Corners.Average(corner => corner.Y));
            Assert.Equal(plane.Axis, gizmo.HitTest(middle));
        }
        Assert.Equal(MapDragAxis.Ground, gizmo.HitTest(gizmo.Center));
        Assert.Equal(MapDragAxis.None, gizmo.HitTest(new Point(20, 20)));
    }

    [Fact]
    public void Arrows_that_point_at_the_camera_and_positions_behind_it_are_left_out()
    {
        var camera = Camera(new Vector3(0, 0, 9000), Vector3.Zero);
        var gizmo = MapGizmo.Create(camera, Viewport, Vector3.Zero)!;
        Assert.Equal([MapDragAxis.X, MapDragAxis.Y], gizmo.Arrows.Select(arrow => arrow.Axis));
        Assert.Equal([MapDragAxis.XY], gizmo.Planes.Select(plane => plane.Axis));

        Assert.Null(MapGizmo.Create(camera, Viewport, new Vector3(0, 0, 20000)));
        Assert.Null(MapGizmo.Create(camera, default, Vector3.Zero));
    }

    [Fact]
    public void Effect_pins_stand_on_their_position_and_face_the_camera()
    {
        var camera = Camera(new Vector3(0, 0, 30000), Vector3.Zero);
        var pin = new EffectMarker(camera) { Position = new Vector3(100, 200, 300) };
        var (min, max) = pin.GetBoundingBox();
        Assert.Equal(200, min.Y, 0);
        Assert.Equal(100, (min.X + max.X) / 2, 0);
        Assert.Equal(min.Z, max.Z, 0);
        var height = max.Y - min.Y;

        camera.Position = new Vector3(0, 0, 60000);
        (min, max) = pin.GetBoundingBox();
        Assert.True(max.Y - min.Y > height);

        camera.Position = new Vector3(60000, 200, 300);
        camera.Target = pin.Position;
        (min, max) = pin.GetBoundingBox();
        Assert.Equal(min.X, max.X, 0);
        Assert.True(max.Z - min.Z > 100);

        var colors = pin.Colors;
        pin.IsSelected = true;
        Assert.NotSame(colors, pin.Colors);
        Assert.Equal(pin.VertexCount * 4, pin.Colors.Length);
    }

    private static Point Round(Point point) => new(Math.Round(point.X, 1), Math.Round(point.Y, 1));

    private static Camera Camera(Vector3 position, Vector3 target) => new()
    {
        Position = position,
        Target = target,
        Up = Vector3.UnitY,
        Mode = ProjectionMode.Perspective,
        FieldOfView = MathHelper.DegreesToRadians(45),
        AspectRatio = (float)(Viewport.Width / Viewport.Height),
        NearPlane = 10,
        FarPlane = 10_000_000
    };
}
