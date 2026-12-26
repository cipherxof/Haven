using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>Copying things on the map and pasting them there or in another stage.</summary>
public sealed class PastingTests
{
    private const string Script =
        "main {\n    chara [07a516] [111111] -model crate -pos 100 20 300 -dir 0 16384 0 -flag 4\n" +
        "    chara [07a516] [222222] -model crate -pos 500 20 300 -refcol [222222]\n}\n";

    private const string EmptyScript = "proc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n";

    [Fact]
    public void A_paste_has_all_options_of_the_object_even_when_that_is_gone() => Run(Script, NoMarkers(), async (map, gcx, _) =>
    {
        var before = gcx.CopyDocument();
        map.SelectItems([Object(map, 100)]);
        var clip = Assert.IsType<MapClip>(map.CopySelected());

        await Pump(map.PasteAsync(clip, new Vector3(900.4f, 0, -50), "main", []));
        Assert.Equal(new Vector3(900, 0, -50), Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement.Position);
        Assert.Equal("Undo paste crate (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.Equal(100, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);

        map.DeleteSelected();
        await Pump(map.PasteAsync(clip, new Vector3(-800, 0, 0), "main", []));

        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(-800, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);
        await Pump(gcx.Text.RefreshAsync());
        var text = gcx.Text.Script.Text;
        Assert.Matches(@"(?s)\[111111\].*-pos -800\S* 0\S* 0\S*.*-dir 0\S* 16384\S* 0\S*.*-flag 4", text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"\[111111\]"));
        map.Undo();
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        map.Redo();
        map.Redo();
        Assert.Equal(text, await TextOf(gcx));
    });

    [Fact]
    public void Objects_and_markers_go_to_another_stage_and_keep_how_they_stand()
    {
        var markers = Markers(
            GeomFixtures.Marker(0xAAAAAA, 0, Vector3.Zero, GeomFixtures.Marker(0xBBBBB1, 2, new Vector3(300, 20, 700))),
            GeomFixtures.Marker(0xCCCCCC, 2, new Vector3(300, 20, -100)));
        MapClip? clip = null;
        Run(Script, markers, (map, _, collision) =>
        {
            map.SelectItems([.. Objects(map), collision.Effects[0].Children[0], collision.Effects[1]]);
            clip = map.CopySelected();
            return Task.CompletedTask;
        });
        Assert.Equal(4, clip!.Count);

        // The other stage has the same group, and another marker has the name of the second one.
        var other = Markers(
            GeomFixtures.Marker(0xAAAAAA, 0, Vector3.Zero, GeomFixtures.Marker(0xDDDDDD, 2, Vector3.Zero)),
            GeomFixtures.Marker(0xCCCCCC, 2, Vector3.Zero));
        Run(EmptyScript, other, async (map, gcx, collision) =>
        {
            var (script, geometry) = (gcx.CopyDocument(), collision.CopyDocument());

            await Pump(map.PasteAsync(clip, new Vector3(1300, 100, 300), "proc1", []));

            var objects = Objects(map).OrderBy(entity => entity.PositionX).ToArray();
            Assert.Equal(
                [new Vector3(1100, 100, 300), new Vector3(1500, 100, 300)],
                objects.Select(entity => entity.Placement.Position!.Value));
            Assert.Equal(90, objects[0].RotationY, 0.01);
            Assert.All(objects, entity => Assert.Equal("proc1", entity.Placement.Binding?.ScriptName));
            Assert.Null(objects[1].Placement.CollisionReferenceHash);
            Assert.Equal([0xDDDDDD, 0xBBBBB1], collision.Effects[0].Children.Select(marker => marker.Effect.Name));
            Assert.Equal(new Vector3(1300, 100, 700), PlaceOf(collision.Effects[0].Children[1]));
            Assert.Equal([0xAAAAAA, 0xCCCCCC, 0xCCCCCD], collision.Effects.Select(marker => marker.Effect.Name));
            Assert.Equal(new Vector3(1300, 100, -100), PlaceOf(collision.Effects[2]));
            Assert.Equal(4, Assert.IsType<MultiSelectionEntity>(map.SelectedEntity).Items.Count);
            Assert.Contains("says more", map.Notice);
            Assert.Contains("without its collision", map.Notice);
            Assert.Contains("until a script uses", map.Notice);
            var (pasted, pastedGeometry) = (gcx.CopyDocument(), collision.CopyDocument());

            map.Undo();
            Assert.Equal(script, gcx.CopyDocument());
            Assert.Equal(geometry, collision.CopyDocument());
            Assert.Null(map.SelectedEntity);
            Assert.False(map.CanUndo);
            map.Redo();
            Assert.Equal(pasted, gcx.CopyDocument());
            Assert.Equal(pastedGeometry, collision.CopyDocument());
        });
    }

    [Fact]
    public void Objects_bring_their_collision_to_another_stage()
    {
        MapClip? clip = null;
        Run(Script.Replace("-refcol [222222]", "-refcol [111111]"), NoMarkers(), (map, _, _) =>
        {
            map.SelectItems([Object(map, 500)]);
            clip = map.CopySelected();
            return Task.CompletedTask;
        });

        Run(EmptyScript, GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x333333), async (map, _, collision) =>
        {
            var before = collision.CopyDocument();

            await Pump(map.PasteAsync(clip!, new Vector3(0, 0, 0), "proc1", []));

            Assert.True(map.HasCollisionMesh(0x111111));
            Assert.Equal(0x111111u, Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement.CollisionReferenceHash);
            Assert.False(map.HasNotice, map.Notice);
            map.Undo();
            Assert.False(map.HasCollisionMesh(0x111111));
            Assert.Equal(before, collision.CopyDocument());
            Assert.False(map.CanUndo);
        });
    }

    [Fact]
    public void Without_a_place_everything_goes_where_it_was_and_snapping_uses_the_grid()
    {
        MapClip? clip = null;
        Run(Script, NoMarkers(), (map, _, _) =>
        {
            map.SelectItems([Object(map, 500)]);
            clip = map.CopySelected();
            return Task.CompletedTask;
        });
        Run(EmptyScript, NoMarkers(), async (map, _, _) =>
        {
            await Pump(map.PasteAsync(clip!, null, "main", []));
            Assert.Equal(new Vector3(500, 20, 300), Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement.Position);

            map.SnapStep = 250;
            map.IsSnapping = true;
            await Pump(map.PasteAsync(clip!, new Vector3(1130, 33, -120), "main", []));
            map.IsSnapping = false;
            Assert.Equal(new Vector3(1250, 33, 0), Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement.Position);
        });
    }

    [Fact]
    public void Lights_get_a_group_of_their_own_in_another_stage()
    {
        using var temp = new TempDirectory();
        MapClip? clip = null;
        var place = Vector3.Zero;
        Run(EmptyScript, NoMarkers(), async (map, _, _) =>
        {
            await OpenLightsAsync(map, Directory.CreateDirectory(Path.Combine(temp.Path, "a")).FullName);
            var light = Lights(map).First(light => light is { CanEditStructure: true, CanEditPosition: true });
            place = light.GetPosition()!.Value;
            map.SelectItems([light]);
            clip = map.CopySelected();
        });
        Run(EmptyScript, NoMarkers(), async (map, _, _) =>
        {
            await OpenLightsAsync(map, Directory.CreateDirectory(Path.Combine(temp.Path, "b")).FullName);
            var document = map.PrimaryLightDocument!.Document;
            var (before, groups) = (document.ToArray(), document.Groups.Count);

            await Pump(map.PasteAsync(clip!, place + new Vector3(1000, 0, 0), null, []));

            Assert.False(map.HasNotice, map.Notice);
            var pasted = Assert.IsType<LightEntity>(map.SelectedEntity);
            Assert.True((pasted.GetPosition()!.Value - place - new Vector3(1000, 0, 0)).Length < 1);
            Assert.Same(document.Groups[groups], pasted.Group);
            Assert.False(pasted.IsOutsideGroupBounds);
            map.Undo();
            Assert.Equal(before, document.ToArray());
        });
    }

    private static Vector3 PlaceOf(CollisionEffectViewModel marker) => new(marker.X, marker.Y, marker.Z);

    private static async Task<string> TextOf(GcxEditorViewModel gcx)
    {
        await Pump(gcx.Text.RefreshAsync());
        return gcx.Text.Script.Text;
    }
}
