using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>Moving and turning in steps.</summary>
public sealed class SnappingTests : IDisposable
{
    private const string OneCrate = "main {\n    chara [07a516] [111111] -model crate -pos 7 20 33\n}\n";

    static SnappingTests() => SettingsStore.Current.IsTemporary = true;

    public void Dispose()
    {
        SettingsStore.Current.IsSnapping = false;
        SettingsStore.Current.SnapStep = 100;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_drag_ends_on_the_grid_and_ctrl_switches_that(bool isSnapping, bool isSwitched) =>
        Run(OneCrate, NoMarkers(), (map, gcx, _) =>
        {
            map.IsSnapping = isSnapping;
            map.SnapStep = 250;
            var crate = Assert.Single(Objects(map));
            map.SelectItems([crate]);
            var control = CreateViewport(new Vector3(7, 20, 33));

            DragArrow(map, control, MapDragAxis.X, isSnapSwitched: isSwitched);

            var place = Assert.Single(gcx.Placements).Position!.Value;
            Assert.NotEqual(7, place.X);
            Assert.NotEqual(0, place.X);
            Assert.Equal(0, place.X % 250);
            Assert.Equal((20f, 33f), (place.Y, place.Z));
            Assert.Equal(place, Assert.Single(crate.Models).Position);
            map.Undo();
            Assert.Equal(new Vector3(7, 20, 33), Assert.Single(gcx.Placements).Position);
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 7)]
    [InlineData(false, false, 7)]
    public void Turns_go_in_large_steps_with_the_grid(bool isSnapping, bool isSwitched, int rest) =>
        Run(OneCrate, NoMarkers(), (map, _, _) =>
        {
            map.IsSnapping = isSnapping;
            map.SelectItems([Assert.Single(Objects(map))]);
            var control = CreateViewport(new Vector3(7, 20, 33));
            var ring = map.GetGizmo(control)!.Rings.Single(ring => ring.Axis == MapDragAxis.TurnY);
            // The upper half of the ring is behind the arrows.
            var start = Enumerable.Range(0, 72).Select(step => step * Math.PI / 36)
                .First(angle => map.GetGizmo(control)!.HitTest(ring.GetArc(angle, 0)[0]) == MapDragAxis.TurnY);

            map.PointerPressed(ring.GetArc(start, 0)[0], control);
            map.PointerMoved(ring.GetArc(start, 52 * Math.PI / 180)[^1], control, isShiftHeld: false, isSwitched);

            Assert.Equal(rest, map.TurnedDegrees % 15);
            Assert.InRange(map.TurnedDegrees, 40, 60);
            map.CancelManipulation();
            return Task.CompletedTask;
        });
}
