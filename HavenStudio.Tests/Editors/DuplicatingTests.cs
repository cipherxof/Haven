using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>Copying what is selected, and undoing it.</summary>
public sealed class DuplicatingTests
{
    private const string TwoCrates =
        "main {\n    chara [07a516] [111111] -model crate -pos 1 2 3\n" +
        "    chara [07a516] [111111] -model crate -pos 4 5 6\n}\n";

    [Fact]
    public void Several_objects_are_copied_in_one_step_and_the_copies_are_selected() => Run(TwoCrates, NoMarkers(), async (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        map.SelectItems(Objects(map));

        await Pump(map.DuplicateSelectedAsync(new Vector3(100.4f, 0, -10)));

        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(
            [new(1, 2, 3), new(101, 2, -7), new(4, 5, 6), new(104, 5, -4)],
            gcx.Placements.Select(placement => placement.Position!.Value));
        Assert.All(Objects(map), crate => Assert.Equal(crate.PositionX, Assert.Single(crate.Models).Position.X));
        Assert.Equal([101f, 104f], SelectedObjects(map).Select(crate => crate.PositionX));
        Assert.Equal("Undo duplicate 2 items (Ctrl+Z)", map.UndoToolTip);
        var after = gcx.CopyDocument();

        map.Undo();
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.CanUndo);
        Assert.Equal([1f, 4f], SelectedObjects(map).Select(crate => crate.PositionX));
        map.Redo();
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(after, gcx.CopyDocument());
        Assert.Equal([101f, 104f], SelectedObjects(map).Select(crate => crate.PositionX));
    });

    [Fact]
    public void Without_a_distance_the_copy_lies_beside_the_original() => Run(TwoCrates, NoMarkers(), async (map, _, _) =>
    {
        var crate = Object(map, 1);
        var bounds = Assert.Single(crate.Models).GetBoundingBox();
        map.SelectItems([crate]);

        await Pump(map.DuplicateSelectedAsync());

        var copy = Assert.Single(Assert.IsType<PlacementEntity>(map.SelectedEntity).Models).GetBoundingBox();
        var apart = copy.Min - bounds.Min;
        Assert.True(
            MathF.Abs(apart.X) >= bounds.Max.X - bounds.Min.X || MathF.Abs(apart.Z) >= bounds.Max.Z - bounds.Min.Z,
            $"The copy is only {apart} away.");
        Assert.Equal(0, apart.Y);
    });

    [Fact]
    public void Rows_of_a_loop_are_copied_together() => Run(
        // The name makes the size of the script need another byte with the first copy.
        $"main {{\n    chara 5 -name \"{new string('x', 60)}\"\n    [082bc9] [542b2d] -argc 2 -repeat 2 -data crate [aaaaaa] crate [bbbbbb] -exec {{\n" +
        "        chara [07a516] [111111] -model $arg1 -eft $arg2\n    }\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 2, new Vector3(1, 0, 0)), GeomFixtures.Marker(0xBBBBBB, 2, new Vector3(2, 0, 0))),
        async (map, gcx, collision) =>
        {
            var before = gcx.CopyDocument();
            // Each object brings its marker, so the selected one must not be copied a second time.
            map.SelectItems([.. Objects(map), collision.Effects[0]]);

            await Pump(map.DuplicateSelectedAsync(new Vector3(10, 0, 0)));

            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal([1f, 11f, 2f, 12f], gcx.Placements.Select(placement => placement.Position!.Value.X));
            Assert.Equal(4, collision.Effects.Select(effect => effect.Effect.Name).Distinct().Count());
            Assert.Equal([1f, 11f, 2f, 12f], collision.Effects.Select(effect => effect.X));
            Assert.Equal([11f, 12f], SelectedObjects(map).Select(crate => crate.PositionX));
            map.Undo();
            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal(before, gcx.CopyDocument());
            Assert.Equal(2, collision.Effects.Count);
            Assert.Equal(3, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
        });

    [Fact]
    public void Objects_that_stand_on_one_marker_of_a_group_get_one_new_marker() => Run(
        "main {\n    chara [656b68] [111111] -model crate -prop_pos [aaaaaa]\n" +
        "    chara [656b68] [222222] -model crate -prop_pos [aaaaaa]\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 0, Vector3.Zero, GeomFixtures.Marker(0xBBBBBB, 2, new Vector3(1, 0, 0)))),
        async (map, gcx, collision) =>
        {
            var script = gcx.CopyDocument();
            map.SelectItems(Objects(map));

            await Pump(map.DuplicateSelectedAsync(new Vector3(10, 0, 0)));

            Assert.Equal([1f, 11f], collision.Effects.Single().Children.Select(marker => marker.X));
            Assert.Equal([1f, 1f, 11f, 11f], Objects(map).Select(crate => crate.PositionX).Order());
            Assert.Equal(script, gcx.CopyDocument());
            map.Undo();
            Assert.Single(collision.Effects.Single().Children);
            Assert.Equal(2, Objects(map).Count);
        });

    [Fact]
    public void A_marker_is_copied_into_its_group_with_a_name_of_its_own() => Run(
        "main {\n    chara 5\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 0, Vector3.Zero, GeomFixtures.Marker(0xBBBBBB, 4098, new Vector3(1, 2, 3)))),
        async (map, _, collision) =>
        {
            var group = collision.Effects.Single();
            map.EffectsVisible = true;
            map.SelectItems([group.Children[0]]);

            await Pump(map.DuplicateSelectedAsync(new Vector3(10, 0, 0)));

            Assert.False(map.HasNotice, map.Notice);
            var copy = group.Children[1];
            Assert.Same(copy, Assert.IsType<EffectEntity>(map.SelectedEntity).Effect);
            Assert.Equal((11f, 2f, 3f), (copy.X, copy.Y, copy.Z));
            Assert.Equal(4098, copy.Effect.Index);
            Assert.NotEqual(group.Children[0].Effect.Name, copy.Effect.Name);
            map.Undo();
            Assert.Single(group.Children);

            // A whole group takes its markers along, and no script knows the new group.
            map.SelectItems([group, group.Children[0]]);
            await Pump(map.DuplicateSelectedAsync(new Vector3(10, 0, 0)));
            Assert.Equal(2, collision.Effects.Count);
            Assert.Equal(11, Assert.Single(collision.Effects[1].Children).X);
            Assert.Equal(1, Assert.Single(group.Children).X);
            Assert.Contains("until a script uses it", map.Notice);
        });

    [Fact]
    public void An_effect_that_was_just_added_can_be_copied() => Run(
        "main {\n}\n",
        Markers(GeomFixtures.Marker(0xAAAAAA, 2, new Vector3(1, 0, 0))),
        async (map, _, collision) =>
        {
            map.AddEffect(new Vector3(5, 6, 7));

            await map.DuplicateSelectedAsync();

            Assert.Equal(3, collision.Effects.Count);
            Assert.Equal((6f, 7f), (collision.Effects[2].Y, collision.Effects[2].Z));
            Assert.Equal(3, collision.Effects.Select(effect => effect.Effect.Name).Distinct().Count());
        });

    [Fact]
    public void A_copied_light_shines_at_its_new_place() => Run(TwoCrates, NoMarkers(), async (map, _, _) =>
    {
        using var temp = new TempDirectory();
        await OpenLightsAsync(map, temp.Path);
        var light = Lights(map).First(light => light.CanEditPosition && !light.IsOutsideGroupBounds);
        var (group, record, session) = (light.Group!, light.Light!, light.Session);
        var before = session.Document.ToArray();
        var start = light.GetPosition()!.Value;
        map.SelectItems([light]);

        await Pump(map.DuplicateSelectedAsync(new Vector3(500_000, 0, 0)));

        Assert.False(map.HasNotice, map.Notice);
        var copy = Assert.IsType<LightEntity>(map.SelectedEntity);
        Assert.Same(group, copy.Group);
        Assert.NotSame(record, copy.Light);
        Assert.Equal(start + new Vector3(500_000, 0, 0), copy.GetPosition());
        Assert.Equal(start, Lights(map).Single(other => ReferenceEquals(other.Light, record)).GetPosition());
        // The game does not draw lights outside the bounds of their group.
        Assert.False(copy.IsOutsideGroupBounds);
        Assert.Equal(light.ColorText, copy.ColorText);
        map.Undo();
        Assert.Equal(before, session.Document.ToArray());
        Assert.False(map.CanUndo);
    });

    [Fact]
    public void Dragging_with_the_key_for_copies_leaves_the_original() => Run(TwoCrates, NoMarkers(), async (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        var crate = Object(map, 4);
        map.SelectItems([crate]);
        var control = CreateViewport(new Vector3(4, 5, 6));

        DragArrow(map, control, MapDragAxis.X, isCopyHeld: true);
        await Pump(map.DuplicateTask);

        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal((4f, 4f), (crate.PositionX, Assert.Single(crate.Models).Position.X));
        var copy = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.True(copy.PositionX > 14);
        Assert.Equal((5f, 6f), (copy.PositionY, copy.PositionZ));
        Assert.Equal("Undo duplicate crate (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());

        // The next drag moves again.
        DragArrow(map, control, MapDragAxis.X);
        Assert.Equal(2, Objects(map).Count);
    });

    private static IEnumerable<PlacementEntity> SelectedObjects(MapEditorViewModel map) =>
        Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Cast<PlacementEntity>();
}
