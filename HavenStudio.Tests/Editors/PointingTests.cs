using HavenStudio.Editors;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>What a right click is about, and selecting everything of one model.</summary>
public sealed class PointingTests
{
    private const string Script =
        "main {\n    chara [07a516] [111111] -model crate -pos 0 0 0\n" +
        "    chara [07a516] [111111] -model barrel -pos 900 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos -900 0 0\n}\n";

    [Fact]
    public void A_right_click_selects_only_what_is_not_selected_yet() => Run(Script, NoMarkers(), (map, _, _) =>
    {
        var control = CreateViewport(Vector3.Zero);
        var first = PointAt(control, new Vector3(0, 100, 0));
        Assert.True(map.PointAt(first, control));
        Assert.Equal(0, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);

        map.SelectItems([Object(map, 0), Object(map, 900)]);
        Assert.True(map.PointAt(first, control));
        Assert.Equal(2, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);

        Assert.True(map.PointAt(PointAt(control, new Vector3(-900, 100, 0)), control));
        Assert.Equal(-900, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);

        // Beside everything, the selection stays.
        Assert.False(map.PointAt(new Avalonia.Point(2, 2), control));
        Assert.Equal(-900, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);
        return Task.CompletedTask;
    }, ("barrel.mdn", Barrel()));

    [Fact]
    public void All_objects_of_a_model_are_replaced_together() => Run(Script, NoMarkers(), async (map, gcx, _) =>
    {
        map.SelectItems([Object(map, 0)]);
        Assert.True(map.CanSelectSameModel);

        map.SelectSameModel();

        var all = Assert.IsType<MultiSelectionEntity>(map.SelectedEntity);
        Assert.Equal([-900, 0], all.Items.Cast<PlacementEntity>().Select(crate => crate.PositionX));
        all.Shared!.Model = all.Shared.Models.Single(model => model.Hash == GameFixtures.Hash("barrel"));
        Assert.All(gcx.Placements, placement => Assert.Equal(GameFixtures.Hash("barrel"), placement.ModelHash));
        await WaitFor(() => IsShown(Object(map, 0), "barrel") && IsShown(Object(map, -900), "barrel"));
        map.Undo();
        Assert.Equal(2, gcx.Placements.Count(placement => placement.ModelHash == GameFixtures.Hash("crate")));
    }, ("barrel.mdn", Barrel()));
}
