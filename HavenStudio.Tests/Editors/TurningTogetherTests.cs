using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>Turning several selected things around their middle.</summary>
public sealed class TurningTogetherTests
{
    [Fact]
    public void Objects_and_markers_turn_around_their_middle_in_one_step() => Run(
        "main {\n    chara [07a516] [111111] -model crate -pos 0 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos 1000 0 0 -dir 0 0 16384\n" +
        "    chara [07a516] [111111] -model crate -eft [aaaaaa]\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 2, new Vector3(500, 0, 1000))),
        (map, gcx, collision) =>
        {
            var before = gcx.CopyDocument();
            var marker = collision.Effects[0];
            var crates = Objects(map).OrderBy(crate => crate.PositionX).ToArray();
            map.SelectItems(crates);
            var control = CreateViewport(new Vector3(500, 0, 500));

            var end = HoldRing(map, control, MapDragAxis.TurnY, 90);
            // The way from the middle turns from Z to X.
            Vector3[] places = [new(0, 0, 1000), new(1000, 0, 500), new(0, 0, 0)];
            AssertPlaces(places, crates.Select(crate => crate.Models[0].Position));
            AssertPlaces(places, map.MultiSelectionPositions);
            Assert.Equal(before, gcx.CopyDocument());
            map.CancelManipulation();
            AssertPlaces([new(0, 0, 0), new(500, 0, 1000), new(1000, 0, 0)], crates.Select(crate => crate.Models[0].Position));
            Assert.All(crates, crate => Assert.Equal(crate.RotationZ, crate.Models[0].Rotation.Z * 180 / MathF.PI, 0.01f));

            HoldRing(map, control, MapDragAxis.TurnY, 90);
            map.PointerReleased(end, control, isShiftHeld: true);

            Assert.False(map.HasNotice, map.Notice);
            AssertPlaces(places, crates.Select(crate => crate.Placement.Position!.Value));
            AssertPlaces(places, crates.Select(crate => crate.Models[0].Position));
            Assert.Equal(1000, marker.X, 0.01f);
            foreach (var (crate, start) in crates.Zip([Vector3.Zero, Vector3.Zero, new Vector3(0, 0, MathF.PI / 2)]))
            {
                AssertSame(
                    EulerRotation.ToMatrix(start) * Matrix3.CreateRotationY(MathF.PI / 2),
                    EulerRotation.ToMatrix(crate.Placement.Rotation!.Value));
                AssertSame(EulerRotation.ToMatrix(crate.Placement.Rotation!.Value), EulerRotation.ToMatrix(crate.Models[0].Rotation));
            }
            Assert.Equal("Undo turn 3 items (Ctrl+Z)", map.UndoToolTip);
            var after = gcx.CopyDocument();

            map.Undo();
            Assert.Equal(before, gcx.CopyDocument());
            Assert.Equal((500f, 1000f, 0f), (marker.X, marker.Z, marker.RotationY));
            Assert.False(map.CanUndo);
            map.Redo();
            Assert.Equal(after, gcx.CopyDocument());
            return Task.CompletedTask;
        });

    [Fact]
    public void Lights_turn_with_their_direction() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var host = new SceneHost();
        using var gcx = new GcxEditorViewModel(host);
        var collision = new CollisionEditorViewModel(host);
        using var map = new MapEditorViewModel(host, collision, gcx);
        await OpenLightsAsync(map, temp.Path, "n012a.lt3");
        var lights = Lights(map).Where(light => light.CanEditPosition).ToArray();
        var aimed = lights.First(light => light.CanEditDirection);
        var other = lights.First(light => !light.CanEditDirection);
        var (light, place, direction) = (aimed.Light, aimed.GetPosition()!.Value, aimed.GetDirection()!.Value);
        var start = other.GetPosition()!.Value;
        var middle = (place + start) / 2;
        map.SelectItems([aimed, other]);
        var control = CreateViewport(middle);

        var end = HoldRing(map, control, MapDragAxis.TurnY, 90);
        map.PointerReleased(end, control, isShiftHeld: true);

        Assert.False(map.HasNotice, map.Notice);
        var turned = Lights(map).Single(entity => entity.Light == light);
        var quarter = Matrix3.CreateRotationY(MathF.PI / 2);
        AssertPlaces([middle + (place - middle) * quarter], [turned.GetPosition()!.Value]);
        Assert.InRange((turned.GetDirection()!.Value.Xyz - direction.Xyz * quarter).Length, 0, 0.001f);
        Assert.Equal(direction.W, turned.GetDirection()!.Value.W);
        Assert.All(turned.Models, model => Assert.Equal(turned.GetPosition(), model.Position));
        map.Undo();
        var back = Lights(map).Single(entity => entity.Light == light);
        Assert.Equal((place, direction), (back.GetPosition()!.Value, back.GetDirection()!.Value));
        Assert.False(map.CanUndo);
    });

    private static void AssertPlaces(IEnumerable<Vector3> expected, IEnumerable<Vector3> actual)
    {
        var places = actual.ToArray();
        Assert.All(expected.Zip(places), pair =>
            Assert.True((pair.First - pair.Second).Length < 0.6f, $"{pair.Second} is not {pair.First}."));
        Assert.Equal(expected.Count(), places.Length);
    }

    private static void AssertSame(Matrix3 expected, Matrix3 actual) => Assert.InRange(
        (expected.Row0 - actual.Row0).Length + (expected.Row1 - actual.Row1).Length + (expected.Row2 - actual.Row2).Length, 0, 0.001f);
}
