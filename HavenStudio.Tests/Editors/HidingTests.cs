using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>Getting objects out of the way while others are worked on.</summary>
public sealed class HidingTests
{
    /// <summary>The second crate is behind the first one, seen from the camera of the tests.</summary>
    private const string TwoCrates =
        "main {\n    chara [07a516] [111111] -model crate -pos 0 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos -300 -400 -600\n}\n";

    [Fact]
    public void A_hidden_object_stays_hidden_when_its_model_is_loaded_again() => Run(TwoCrates, NoMarkers(), async (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        map.SelectItems([Object(map, 0)]);
        Assert.NotNull(map.GetGizmo(CreateViewport(Vector3.Zero)));

        map.HideSelected();

        Assert.Equal([false, true], Shown(map, 0, -300));
        Assert.Null(map.GetGizmo(CreateViewport(Vector3.Zero)));
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);

        var crate = Object(map, 0);
        crate.SelectedProjectModel = crate.ProjectModels.Single(model => model.Hash == GameFixtures.Hash("barrel"));
        await WaitFor(() => IsShown(Object(map, 0), "barrel"));
        Assert.Equal([false, true], Shown(map, 0, -300));
        Assert.False(Object(map, 0).IsVisible);

        map.ShowAllObjects();
        Assert.Equal([true, true], Shown(map, 0, -300));
    }, ("barrel.mdn", Barrel()));

    [Fact]
    public void Only_the_selection_is_shown_and_effects_stay_with_objects() => Run(
        TwoCrates, Markers(GeomFixtures.Marker(0xAAAAAA, 2, Vector3.Zero), GeomFixtures.Marker(0xBBBBBB, 2, Vector3.Zero)),
        (map, _, collision) =>
        {
            map.SelectItems([Object(map, 0)]);
            map.IsolateSelected();
            Assert.Equal([true, false], Shown(map, 0, -300));
            Assert.All(collision.Effects, effect => Assert.True(effect.IsVisible));

            map.SelectItems([collision.Effects[1]]);
            map.IsolateSelected();
            Assert.Equal([false, true], collision.Effects.Select(effect => effect.IsVisible));
            Assert.Equal([true, false], Shown(map, 0, -300));

            map.ShowAllObjects();
            Assert.Equal([true, true], Shown(map, 0, -300));
            Assert.All(collision.Effects, effect => Assert.True(effect.IsVisible));
            return Task.CompletedTask;
        });

    [Fact]
    public void The_pointer_goes_through_a_locked_object() => Run(TwoCrates, NoMarkers(), (map, _, _) =>
    {
        var control = CreateViewport(Vector3.Zero);
        var point = PointAt(control, new Vector3(0, 100, 0));
        map.SelectAt(point, control);
        Assert.Equal(0, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);

        map.ToggleLock();

        Assert.True(Object(map, 0).IsLocked);
        Assert.Null(map.GetGizmo(control));
        map.ClearSelection();
        map.SelectAt(PointAt(control, new Vector3(-300, -300, -600)), control);
        Assert.Equal(-300, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);
        map.ClearSelection();
        map.PointerPressed(new Avalonia.Point(1, 1), control, isAddHeld: true);
        map.PointerMoved(new Avalonia.Point(1199, 799), control, isShiftHeld: false);
        map.PointerReleased(new Avalonia.Point(1199, 799), control, isShiftHeld: false);
        Assert.Equal(-300, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);

        // The scene list still selects it, and one unlocked object among them locks all.
        map.SelectItems(Objects(map));
        map.ToggleLock();
        Assert.All(Objects(map), crate => Assert.True(crate.IsLocked));
        map.ToggleLock();
        Assert.All(Objects(map), crate => Assert.False(crate.IsLocked));
        return Task.CompletedTask;
    });

    private static IEnumerable<bool> Shown(MapEditorViewModel map, params float[] places) =>
        places.Select(x => Assert.Single(Object(map, x).Models).Visible);
}
