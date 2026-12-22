using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Adding models from the prefab tray to the script of a stage.</summary>
public sealed class PlacingTests
{
    [Fact]
    public void A_placed_model_is_selected_and_can_be_moved_and_undone() => Run(async (map, gcx) =>
    {
        var before = gcx.CopyDocument();
        Assert.True(await Pump(map.PlaceModelAsync(
            GameFixtures.Hash("crate"), "crate", new Vector3(100.4f, 20, -300), "proc1")));

        var placed = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.Equal(new Vector3(100, 20, -300), placed.Placement.Position);
        Assert.Equal("proc1", placed.Placement.Binding?.ScriptName);
        await Pump(gcx.Text.RefreshAsync());
        var text = gcx.Text.Script.Text;
        var offset = Assert.IsType<int>(map.FindLastPlaced(text));
        Assert.Contains("NewPutObject", text[offset..].Split('\n')[0]);
        Assert.Equal(offset, map.FindLastPlaced(text.Replace("[6a92eb]", "crate")));
        Assert.Equal(offset, map.FindLastPlaced(text.Replace("[6a92eb]", "[6A92EB/Crate]")));
        Assert.Null(map.FindLastPlaced(text.Replace("[6a92eb]", "barrel")));

        placed.PositionX += 50;
        Assert.Equal("Undo move placement (Ctrl+Z)", map.UndoToolTip);
        await Pump(gcx.Text.RefreshAsync());
        Assert.NotNull(map.FindLastPlaced(gcx.Text.Script.Text));
        map.Undo();
        Assert.Equal("Undo place crate (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.HasNotice, map.Notice);
    });

    [Fact]
    public void Adding_an_object_keeps_the_others_and_what_can_be_undone() => Run(async (map, gcx) =>
    {
        async Task<PlacementEntity> Place(float x)
        {
            Assert.True(await Pump(map.PlaceModelAsync(GameFixtures.Hash("crate"), "crate", new Vector3(x, 0, 0), "proc1")));
            return Assert.IsType<PlacementEntity>(map.SelectedEntity);
        }
        var empty = gcx.CopyDocument();
        var first = await Place(100);
        var model = Assert.Single(first.Models);
        first.PositionX = 150;
        var second = await Place(200);
        await Pump(map.DuplicatePlacementAsync(first));
        var copy = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.False(map.HasNotice, map.Notice);
        var full = gcx.CopyDocument();

        Assert.NotSame(first.Placement, copy.Placement);
        Assert.Equal([first.Placement, copy.Placement, second.Placement], gcx.Placements);
        Assert.Same(model, Assert.Single(first.Models));
        Assert.Equal(new Vector3(150, 0, 0), copy.Placement.Position);
        // Every object still knows its own command.
        copy.PositionX = 160;
        second.PositionX = 210;
        await Pump(gcx.Text.RefreshAsync());
        Assert.Matches(@"(?s)-pos 150:.*-pos 160:.*-pos 210:", gcx.Text.Script.Text);
        map.Undo();
        map.Undo();
        Assert.Equal(full, gcx.CopyDocument());

        Assert.Equal("Undo duplicate crate (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.Equal([first.Placement, second.Placement], gcx.Placements);
        for (var step = 0; step < 3; step++)
        {
            map.Undo();
        }
        Assert.Empty(gcx.Placements);
        Assert.False(map.CanUndo);
        Assert.Equal(empty, gcx.CopyDocument());

        for (var step = 0; step < 4; step++)
        {
            map.Redo();
        }
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(full, gcx.CopyDocument());
        Assert.Equal([first.Placement, copy.Placement, second.Placement], gcx.Placements);
        Assert.Same(copy.Placement, Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement);
    });

    [Fact]
    public void Copies_at_the_same_place_keep_their_own_rotation() => Run(async (map, gcx) =>
    {
        await Pump(map.PlaceModelAsync(GameFixtures.Hash("crate"), "crate", Vector3.One, "proc1"));
        var first = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        await Pump(map.DuplicatePlacementAsync(first));
        var turned = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        turned.RotationY = 90;

        await Pump(map.DuplicatePlacementAsync(first));

        var copy = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.Equal([first.Placement, copy.Placement, turned.Placement], gcx.Placements);
        Assert.Equal(0, copy.RotationY);
        Assert.Equal(90, turned.RotationY);
    });

    [Fact]
    public void A_copy_is_selected_when_the_size_of_the_script_needs_another_byte() => MapFixture.Run(
        $"proc 1 {{\n    chara [07a516] [111111] -model crate -pos 1 2 3 -name \"{new string('x', 160)}\"\n}}\nmain {{\n    @proc1\n}}\n",
        GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111),
        async (map, gcx, _) =>
    {
        var original = Assert.Single(gcx.Placements);
        var offset = original.Binding!.Site.CommandOffset;

        await Pump(map.DuplicatePlacementAsync(Objects(map).Single()));

        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(offset + 1, original.Binding.Site.CommandOffset);
        Assert.Same(gcx.Placements[1], Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement);
    });

    [Fact]
    public void Undoing_a_copy_takes_its_marker_away() => MapFixture.Run(
        "proc 1 {\n    chara [07a516] [111111] -model crate -eft [00aaaa]\n}\nmain {\n    @proc1\n}\n",
        GeomFixtures.BuildWithMarkers(
            EndianBinaryReader.DefaultEndianness, GeomFixtures.Marker(0xAAAA, 4098, new Vector3(10, 20, 30))),
        async (map, gcx, collision) =>
    {
        var before = gcx.CopyDocument();
        var original = Assert.Single(gcx.Placements);
        await Pump(map.DuplicatePlacementAsync(Objects(map).Single()));
        Assert.False(map.HasNotice, map.Notice);
        var after = gcx.CopyDocument();
        Assert.Equal(2, collision.Effects.Count);

        map.Undo();
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(before, gcx.CopyDocument());
        Assert.Same(original, Assert.Single(gcx.Placements));
        Assert.Single(collision.Effects);

        map.Redo();
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(after, gcx.CopyDocument());
        Assert.Equal(2, collision.Effects.Count);
        Assert.Same(collision.Effects[1].Effect, gcx.Placements[1].SourceEffect);
    });

    [Theory]
    [InlineData("chara [656b68] [111111] -model crate -prop_pos [aaaaaa]", "")]
    // Two commands at the same markers, as for a locker and its door.
    [InlineData("chara [656b68] [111111] -model crate -prop_pos [aaaaaa]\n    chara [656b68] [222222] -model crate -prop_pos [aaaaaa]",
        "2 objects were added, because the map data places them together.")]
    // A loop that uses one value for the model and for the markers.
    [InlineData("[082bc9] [542b2d] -argc 1 -repeat 1 -data crate -exec {\n        chara [656b68] [111111] -model $arg1 -prop_pos $arg1\n    }", "")]
    public void Copying_one_of_several_objects_of_a_command_copies_only_its_marker(string command, string notice) => MapFixture.Run(
        $"main {{\n    {command}\n}}\n",
        GeomFixtures.BuildWithMarkers(EndianBinaryReader.DefaultEndianness, GeomFixtures.Marker(
            command.Contains("$arg1") ? GameFixtures.Hash("crate") : 0xAAAAAA, 0, Vector3.Zero,
            GeomFixtures.Marker(0xBBBBB1, 2, new Vector3(1, 0, 0)),
            GeomFixtures.Marker(0xBBBBB2, 2, new Vector3(2, 0, 0)))),
        async (map, gcx, collision) =>
    {
        var script = gcx.CopyDocument();
        var markers = collision.Effects.Single().Children;
        var before = gcx.Placements.ToArray();
        var perMarker = before.Length / 2;
        var first = Objects(map).First(entity => entity.PositionX == 1);
        Assert.True(first.CanDuplicate);

        await Pump(map.DuplicatePlacementAsync(first));

        Assert.Equal(notice, map.Notice);
        Assert.Equal(script, gcx.CopyDocument());
        Assert.Equal(3, markers.Count);
        Assert.Equal(before.Length + perMarker, Objects(map).Count());
        Assert.All(gcx.Placements, placement => Assert.Equal(GameFixtures.Hash("crate"), placement.ModelHash));
        var copy = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.Same(markers[1].Effect, copy.Placement.SourceEffect);
        copy.PositionX = 7;
        Assert.Equal(7, markers[1].X);
        Assert.Equal(1, first.PositionX);
        map.Undo();

        map.DismissNotice();
        Assert.Equal("Undo duplicate crate (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.Equal(2, markers.Count);
        Assert.Equal(before, gcx.Placements);
        Assert.Equal(before.Length, Objects(map).Count());
        Assert.Null(map.SelectedEntity);
        map.Redo();
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal(3, markers.Count);
        Assert.Equal(before.Length + perMarker, Objects(map).Count());
        Assert.Same(copy.Placement, Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement);
    });

    [Fact]
    public void Undo_does_not_overwrite_a_script_that_was_edited_since() => Run(async (map, gcx) =>
    {
        await Pump(map.PlaceModelAsync(GameFixtures.Hash("crate"), "crate", Vector3.Zero, "proc1"));
        await Pump(gcx.Text.RefreshAsync());
        gcx.Text.Script.Insert(0, "// changed\n");
        var edited = gcx.CopyDocument();

        map.Undo();

        Assert.Equal(edited, gcx.CopyDocument());
        Assert.Contains("changed in the meantime", map.Notice);
    });

    [Fact]
    public void Text_that_is_still_being_edited_is_kept_when_a_model_is_placed() => Run(async (map, gcx) =>
    {
        await Pump(gcx.Text.RefreshAsync());
        var text = gcx.Text.Script;
        text.Replace(text.Text.IndexOf("chara 1", StringComparison.Ordinal), 7, "chara 7");
        Assert.True(gcx.Text.HasPendingEdits);

        Assert.True(await Pump(map.PlaceModelAsync(GameFixtures.Hash("crate"), "crate", Vector3.Zero, "main")));
        await Pump(gcx.Text.RefreshAsync());
        Assert.False(gcx.Text.IsConflict);
        Assert.Contains("chara 7", gcx.Text.Script.Text);
        Assert.Contains("NewPutObject", gcx.Text.Script.Text);

        text.Insert(text.TextLength, "nonsense {");
        Assert.False(await Pump(map.PlaceModelAsync(GameFixtures.Hash("crate"), "crate", Vector3.Zero, "main")));
        Assert.Contains("error", map.Notice);
    });

    [Fact]
    public void A_missing_collision_mesh_is_added_with_the_model_and_removed_by_undo() => Run(async (map, gcx, collision) =>
    {
        const uint hash = 0x333333;
        var endianness = EndianBinaryReader.DefaultEndianness;
        var geometry = collision.GeomFile!;
        var before = GeomFixtures.Save(geometry, endianness);
        var blocks = collision.Blocks.Count;
        Assert.False(map.HasCollisionMesh(hash));
        using var source = new MemoryStream(GeomFixtures.Build(endianness, hash));
        var mesh = GeomFile.ReadReferenceMesh(source, endianness, hash)!;
        map.SetCollisionMeshNames(new Dictionary<uint, string> { [hash] = "crate" });

        Assert.True(await Pump(map.PlaceModelAsync(
            GameFixtures.Hash("crate"), "crate", Vector3.Zero, "proc1", new PlacedCollision(hash, mesh))));

        var placed = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.Equal(hash, placed.Placement.CollisionReferenceHash);
        Assert.Equal("crate  (0x333333)", placed.SelectedGeoReference?.DisplayName);
        Assert.True(map.HasCollisionMesh(hash));
        Assert.Contains("stage.geom", map.UnsavedDocuments);
        Assert.Equal(blocks + 2, collision.Blocks.Count);
        Assert.Equal(geometry.GeomBlocks, collision.Blocks.Select(block => block.Block));
        Assert.Equal(Enumerable.Range(0, blocks + 2), collision.Blocks.Select(block => block.Index));
        Assert.All(collision.Blocks.Where(block => mesh.Blocks.Contains(block.Block)), block => Assert.True(collision.HasBlockMesh(block)));

        map.Undo();
        Assert.False(map.HasNotice, map.Notice);
        Assert.False(map.HasCollisionMesh(hash));
        Assert.Equal(blocks, collision.Blocks.Count);
        Assert.Equal(before, GeomFixtures.Save(geometry, endianness));
    });

    [Fact]
    public void A_collision_mesh_that_was_there_before_stays_when_the_object_is_undone() => Run(async (map, _) =>
    {
        const uint hash = 0x333333;
        using var source = new MemoryStream(GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, hash));
        map.AddCollisionMesh(GeomFile.ReadReferenceMesh(source, EndianBinaryReader.DefaultEndianness, hash)!, "crate");
        Assert.Equal("Undo add collision of crate (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.False(map.HasCollisionMesh(hash));
        map.Redo();
        Assert.True(map.HasCollisionMesh(hash));

        Assert.True(await Pump(map.PlaceModelAsync(
            GameFixtures.Hash("crate"), "crate", Vector3.One, "proc1", new PlacedCollision(hash))));
        Assert.Equal(hash, Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement.CollisionReferenceHash);
        map.Undo();

        Assert.False(map.HasNotice, map.Notice);
        Assert.True(map.HasCollisionMesh(hash));
    });

    private static IEnumerable<PlacementEntity> Objects(MapEditorViewModel map) =>
        map.Outline.Single(group => group.Layer == OutlineLayer.Placements).Children.Cast<PlacementEntity>();

    private static void Run(Func<MapEditorViewModel, GcxEditorViewModel, Task> test) =>
        Run((map, gcx, _) => test(map, gcx));

    private static void Run(Func<MapEditorViewModel, GcxEditorViewModel, CollisionEditorViewModel, Task> test) => MapFixture.Run(
        "proc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n",
        GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111, 0x222222),
        test);
}
