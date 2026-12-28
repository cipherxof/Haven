using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Formats;

/// <summary>Shapes of single objects in the static collision.</summary>
public sealed class GeoShapeTests
{
    private const ulong Wall = GeoCollisionAttributes.Player | GeoCollisionAttributes.Enemy;

    [Theory]
    [InlineData(Endianness.Big)]
    [InlineData(Endianness.Little)]
    public void A_shape_is_added_found_after_opening_again_and_removed_without_a_trace(Endianness endianness)
    {
        var geometry = GeomFixtures.Load(GeomFixtures.BuildWithGround(endianness, 0x111111), endianness);
        var before = GeomFixtures.Save(geometry, endianness);
        // It stands where four cells meet.
        var cell = geometry.GeomGroups[0];
        var shape = Box().Place(
            Matrix3.CreateRotationY(0.3f),
            new Vector3(cell.BaseX + cell.DivX, 0, cell.BaseZ + cell.DivZ));

        var blocks = GeomMeshExchange.CompileShape(geometry, shape, 0xABCDEF);
        Assert.Equal(before, GeomFixtures.Save(geometry, endianness));
        GeomMeshExchange.ChangeShapes(geometry, [], [blocks]);

        Assert.Equal(4, blocks.Parts.Count);
        var data = GeomFixtures.Save(geometry, endianness);
        var reloaded = GeomFixtures.Load(data, endianness);
        Assert.True(GeoStructureValidator.Validate(reloaded).IsValid);
        Assert.Empty(GeomMeshExchange.FindShapes(reloaded, new HashSet<uint> { 0xABCDEE }));
        var (found, parts) = Assert.Single(GeomMeshExchange.FindShapes(reloaded, new HashSet<uint> { 0xABCDEF }));
        Assert.True(found.IsSame(shape));
        Assert.Equal(shape.Polygons.Select(polygon => polygon.Surface).Distinct(), found.Polygons.Select(polygon => polygon.Surface).Distinct());
        // Only the ground is left when the shape is not counted.
        Assert.All(GeomMeshExchange.ReadStaticPolygons(reloaded), polygon => Assert.Equal(0, polygon.Middle.Y, 0.01));
        Assert.Equal(data, GeomFixtures.Save(reloaded, endianness));

        GeomMeshExchange.ChangeShapes(geometry, [blocks], []);
        Assert.Equal(before, GeomFixtures.Save(geometry, endianness));
        GeomMeshExchange.ChangeShapes(reloaded, [parts], []);
        Assert.Equal(geometry.GeomBlocks.Count, reloaded.GeomBlocks.Count);
        Assert.True(GeoStructureValidator.Validate(GeomFixtures.Load(GeomFixtures.Save(reloaded, endianness), endianness)).IsValid);
    }

    [Fact]
    public void The_order_in_which_shapes_were_added_does_not_change_the_file()
    {
        var geometry = GeomFixtures.Load(GeomFixtures.BuildWithGround(Endianness.Big), Endianness.Big);
        var before = GeomFixtures.Save(geometry, Endianness.Big);
        // Each has a surface that the ground does not have.
        string[] materials = ["TIN_A CRED", "SNOW_A CGLD", "ICED_A CBLU", "WATE_A CDOL"];
        var shapes = materials
            .Select((material, index) => GeomMeshExchange.CompileShape(
                geometry,
                Box(GeoSurface.Parse("attr " + material)).Place(Matrix3.Identity, new Vector3(index * 3000 - 5000, 0, 0)),
                0x100 + (uint)index))
            .ToArray();
        foreach (var shape in shapes)
        {
            GeomMeshExchange.ChangeShapes(geometry, [], [shape]);
        }
        var all = GeomFixtures.Save(geometry, Endianness.Big);

        GeomMeshExchange.ChangeShapes(geometry, [shapes[0], shapes[2]], []);
        Assert.Equal(
            [GeoSurface.Parse("attr " + materials[1]), GeoSurface.Parse("attr " + materials[3])],
            GeomMeshExchange.FindShapes(
                    GeomFixtures.Load(GeomFixtures.Save(geometry, Endianness.Big), Endianness.Big),
                    shapes.Select(shape => shape.Name).ToHashSet())
                .OrderBy(found => found.Blocks.Name)
                .Select(found => found.Shape.Polygons.Select(polygon => polygon.Surface).Distinct().Single()));
        GeomMeshExchange.ChangeShapes(geometry, [], [shapes[2]]);
        GeomMeshExchange.ChangeShapes(geometry, [], [shapes[0]]);

        Assert.Equal(all, GeomFixtures.Save(geometry, Endianness.Big));
        GeomMeshExchange.ChangeShapes(geometry, shapes, []);
        Assert.Equal(before, GeomFixtures.Save(geometry, Endianness.Big));
    }

    [Fact]
    public void A_group_with_all_the_surfaces_it_can_have_still_takes_a_shape()
    {
        var geometry = GeomFixtures.Load(GeomFixtures.BuildWithGround(Endianness.Big), Endianness.Big);
        foreach (var name in GeoSurface.MaterialNames.Take(GeoSurface.MaximumPerList))
        {
            var shape = Box(GeoSurface.Parse($"attr {name}"));
            GeomMeshExchange.ChangeShapes(geometry, [], [GeomMeshExchange.CompileShape(geometry, shape, GameFixtures.Hash(name))]);
        }

        var reloaded = GeomFixtures.Load(GeomFixtures.Save(geometry, Endianness.Big), Endianness.Big);

        Assert.True(GeoStructureValidator.Validate(reloaded).IsValid);
        // The end marker comes on top.
        Assert.Equal(GeoSurface.MaximumPerList + 1, Assert.Single(reloaded.GroupMaterialData.Values).Materials.Count);
    }

    [Fact]
    public void A_shape_that_does_not_fit_changes_nothing()
    {
        var geometry = GeomFixtures.Load(GeomFixtures.BuildWithGround(Endianness.Big), Endianness.Big);
        var group = geometry.GeomGroups[0];
        var cell = GeoRadixBuilder.GetCellNumber(group, (1, 0, 1));
        var middle = new Vector3(group.BaseX + group.DivX * 1.5f, 0, group.BaseZ + group.DivZ * 1.5f);
        var radix = geometry.GroupRadixData[group][cell];
        // The cell gets a block of another kind behind the ground, whose distance from the first one is stored in a byte.
        var other = new GeoBlock { Flag = 0x21, FaceOffset = 9999 };
        GeoRadixBuilder.InsertBlock(geometry, group, cell, other, _ => true, 0);
        geometry.GeomBlocks.Insert(geometry.GeomGroupBlocks[group].IndexOf(other), other);
        geometry.BlockFaceData.Add(other, []);
        Assert.NotEqual(radix.Types, geometry.GroupRadixData[group][cell].Types);
        var shapes = Enumerable.Range(1, 300)
            .Select(name => GeomMeshExchange.CompileShape(geometry, Box().Place(Matrix3.Identity, middle), (uint)name))
            .ToArray();
        GeomMeshExchange.ChangeShapes(geometry, [], shapes[..200]);
        var before = GeomFixtures.Save(geometry, Endianness.Big);

        Assert.Throws<InvalidDataException>(() => GeomMeshExchange.ChangeShapes(geometry, shapes[..10], shapes[200..]));

        Assert.Equal(before, GeomFixtures.Save(geometry, Endianness.Big));
        GeomMeshExchange.ChangeShapes(geometry, shapes[..10], shapes[200..210]);
        Assert.Equal(200, geometry.ShapeBlocks.Count);
    }

    [Fact]
    public void A_shape_goes_into_the_group_with_the_ground_under_it()
    {
        var geometry = GeomFixtures.Load(GeomFixtures.BuildWithGround(Endianness.Big), Endianness.Big);
        var ground = geometry.GeomGroups[0];
        // Another group is at the same place, but nobody can stand on what it has.
        var other = GeomFixtures.Load(GeomFixtures.BuildWithGround(Endianness.Big), Endianness.Big);
        foreach (var record in other.BlockFaceData.Where(pair => other.GeomGroupBlocks.Values.Any(blocks => blocks.Contains(pair.Key)))
                     .SelectMany(pair => pair.Value))
        {
            record.Attribute = GeoCollisionAttributes.Bullet;
        }
        geometry.Merge(other);

        var blocks = GeomMeshExchange.CompileShape(geometry, Box(), 1);

        Assert.Equal([ground], blocks.Parts.Select(part => part.Group).Distinct());
    }

    [Fact]
    public void A_box_stops_only_what_the_mesh_of_the_object_lets_through()
    {
        var space = new ObjectSpace(new Vector3(-500, 0, -300), new Vector3(500, 900, 300));

        var both = ShapeMaker.MakeBox(space);
        var players = ShapeMaker.MakeBox(space with { StopsBullets = true });

        Assert.Equal((5, 5), (both.Polygons.Count(polygon => polygon.StopsPlayers), both.Polygons.Count(polygon => polygon.StopsBullets)));
        Assert.Equal((5, 0), (players.Polygons.Count(polygon => polygon.StopsPlayers), players.Polygons.Count(polygon => polygon.StopsBullets)));
        // Everything is stopped from outside.
        Assert.All(both.Polygons, polygon => Assert.True(Vector3.Dot(polygon.Normal, polygon.Middle - new Vector3(0, 450, 0)) > 0));
        var top = Assert.Single(players.Polygons, polygon => (polygon.Attribute & GeoCollisionAttributes.Floor) != 0);
        Assert.Equal(Vector3.UnitY, top.Normal);
    }

    [Fact]
    public void A_mesh_is_copied_for_players_unless_it_is_too_fine()
    {
        var space = new ObjectSpace(new Vector3(-500, 0, -300), new Vector3(500, 900, 300), StopsBullets: true);
        var mesh = ShapeMaker.MakeBox(space with { StopsPlayers = true, StopsBullets = false }).Polygons;
        var bottom = new GeoShapePolygon(
            [new(0, 0, 0), new(100, 0, 0), new(100, 0, 100), new(0, 0, 100)], GeoCollisionAttributes.Bullet, GeoSurface.Default);

        var copy = ShapeMaker.CopyMesh([.. mesh, bottom], space);

        Assert.True(copy!.IsSame(ShapeMaker.MakeBox(space)));
        Assert.Null(ShapeMaker.CopyMesh([.. Enumerable.Repeat(mesh, 50).SelectMany(sides => sides)], space));
        Assert.Null(ShapeMaker.CopyMesh([], space));
        Assert.Null(ShapeMaker.CopyMesh(mesh, space with { StopsPlayers = true }));
    }

    private static GeoShape Box(GeoSurface? surface = null) => new(ShapeMaker
        .MakeBox(new ObjectSpace(new Vector3(-900, 0, -900), new Vector3(900, 1200, 900), StopsBullets: true))
        .Polygons
        .Select(polygon => polygon with { Attribute = polygon.Attribute | Wall, Surface = surface ?? GeoSurface.Default })
        .ToArray());
}
