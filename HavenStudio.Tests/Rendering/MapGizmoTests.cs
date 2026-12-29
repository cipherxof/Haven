using Avalonia;
using Avalonia3DControl.Core.Cameras;
using HavenStudio.Editors.GcxEditing;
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
    public void Rings_can_be_grabbed_and_follow_the_pointer()
    {
        var camera = Camera(new Vector3(6000, 5000, 8000), Vector3.Zero);
        Assert.Empty(MapGizmo.Create(camera, Viewport, Vector3.Zero)!.Rings);
        var gizmo = MapGizmo.Create(camera, Viewport, Vector3.Zero, canTurn: true)!;
        Assert.Equal([MapDragAxis.TurnX, MapDragAxis.TurnY, MapDragAxis.TurnZ], gizmo.Rings.Select(ring => ring.Axis));
        foreach (var ring in gizmo.Rings)
        {
            // Arrows and other rings cross the ring, but most of it belongs to it alone.
            Assert.True(ring.Front.Concat(ring.Back).Count(point => gizmo.HitTest(point) == ring.Axis) > 40);
            Assert.True(ring.Front.Average(point => Depth(ring, point)) < ring.Back.Average(point => Depth(ring, point)));

            var start = ring.GetAngle(ring.Front[3]);
            var turn = 0.0;
            foreach (var degrees in Enumerable.Range(1, 40).Select(step => step * 10))
            {
                turn = ring.GetTurn(ring.Front[3], ring.GetArc(start, degrees * Math.PI / 180)[^1], turn);
                Assert.Equal(degrees, turn * 180 / Math.PI, 3.0);
            }
        }
        Assert.Equal(MapDragAxis.Ground, gizmo.HitTest(gizmo.Center));

        // The arc goes on where the pointer is, so its angle gives the point in the world.
        float Depth(GizmoRing ring, Point point)
        {
            var (first, second) = ring.Axis switch
            {
                MapDragAxis.TurnX => (Vector3.UnitY, Vector3.UnitZ),
                MapDragAxis.TurnY => (Vector3.UnitZ, Vector3.UnitX),
                _ => (Vector3.UnitX, Vector3.UnitY)
            };
            var angle = (float)ring.GetAngle(point);
            return (camera.Position - (first * MathF.Cos(angle) + second * MathF.Sin(angle))).Length;
        }
    }

    [Fact]
    public void A_ring_seen_from_its_side_turns_along_its_line()
    {
        var gizmo = MapGizmo.Create(Camera(new Vector3(0, 0, 9000), Vector3.Zero), Viewport, Vector3.Zero, canTurn: true)!;
        // The ring for X is seen from its side as well and would cover the arrow for Y.
        Assert.Equal([MapDragAxis.TurnY, MapDragAxis.TurnZ], gizmo.Rings.Select(ring => ring.Axis));

        var ring = gizmo.Rings[0];
        var center = gizmo.Center;
        // The front goes to the right, however far the pointer leaves the line.
        Assert.Equal(1, ring.GetTurn(center, center + new Point(76.8, 0), 0), 0.03);
        Assert.Equal(-5, ring.GetTurn(center, center + new Point(-5 * 76.8, 90), 0), 0.15);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 100, 0, 0, 100, 0)]
    [InlineData(0, 170, 0, 0, 30, 0, 0, -160, 0)]
    [InlineData(20, 30, 40, 0, 0, 90, 20, 30, 130)]
    [InlineData(0, 0, 0, 25, 0, 0, 25, 0, 0)]
    [InlineData(0, 90, 0, 0, 0, 30, 0, 90, 30)]
    public void Turning_changes_only_the_angles_it_has_to(
        float x, float y, float z, float turnX, float turnY, float turnZ, float expectedX, float expectedY, float expectedZ)
    {
        var turn = new Vector3(turnX, turnY, turnZ);
        var turned = EulerRotation.Turn(Radians(x, y, z), Vector3.Normalize(turn), MathHelper.DegreesToRadians(turn.Length));
        Assert.True((turned - Radians(expectedX, expectedY, expectedZ)).Length < 0.001f, $"{turned * 180 / MathF.PI}");
    }

    [Fact]
    public void Turning_gives_the_rotation_that_is_drawn()
    {
        var random = new Random(1);
        for (var round = 0; round < 500; round++)
        {
            // Quarter turns are where the angles are ambiguous.
            var rotation = Radians(Pick(), Pick(), Pick());
            var axis = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }[round % 3];
            var angle = MathHelper.DegreesToRadians((float)Pick());
            var model = new Avalonia3DControl.Core.Models.Model3D { Rotation = rotation };
            var expected = model.GetModelMatrix() * Matrix4.CreateFromAxisAngle(axis, angle);

            model.Rotation = EulerRotation.Turn(rotation, axis, angle);

            var actual = model.GetModelMatrix();
            foreach (var corner in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            {
                Assert.True(
                    (Vector3.TransformPosition(corner, expected) - Vector3.TransformPosition(corner, actual)).Length < 0.002f,
                    $"{rotation} around {axis} by {angle}");
            }
        }

        int Pick() => random.Next(2) == 0 ? random.Next(-4, 5) * 45 : random.Next(-180, 181);
    }

    [Fact]
    public void Pins_on_the_ground_are_in_front_of_it_when_seen_from_high_above()
    {
        var camera = Camera(new Vector3(0, 540000, 0), Vector3.Zero);
        camera.Up = -Vector3.UnitZ;
        var pin = new EffectMarker(camera) { Position = new Vector3(100000, 0, 0) };
        var tip = Vector3.TransformPosition(Vector3.Zero, pin.GetModelMatrix());

        // The depth buffer cannot tell less than 1738 units apart there.
        Assert.InRange(tip.Y, 2 * 1738, 10000);
        // It is still seen at the same place.
        Assert.Equal(100000, tip.X * 540000 / (540000 - tip.Y), 0);

        camera.Position = new Vector3(100000, 5000, 0);
        Assert.InRange(Vector3.TransformPosition(Vector3.Zero, pin.GetModelMatrix()).Y, 0, 1);
    }

    [Fact]
    public void Pin_of_an_effect_with_a_model_is_only_there_from_afar()
    {
        var camera = Camera(new Vector3(0, 0, 5000), Vector3.Zero);
        var pin = new EffectMarker(camera) { HasGameModel = true };
        Assert.InRange(pin.GetSize().Y, 0, 1);

        camera.Position = new Vector3(0, 0, 60000);
        Assert.Equal(new EffectMarker(camera).GetSize(), pin.GetSize());
    }

    [Theory]
    [InlineData(MapSign.RedTerminal)]
    [InlineData(MapSign.Base)]
    [InlineData(MapSign.Kerotan)]
    public void A_pin_with_a_sign_is_larger_and_points_to_the_same_place(MapSign sign)
    {
        var camera = Camera(new Vector3(0, 40000, 40000), Vector3.Zero);
        var plain = new EffectMarker(camera) { Position = new Vector3(5000, 0, 2000) };
        var pin = new EffectMarker(camera) { Position = plain.Position, Objective = new MapObjective(1, sign) };
        var view = camera.GetViewMatrix() * camera.GetProjectionMatrix();

        Assert.True(HeightOf(pin) > 1.2 * HeightOf(plain));
        // The corners of the picture are at the edges of the pin, whose lowest point is the tip.
        var points = ScreenPoints(pin);
        var tip = points.MaxBy(point => point.Y);
        var expected = ScreenProjection.Project(view, Viewport, plain.Position)!.Value;
        Assert.Equal(expected.X, tip.X, 1);
        Assert.Equal(expected.Y, tip.Y, 1);
        Assert.All(pin.UVs, value => Assert.InRange(value, 0, 1));
        Assert.Equal((0.5f, 1f), (pin.UVs[2], pin.UVs[3]));
        // From above, the top of a wall behind the marker is nearer than the marker. It must not cover the sign.
        var wall = plain.Position + new Vector3(0, 1500, -200);
        Assert.True(DepthOf(wall) < DepthOf(plain.Position));
        Assert.All(Points(pin), point => Assert.True(DepthOf(point) < DepthOf(wall)));

        pin.Objective = null;
        Assert.Equal(plain.GetBoundingBox(), pin.GetBoundingBox());
        Assert.False(pin.BlendEnabled);

        double HeightOf(EffectMarker marker) => ScreenPoints(marker).Max(point => point.Y) - ScreenPoints(marker).Min(point => point.Y);

        Point[] ScreenPoints(EffectMarker marker) =>
            [.. Points(marker).Select(point => ScreenProjection.Project(view, Viewport, point)!.Value)];

        static IEnumerable<Vector3> Points(EffectMarker marker) => Enumerable.Range(0, marker.VertexCount)
            .Select(vertex => new Vector3(marker.Positions[vertex * 3], marker.Positions[vertex * 3 + 1], marker.Positions[vertex * 3 + 2]))
            .Select(point => Vector3.TransformPosition(point, marker.GetModelMatrix()));

        float DepthOf(Vector3 point) => (new Vector4(point, 1) * view).W;
    }

    [Fact]
    public void A_sign_makes_way_for_the_model_only_when_that_is_near_and_in_view()
    {
        var camera = Camera(new Vector3(0, 0, 15000), Vector3.Zero);
        var pin = new EffectMarker(camera) { HasGameModel = true, Objective = new MapObjective(1, MapSign.Kerotan) };
        Assert.False(pin.IsReplacedByModel);
        Assert.True(pin.GetSize().Y > 500);
        // Another pin would be gone there. It is not seen through walls either.
        var plain = new EffectMarker(camera) { HasGameModel = true };
        Assert.True(plain.IsReplacedByModel);
        Assert.Equal(0, plain.HiddenAlpha);

        camera.Position = new Vector3(0, 0, 5000);
        Assert.True(pin.IsReplacedByModel);
        Assert.InRange(pin.GetSize().Y, 0, 1);
        Assert.InRange(pin.HiddenAlpha, 0.2f, 0.8f);
        Assert.True(pin.GetHiddenModelMatrix().Row1.Length > 500);
    }

    [Fact]
    public void A_ray_meets_only_the_visible_part_of_a_sign()
    {
        var camera = Camera(new Vector3(3000, 9000, 15000), Vector3.Zero);
        var pin = new EffectMarker(camera) { Position = new Vector3(700, 0, -400), Objective = new MapObjective(1, MapSign.Base, 3) };

        // The head is around (0, 0.43), with a radius of 0.27.
        Assert.NotNull(Find(0, 0.43f));
        Assert.NotNull(Find(0.2f, 0.55f));
        Assert.NotNull(Find(0, 0.05f));
        Assert.Null(Find(0.26f, 0.69f));
        Assert.Null(Find(0.1f, 0.05f));
        Assert.Null(Find(0, 0.8f));
        var middle = Vector3.TransformPosition(new Vector3(0, 0.43f, 0), pin.GetModelMatrix());
        Assert.Equal((middle - camera.Position).Length, Find(0, 0.43f)!.Value, 0);
        Assert.Null(pin.FindSign(camera.Position, Vector3.Normalize(camera.Position - middle)));
        pin.Objective = null;
        Assert.Null(Find(0, 0.43f));

        float? Find(float x, float y) => pin.FindSign(
            camera.Position,
            Vector3.Normalize(Vector3.TransformPosition(new Vector3(x, y, 0), pin.GetModelMatrix()) - camera.Position));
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

    private static Vector3 Radians(float x, float y, float z) => new Vector3(x, y, z) * MathF.PI / 180;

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
