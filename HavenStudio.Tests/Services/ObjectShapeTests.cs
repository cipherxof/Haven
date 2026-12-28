using HavenStudio.Extensions;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Mdn;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Services;

/// <summary>Finding what the makers of the game put around their objects.</summary>
public sealed class ObjectShapeTests
{
    private static readonly ObjectSpace Car = new(new Vector3(-1000, 0, -2000), new Vector3(1000, 1400, 2000), StopsBullets: true);

    [Fact]
    public void Collision_in_the_space_of_a_turned_object_belongs_to_it()
    {
        var turn = Matrix3.CreateRotationY(1);
        var position = new Vector3(20_000, 500, -7000);
        var shape = Walls();
        var ground = new GeoShapePolygon(
            [new(-900, 0, -900), new(-900, 0, 900), new(900, 0, 900), new(900, 0, -900)], Floor, GeoSurface.Default);
        var fence = Side(new Vector3(-5000, 0, 1500), new Vector3(5000, 1500, 1500));
        var wire = Side(new Vector3(-100, 0, 0), new Vector3(100, 200, 0)) with { Attribute = GeoCollisionAttributes.Bullet };
        var stage = new GeoShape([.. shape.Polygons, ground, fence, wire]).Place(turn, position);

        var found = ObjectShape.Find(stage.Polygons, Car, turn, position);

        // The ground is under it, the fence goes past it, and its own mesh stops bullets already.
        Assert.True(found!.IsSame(shape));
        Assert.Null(ObjectShape.Find(stage.Polygons, Car, turn, position + new Vector3(9000, 0, 0)));
        Assert.Null(ObjectShape.Find(stage.Polygons, Car with { StopsPlayers = true }, turn, position));
    }

    [Fact]
    public void Walls_that_reach_into_the_ground_are_shortened()
    {
        var found = ObjectShape.Find(Walls(bottom: -800).Polygons, Car, Matrix3.Identity, Vector3.Zero);

        Assert.True(found!.IsSame(Walls(bottom: -150)));
    }

    [Fact]
    public void The_shape_that_most_copies_have_is_chosen_without_what_only_one_has()
    {
        var pipe = Side(new Vector3(0, 0, 0), new Vector3(300, 600, 0));
        var chosen = ObjectShape.Choose(
            [Move(Walls(), 5000), new GeoShape([.. Walls().Polygons, pipe]), Move(Walls(), 15), Move(Walls(), -15)], Car);

        Assert.Equal(3, chosen?.Alike);
        Assert.Equal(4, chosen?.Shape.Polygons.Count);
    }

    [Fact]
    public void What_is_around_a_single_copy_counts_only_when_it_closes_the_object_in()
    {
        Assert.Equal(1, ObjectShape.Choose([Walls()], Car)?.Alike);
        Assert.Null(ObjectShape.Choose([new GeoShape(Walls().Polygons.Take(3).ToArray())], Car));
        // Nothing says that this object is meant to stop anything.
        Assert.Null(ObjectShape.Choose([Walls()], Car with { StopsBullets = false }));
        Assert.Null(ObjectShape.Choose([], Car));
    }

    [Fact]
    public void Walls_around_a_stack_of_boxes_are_not_used_for_one_box()
    {
        var stack = new GeoShape(
        [
            .. Walls(top: 2800).Polygons,
            new GeoShapePolygon(
                [new(-1000, 2800, -2000), new(-1000, 2800, 2000), new(1000, 2800, 2000), new(1000, 2800, -2000)], Floor, GeoSurface.Default)
        ]);

        Assert.Null(ObjectShape.Choose([stack, stack], Car));
    }

    [Fact]
    public async Task Models_of_the_game_get_the_shape_that_the_stages_have_around_them()
    {
        using var temp = new TempDirectory();
        var space = new ObjectSpace(new Vector3(-300, 0, -300), new Vector3(300, 600, 300), StopsBullets: true);
        WriteStage("n001a", [(1000, 0), (-4000, 90)]);
        WriteStage("n002a", [(3000, 0)]);
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));

        await library.LoadAsync(temp.GetPath("game"), Endianness.Big);

        var crate = Assert.Single(library.Prefabs);
        Assert.Equal(3, crate.Shape?.Alike);
        Assert.Equal(5, crate.Shape!.Shape.Polygons.Count);
        Assert.False(crate.Shape.Shape.StopsBullets);
        Assert.Equal("2 stages, 1 model", library.StatusText);

        // The second time, only the stage that changed is read.
        var index = GameIndex.Scan(temp.GetPath("game")).ReadContents(null, Endianness.Big);
        var known = GameShapes.Load(Assert.Single(Directory.GetFiles(temp.GetPath("index"), "*.shapes.gz")));
        File.WriteAllBytes(temp.GetPath("game/n001a/n001a.geom"), [1, 2, 3]);
        var unchanged = await GameShapes.ReadAsync(index, known, Endianness.Big);
        Assert.Equal(3, Assert.Single(unchanged.Choose()).Value.Alike);
        index = GameIndex.Scan(temp.GetPath("game")).ReadContents(null, Endianness.Big);
        // One copy alone could stand between walls that have nothing to do with it.
        Assert.Empty((await GameShapes.ReadAsync(index, known, Endianness.Big)).Choose());

        void WriteStage(string name, (int X, int Degrees)[] places)
        {
            using var model = new MemoryStream();
            MdnFile.Write(model, new Mdn
            {
                Bounds = new MdnBounds { MinX = -300, MinZ = -300, MaxX = 300, MaxY = 600, MaxZ = 300 }
            }, Endianness.Big);
            var geometry = GeomFixtures.Load(GeomFixtures.BuildWithGround(Endianness.Big), Endianness.Big);
            var box = ShapeMaker.MakeBox(space);
            foreach (var (x, degrees) in places)
            {
                var placed = box.Place(Matrix3.CreateRotationY(MathHelper.DegreesToRadians(degrees)), new Vector3(x, 0, 0));
                GeomMeshExchange.ChangeShapes(geometry, [], [GeomMeshExchange.CompileShape(geometry, placed, (uint)(x + 10_000))]);
            }
            var folder = temp.GetPath($"game/{name}");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name + ".geom"), GeomFixtures.Save(geometry, Endianness.Big));
            File.WriteAllBytes(Path.Combine(folder, "cache.dar"), GameFixtures.Dar(("crate.mdn", model.ToArray())));
            File.WriteAllBytes(Path.Combine(folder, "scenerio.gcx"), GclCompiler.Compile(new GclSource(
                "#gcl mgo2\n\nmain {\n" + string.Concat(places.Select(place =>
                    $"    chara [07a516/NewPutObject] [afb954] -model [{GameFixtures.Hash("crate"):x6}] -pos {place.X} 0 0 -dir 0 {place.Degrees * 65536 / 360} 0\n")) +
                "}\n", string.Empty, [])).Container.Build());
        }
    }

    private const ulong Floor = GeoCollisionAttributes.Floor | GeoCollisionAttributes.Player | GeoCollisionAttributes.Enemy;

    private static GeoShape Walls(float bottom = 0, float top = 1300) => new(
    [
        Side(new Vector3(-1000, bottom, 2000), new Vector3(1000, top, 2000)),
        Side(new Vector3(1000, bottom, 2000), new Vector3(1000, top, -2000)),
        Side(new Vector3(1000, bottom, -2000), new Vector3(-1000, top, -2000)),
        Side(new Vector3(-1000, bottom, -2000), new Vector3(-1000, top, 2000))
    ]);

    private static GeoShapePolygon Side(Vector3 from, Vector3 to) => new(
        [from, new(to.X, from.Y, to.Z), to, new(from.X, to.Y, from.Z)],
        GeoCollisionAttributes.Player | GeoCollisionAttributes.Enemy,
        GeoSurface.Default);

    private static GeoShape Move(GeoShape shape, float x) => shape.Place(Matrix3.Identity, new Vector3(x, 0, 0));
}
