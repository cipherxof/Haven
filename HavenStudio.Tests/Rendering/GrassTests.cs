using System.Buffers.Binary;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Rendering;

public sealed class GrassTests
{
    private const string Meadow = "chara [1e20bf] [111111] -mdl weed weed_far -z GRAS_A -scale 80 120 -randam 41235";
    private static readonly uint Grass = Hash("GRAS_A");
    private static readonly uint Soil = Hash("SOIL_A");

    [Fact]
    public void Commands_for_grass_are_read_with_all_their_places()
    {
        var command = Parse($"{Meadow} -pos 1 2 3 4 5 6 7 2000 -10 0 0 0 9 9 1 0 -bound_prop corners 4 2000 -pdl places");

        Assert.Equal((Hash("weed"), Grass, 41235u, Hash("places")), (command.Model, command.Ground, command.Seed, command.PlaceList));
        Assert.Equal(new Vector2(0.8f, 1.2f), command.Scale);
        Assert.Equal(
            [new GrassBox(new(1, 2, 3), new(4, 5, 6), 7), new GrassBox(new(-10, 0, 0), new(0, 9, 9), 1)], command.Boxes);
        Assert.Equal([(Hash("corners"), 4)], command.MarkerBoxes);

        var plain = Parse("chara [0550fe] [111111] -mdl weed");
        Assert.Equal((0u, 123456789u, Vector2.One), (plain.Ground, plain.Seed, plain.Scale));
    }

    [Fact]
    public void Grass_is_a_model_of_the_stage_without_its_versions_for_the_distance()
    {
        var script = ScriptText.Read($"proc 1 {{\n{Meadow} -pos 1 2 3 4 5 6 7 0\n}}\nmain {{\n@proc1\n@proc1\n}}");

        var model = Assert.Single(script.StageModels);
        Assert.Equal((Hash("weed"), true, false), (model.Hash, model.IsGrass, model.IsSolid));
        Assert.Single(script.Grass);
    }

    [Fact]
    public void Plants_stand_where_the_random_numbers_of_the_game_put_them()
    {
        // The places, turns and sizes were calculated on their own from the code of the game.
        var plants = Assert.Single(Plant(Parse($"{Meadow} -pos 4000 100 4000 0 -100 0 1 0"), Ground(Grass, 0)));

        // Four metres each way, with one plant for a square metre.
        Assert.Equal(16, plants.Count);
        Assert.Equal(
            [new Vector2(3776, 257), new Vector2(1094, 3583), new Vector2(1308, 2221), new Vector2(1634, 1099)],
            plants.Take(4).Select(plant => plant.Row3.Xz));
        Assert.All(plants, plant => Assert.Equal(0, plant.Row3.Y, 0.01f));
        Assert.All(plants, plant => Assert.InRange(plant.ExtractScale().X, 0.8f, 1.2f));
    }

    [Fact]
    public void Turn_lean_and_size_follow_each_other()
    {
        var plant = Plant(Parse($"{Meadow} -pdl places"), null, Places(1))[0][0];

        const float turn = MathF.Tau / 65536;
        var expected = EulerRotation.ToMatrix(new Vector3(914 * turn, 14320 * turn, 0));
        var scale = 0.8f + 0.4f * 0.20013123f;
        Assert.Equal(scale, plant.ExtractScale().X, 0.0001f);
        Assert.True((plant.Row1.Xyz / scale - expected.Row1).Length < 0.0001f);
        Assert.True((plant.Row2.Xyz / scale - expected.Row2).Length < 0.0001f);
    }

    [Fact]
    public void Nothing_grows_on_other_ground_or_outside_of_the_box()
    {
        const string box = "-pos 0 -100 0 4000 100 4000 1 0";

        Assert.Empty(Plant(Parse($"{Meadow} {box}"), Ground(Soil, 0)));
        Assert.Empty(Plant(Parse($"{Meadow} {box}"), Ground(Grass, 500)));
        Assert.Single(Plant(Parse($"chara [1e20bf] [111111] -mdl weed {box}"), Ground(Soil, 0)));
    }

    [Fact]
    public void Two_markers_of_a_property_are_the_corners_of_a_box()
    {
        var corners = GeomFixtures.Marker(
            Hash("corners"), 0, Vector3.Zero,
            GeomFixtures.Marker(1, 2, new Vector3(1000, -10, 1000)), GeomFixtures.Marker(2, 2, new Vector3(3000, 10, 2000)));
        var command = Parse($"{Meadow} -bound_prop corners 5 2000 missing 5 2000");

        var plants = Assert.Single(GrassPlanter.Plant(command, Ground(Grass, 0), [corners], null));

        Assert.Equal(10, plants.Count);
        Assert.All(plants, plant => Assert.True(plant.Row3.X is >= 1000 and < 3000 && plant.Row3.Z is >= 1000 and < 2000));
    }

    [Fact]
    public void A_list_of_places_has_several_groups()
    {
        var command = Parse($"{Meadow} -pdl places");

        var groups = GrassPlanter.Plant(command, null, [], Places(2, 0, 1));

        Assert.Equal([2, 1], groups.Select(group => group.Count));
        Assert.Equal(new Vector3(2, 20, 200), groups[1][0].Row3.Xyz);
        Assert.Throws<InvalidDataException>(
            () => GrassPlanter.Plant(command, null, [], Places(2)[..^4]));
    }

    [Fact]
    public void Copies_of_a_model_are_one_model()
    {
        var single = Assert.Single(MdnSceneBuilder.BuildModels(Square(0x77)));

        var model = Assert.Single(MdnSceneBuilder.BuildModels(
            Square(0x77), [Matrix4.CreateTranslation(1000, 0, 0), Matrix4.CreateRotationY(MathF.PI / 2)]));

        Assert.Equal((8, 12), (model.VertexCount, model.IndexCount));
        Assert.Equal([.. single.Indices, .. single.Indices.Select(index => index + 4)], model.Indices);
        Assert.Equal(900, model.Positions[0]);
        // The first corner is at -100 on X, and the turn takes it to Z.
        Assert.Equal(100, MathF.Abs(model.Positions[14]), 0.01f);
        Assert.Equal(single.UVs.Length * 2, model.UVs.Length);
        Assert.Equal(1100, model.StageMesh!.BoundsMax.X, 0.01f);
    }

    [Fact]
    public void The_map_shows_grass_until_it_is_switched_off() => MapFixture.Run(
        "main {\n    chara [1e20bf] [111111] -mdl crate -pdl places\n    chara [0550fe] [111111] -mdl crate -pdl places\n}",
        GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x10),
        (map, _, _) =>
        {
            Assert.True(map.HasGrass);
            var grass = Assert.IsType<StageModelEntity>(
                Assert.Single(map.Outline.Single(group => group.Layer == OutlineLayer.StageModels).Children));
            // The second command shows the same plants further away.
            var model = Assert.Single(grass.Models);
            Assert.Equal(3 * 4, model.VertexCount);
            Assert.True(model is { Visible: true, IsDecoration: true });

            map.IsGrassVisible = false;
            Assert.False(model.Visible);
            map.IsGrassVisible = true;
            Assert.True(model.Visible);
            grass.IsVisible = false;
            Assert.False(model.Visible);
            return Task.CompletedTask;
        },
        ("places.pdl", Places(3)));

    private static GrassCommand Parse(string command) => GrassCommand.Parse(Assert.Single(ScriptText.Commands(command)))!;

    private static IReadOnlyList<IReadOnlyList<Matrix4>> Plant(GrassCommand command, GrassGround? ground, byte[]? places = null) =>
        GrassPlanter.Plant(command, ground, [], places);

    /// <summary>A square of ground from 0 to 5000.</summary>
    private static GrassGround Ground(uint material, float height)
    {
        var geometry = GeomFixtures.Load(GeomFixtures.Build(Endianness.Big, 0x10), Endianness.Big);
        var block = geometry.GeomGroupBlocks.Values.First()[0];
        geometry.BlockVertexData[block] = new GeoVertexHeader(
        [
            Vector4.Zero, Vector4.UnitY, new(0, height, 0, 0), new(5000, height, 0, 0), new(5000, height, 5000, 0), new(0, height, 5000, 0)
        ]);
        geometry.BlockFaceData[block] =
        [
            new Geom
            {
                Flag = (uint)Geom.Primitive.GEO_POLY,
                Attribute = GeoCollisionAttributes.Player | GeoCollisionAttributes.Floor,
                Poly = [new GeoPrimPoly([0, 1, 2, 3, 0, 0], GeoSurface.Pack(1, 0))]
            }
        ];
        geometry.BlockMaterialData[block] = new GeoMaterialHeader([Hash("CONC_A"), material], [GeoSurface.DefaultColour]);
        return new GrassGround(geometry, new HashSet<uint> { Grass, 0 });
    }

    /// <summary>A .pdl file. Every place continues the one before.</summary>
    private static byte[] Places(params int[] counts)
    {
        var data = new byte[0x40 + counts.Sum() * 0x10];
        for (var group = 0; group < counts.Length; group++)
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(group * 4), counts[group]);
        }
        for (var place = 0; place < counts.Sum(); place++)
        {
            foreach (var (index, value) in new[] { place, place * 10f, place * 100f, 1f }.Index())
            {
                BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(0x40 + place * 0x10 + index * 4), value);
            }
        }
        return data;
    }
}
