using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Rendering;

public sealed class MapManipulationControllerTests
{
    [Fact]
    public void Click_requires_less_than_four_pixels_of_movement()
    {
        var host = new SceneHost();
        var controller = new MapManipulationController(host);
        controller.PointerPressed(new Avalonia.Point(10, 10), target: null);
        controller.TryUpdate(new Avalonia.Point(13, 12), host.ViewportControl, false, out _);

        Assert.True(controller.PointerReleased().IsClick);

        controller.PointerPressed(new Avalonia.Point(10, 10), target: null);
        controller.TryUpdate(new Avalonia.Point(14, 10), host.ViewportControl, false, out _);

        Assert.False(controller.PointerReleased().IsClick);
    }

    [Fact]
    public void Ground_plane_drag_preserves_entity_height()
    {
        var initial = new Vector3(10, 5, 20);

        var success = MapManipulationController.TryCalculatePlaneDrag(
            initial,
            new Vector3(0, 10, 0),
            -Vector3.UnitY,
            new Vector3(3, 10, 4),
            -Vector3.UnitY,
            Vector3.UnitY,
            out var position);

        Assert.True(success);
        Assert.Equal(new Vector3(13, 5, 24), position);
    }

    [Fact]
    public void Camera_facing_plane_drag_can_change_height()
    {
        var initial = new Vector3(10, 5, 20);

        var success = MapManipulationController.TryCalculatePlaneDrag(
            initial,
            new Vector3(0, 0, 30),
            -Vector3.UnitZ,
            new Vector3(3, 7, 30),
            -Vector3.UnitZ,
            Vector3.UnitZ,
            out var position);

        Assert.True(success);
        Assert.Equal(new Vector3(13, 12, 20), position);
    }

    [Fact]
    public void Axis_drag_changes_only_the_constrained_axis()
    {
        var initial = new Vector3(10, 5, 20);

        var success = MapManipulationController.TryCalculateAxisDrag(
            initial,
            new Vector3(2, 5, 30),
            -Vector3.UnitZ,
            new Vector3(7, 50, 30),
            -Vector3.UnitZ,
            Vector3.UnitX,
            Vector3.UnitZ,
            out var position);

        Assert.True(success);
        Assert.Equal(new Vector3(15, 5, 20), position);
    }

    [Theory]
    [InlineData(MapDragAxis.X, 200, 5, 20)]
    [InlineData(MapDragAxis.Y, 10, -100, 20)]
    [InlineData(MapDragAxis.XY, 200, -100, 20)]
    [InlineData(MapDragAxis.Ground, 200, 5, 100)]
    [InlineData(MapDragAxis.None, 200, 5, 100)]
    public void Steps_end_on_a_grid_and_leave_the_other_axes_alone(MapDragAxis handle, float x, float y, float z)
    {
        var target = new MapManipulationTarget(new object(), new Vector3(10, 5, 20), []);

        var place = MapManipulationController.Snap(target, new Vector3(151, -149, 149), handle, 100);

        Assert.Equal(new Vector3(x, y, z), place);
    }

    [Fact]
    public void Things_that_move_together_move_by_whole_steps()
    {
        var part = new MapManipulationTarget(new object(), new Vector3(3, 0, 0), []);
        var target = new MapManipulationTarget(new object(), new Vector3(10, 5, 20), [part]);

        var place = MapManipulationController.Snap(target, new Vector3(151, 5, 20), MapDragAxis.X, 100);

        Assert.Equal(new Vector3(110, 5, 20), place);
    }

    [Fact]
    public void Height_axis_drag_preserves_horizontal_position()
    {
        var initial = new Vector3(10, 5, 20);

        var success = MapManipulationController.TryCalculateAxisDrag(
            initial,
            new Vector3(0, 0, 30),
            -Vector3.UnitZ,
            new Vector3(100, 12, 30),
            -Vector3.UnitZ,
            Vector3.UnitY,
            Vector3.UnitZ,
            out var position);

        Assert.True(success);
        Assert.Equal(new Vector3(10, 17, 20), position);
    }
}
