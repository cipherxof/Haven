using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.MapFixture;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>Changing the same thing of everything that is selected.</summary>
public sealed class SharedPropertiesTests
{
    private const string ThreeCrates =
        "main {\n    chara [07a516] [111111] -model crate -pos 1 0 0\n" +
        "    chara [07a516] [111111] -model crate -pos 2 0 0\n}\n" +
        "proc 1 {\n    chara [07a516] [111111] -model crate -pos 3 0 0\n}\n";

    [Fact]
    public void Several_objects_get_another_model_in_one_step() => Run(ThreeCrates, NoMarkers(), async (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        map.SelectItems([Object(map, 1), Object(map, 2), Object(map, 3)]);
        var shared = Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Shared!;
        Assert.Equal(GameFixtures.Hash("crate"), shared.Model!.Hash);

        shared.Model = shared.Models.Single(model => model.Hash == GameFixtures.Hash("barrel"));

        Assert.False(map.HasNotice, map.Notice);
        Assert.All(gcx.Placements, placement => Assert.Equal(GameFixtures.Hash("barrel"), placement.ModelHash));
        // The scripts are two edits, and the second one starts to load before the first one is done.
        await WaitFor(() => Objects(map).All(entity => IsShown(entity, "barrel")));
        Assert.Equal(3, Objects(map).Count);
        Assert.All(Objects(map), entity => Assert.Equal(entity.PositionX, Assert.Single(entity.Models).Position.X));
        Assert.Equal(3, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);

        map.Undo();
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);
        await WaitFor(() => Objects(map).All(entity => IsShown(entity, "crate")));
        Assert.Equal(3, Objects(map).Count);
    }, ("barrel.mdn", Barrel()));

    [Fact]
    public void Lights_get_the_same_color_part_and_range() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var host = new SceneHost();
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, new CollisionEditorViewModel(host), gcx);
        await OpenLightsAsync(map, temp.Path, "n012a.lt3");
        var lights = Lights(map).Where(light => light.HasRange && light.CanEditColor).ToArray();
        var (first, other) = (lights[0], lights.First(light => light.ColorG != lights[0].ColorG));
        var (green, range) = (first.ColorG, first.RangeValue);
        map.SelectItems([first, other]);
        var shared = Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Shared!;
        Assert.False(shared.HasModel);
        Assert.Equal(string.Empty, shared.Green);

        // Leaving an empty field writes it back.
        shared.Green = shared.Green;
        shared.Range = shared.Range;
        Assert.False(map.CanUndo);
        shared.Red = "300";
        shared.Range = "1234";

        Assert.Equal(("255", string.Empty, "1234"), (shared.Red, shared.Green, shared.Range));
        Assert.Equal([(255, green, 1234f), (255, other.ColorG, 1234f)],
            new[] { first, other }.Select(light => (light.ColorR, light.ColorG, light.RangeValue)));
        Assert.True(first.Session.IsDirty);
        map.Undo();
        Assert.Equal(range, first.RangeValue);
        Assert.Equal(range == other.RangeValue ? $"{range}" : string.Empty, shared.Range);
        map.Undo();
        Assert.False(map.CanUndo);
    });
}
