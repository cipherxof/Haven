using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Objects with a part of the static collision.</summary>
public sealed class ObjectShapeEditingTests
{
    private const string Script =
        "main {\n    chara [07a516] [111111] -model crate -pos 100 0 300\n" +
        "    chara [07a516] [222222] -model crate -pos 4000 0 300\n}\n";

    private const string NoCollision = "It has no collision mesh, and the stage has no collision around it.";

    private static readonly Endianness Order = EndianBinaryReader.DefaultEndianness;

    [Fact]
    public void An_object_gets_a_shape_and_undo_takes_it_back() => Run(Script, Ground(), (map, _, collision) =>
    {
        var before = Save(collision);
        var crate = Object(map, 100);
        Assert.Equal([ObjectShapeKind.None, ObjectShapeKind.Box], crate.Shape!.Options.Select(option => option.Kind));
        Assert.Equal(NoCollision, crate.Shape.Message);
        var blocks = collision.Blocks.Count;

        crate.Shape.Selected = crate.Shape.Options.Single(option => option.Kind == ObjectShapeKind.Box);

        Assert.Equal(ObjectShapeKind.Box, map.GetShapeKind(crate));
        Assert.Contains("players and bullets", crate.Shape.Message);
        Assert.Contains("stage.geom", map.UnsavedDocuments);
        Assert.True(collision.Blocks.Count > blocks);
        Assert.Equal(collision.GeomFile!.GeomBlocks, collision.Blocks.Select(block => block.Block));
        Assert.All(collision.Blocks.Where(block => collision.GeomFile.ShapeBlocks.ContainsKey(block.Block)),
            block => Assert.True(collision.HasBlockMesh(block)));
        var after = Save(collision);
        Assert.Equal((100, 300), Middle(collision));

        map.Undo();
        Assert.Equal(before, Save(collision));
        Assert.Equal(ObjectShapeKind.None, map.GetShapeKind(crate));
        map.Redo();
        Assert.Equal(after, Save(collision));
        crate.Shape.Selected = crate.Shape.Options[0];
        Assert.Equal(before, Save(collision));
        return Task.CompletedTask;
    });

    [Fact]
    public void A_list_that_loses_its_selection_while_it_is_refreshed_changes_nothing() => Run(Script, Ground(), (map, _, _) =>
    {
        var crate = Object(map, 100);
        map.SelectItems([crate]);
        var shape = crate.Shape!;
        var none = shape.Options[0];
        // This is what a list in the window does when it gets other items.
        shape.PropertyChanged += (_, _) => shape.Selected = none;

        shape.Selected = shape.Options.Single(option => option.Kind == ObjectShapeKind.Box);

        Assert.Equal(ObjectShapeKind.Box, map.GetShapeKind(crate));
        Assert.Equal(ObjectShapeKind.Box, shape.Selected?.Kind);
        map.Undo();
        Assert.False(map.CanUndo);
        return Task.CompletedTask;
    });

    [Fact]
    public void The_shape_moves_and_turns_with_its_object_in_one_step() => Run(Script, Ground(), (map, _, collision) =>
    {
        var crate = Object(map, 100);
        Assert.True(map.SetShape(crate, ObjectShapeKind.Box));
        var before = Save(collision);

        crate.PositionX = 2500;
        Assert.Equal((2500, 300), Middle(collision));
        crate.RotationY = 90;
        // The model is flat, and now it is seen from the side.
        Assert.All(Shape(collision).SelectMany(polygon => polygon.Corners), corner => Assert.Equal(2500, corner.X, 0.1));

        Assert.Equal(ObjectShapeKind.Box, map.GetShapeKind(crate));
        map.Undo();
        Assert.Equal((2500, 300), Middle(collision));
        map.Undo();
        Assert.Equal(before, Save(collision));
        map.Redo();
        Assert.Equal((2500, 300), Middle(collision));
        return Task.CompletedTask;
    });

    [Fact]
    public void Copies_have_the_shape_and_deleting_takes_it_along() => Run(Script, Ground(), async (map, _, collision) =>
    {
        var before = Save(collision);
        map.SetShape(Object(map, 100), ObjectShapeKind.Box);
        var one = Save(collision);
        map.SelectItems([Object(map, 100)]);

        await Pump(map.DuplicateSelectedAsync(new Vector3(0, 0, 2000)));
        var copy = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.Equal(ObjectShapeKind.Box, map.GetShapeKind(copy));
        Assert.Equal((100, 1300), Middle(collision));
        map.Undo();
        Assert.Equal(one, Save(collision));

        map.SelectItems([Object(map, 100)]);
        var clip = map.CopySelected()!;
        map.DeleteSelected();
        Assert.Equal(before, Save(collision));
        await Pump(map.PasteAsync(clip, new Vector3(-3000, 0, 700), "main", []));
        Assert.Equal((-3000, 700), Middle(collision));
        map.Undo();
        map.Undo();
        Assert.Equal(one, Save(collision));
    });

    [Fact]
    public void Two_copies_at_the_same_place_both_keep_their_shape() => Run(Script, Ground(), async (map, _, collision) =>
    {
        map.SetShape(Object(map, 100), ObjectShapeKind.Box);
        map.SelectItems([Object(map, 100)]);

        await Pump(map.DuplicateSelectedAsync(Vector3.Zero));

        var names = collision.GeomFile!.ShapeBlocks.Values.Select(part => part.Name).Distinct();
        Assert.Equal(2, names.Count());
        map.DeleteSelected();
        Assert.Single(names);
        Assert.Equal((100, 300), Middle(collision));
    });

    [Fact]
    public void The_shape_is_found_again_when_the_stage_is_opened()
    {
        byte[] geometry = [];
        Run(Script, Ground(), (map, _, collision) =>
        {
            var crate = Object(map, 4000);
            map.SetShape(crate, ObjectShapeKind.Box);
            crate.RotationY = 30;
            geometry = Save(collision);
            return Task.CompletedTask;
        });

        Run(Script.Replace("-pos 4000 0 300", "-pos 4000 0 300 -dir 0 5461 0"), geometry, (map, _, collision) =>
        {
            var crate = Object(map, 4000);
            Assert.Equal(ObjectShapeKind.Box, map.GetShapeKind(crate));
            Assert.Equal(ObjectShapeKind.None, map.GetShapeKind(Object(map, 100)));
            Assert.Equal(geometry, Save(collision));

            crate.PositionZ = -2000;
            Assert.Equal((4000, -2000), Middle(collision));
            map.Undo();
            Assert.Equal(geometry, Save(collision));
            map.SelectItems([crate]);
            map.DeleteSelected();
            Assert.Empty(collision.GeomFile!.ShapeBlocks);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void An_edited_shape_stays_edited_when_the_object_moves() => Run(Script, Ground(), (map, _, collision) =>
    {
        var crate = Object(map, 100);
        map.SetShape(crate, ObjectShapeKind.Box);
        foreach (var record in collision.GeomFile!.ShapeBlocks.Keys.SelectMany(block => collision.GeomFile.BlockFaceData[block]))
        {
            record.Attribute |= GeoCollisionAttributes.Water;
        }
        Assert.Equal(ObjectShapeKind.Other, map.GetShapeKind(crate));

        crate.PositionX = 3000;

        Assert.Equal((3000, 300), Middle(collision));
        Assert.All(Shape(collision), polygon => Assert.NotEqual(0ul, polygon.Attribute & GeoCollisionAttributes.Water));
        return Task.CompletedTask;
    });

    [Fact]
    public void A_new_object_comes_with_the_shape_of_the_game() => Run(Script, Ground(), async (map, _, collision) =>
    {
        var before = Save(collision);
        var shape = ShapeMaker.MakeBox(new ObjectSpace(new Vector3(-400, 0, -200), new Vector3(400, 900, 200), StopsBullets: true));
        map.SetGameShapes(new Dictionary<uint, GameShape> { [GameFixtures.Hash("crate")] = new(shape, 7) });

        Assert.True(await Pump(map.PlaceModelAsync(
            GameFixtures.Hash("crate"), "crate", new Vector3(-2000, 0, 0), "main",
            shape: map.FindGameShape(GameFixtures.Hash("crate")))));

        var crate = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.Equal("As in the game (7 objects)", crate.Shape!.Selected?.DisplayName);
        Assert.Equal((-2000, 0), Middle(collision));
        var after = Save(collision);
        map.Undo();
        Assert.Equal(before, Save(collision));
        map.Redo();
        Assert.Equal(after, Save(collision));
    });

    [Fact]
    public void Collision_that_was_there_before_is_reported_and_not_attached() => Run(Script, WithWalls(), (map, _, _) =>
    {
        var crate = Object(map, 100);

        Assert.Equal(ObjectShapeKind.None, map.GetShapeKind(crate));
        Assert.Contains("already", crate.Shape!.Message);
        Assert.Equal(NoCollision, Object(map, 4000).Shape!.Message);
        return Task.CompletedTask;
    });

    [Fact]
    public void Walls_on_two_sides_of_an_object_are_not_a_shape() => Run(Script, WithWalls(sides: 2), (map, _, _) =>
    {
        Assert.Equal(NoCollision, Object(map, 100).Shape!.Message);
        return Task.CompletedTask;
    });

    private static byte[] Ground() => GeomFixtures.BuildWithGround(Order, 0x111111);

    /// <summary>Walls of a building, which only stop players here. High enough that they are in the way.</summary>
    private static byte[] WithWalls(int sides = 4)
    {
        var geometry = GeomFixtures.Load(Ground(), Order);
        var walls = new GeoShape(ShapeMaker
            .MakeBox(new ObjectSpace(new Vector3(-100, 0, -100), new Vector3(100, 900, 100), StopsBullets: true))
            .Polygons.Where(polygon => polygon.Normal.Y < 0.5f).Take(sides).ToArray());
        GeomMeshExchange.ChangeShapes(
            geometry, [], [GeomMeshExchange.CompileShape(geometry, walls.Place(Matrix3.Identity, new Vector3(100, 0, 300)), 0x123456)]);
        return GeomFixtures.Save(geometry, Order);
    }

    private static byte[] Save(CollisionEditorViewModel collision) => GeomFixtures.Save(collision.GeomFile!, Order);

    /// <summary>What was added to the collision for objects.</summary>
    private static GeoShapePolygon[] Shape(CollisionEditorViewModel collision) => GeomMeshExchange
        .FindShapes(collision.GeomFile!, collision.GeomFile!.ShapeBlocks.Values.Select(part => part.Name).ToHashSet())
        .SelectMany(found => found.Shape.Polygons)
        .ToArray();

    private static (int X, int Z) Middle(CollisionEditorViewModel collision)
    {
        var corners = Shape(collision).SelectMany(polygon => polygon.Corners).ToArray();
        var middle = (corners.Aggregate(Vector3.ComponentMin) + corners.Aggregate(Vector3.ComponentMax)) / 2;
        return ((int)MathF.Round(middle.X), (int)MathF.Round(middle.Z));
    }

    private static PlacementEntity Object(MapEditorViewModel map, float x) => map.Outline
        .Single(group => group.Layer == OutlineLayer.Placements).Children
        .Cast<PlacementEntity>()
        .First(entity => entity.PositionX == x);
}
