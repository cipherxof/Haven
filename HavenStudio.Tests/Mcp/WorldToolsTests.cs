using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Mcp.Tools;
using HavenStudio.Tests.Formats;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.AgentTools;

namespace HavenStudio.Tests.Mcp;

/// <summary>Collision, in the byte order of both games.</summary>
public sealed class WorldToolsTests
{
    private const uint Mesh = 0x222222;
    private const ulong Water = GeoCollisionAttributes.Water;

    static WorldToolsTests() => SettingsStore.Current.IsTemporary = true;

    [Theory]
    [InlineData("mgs4", Endianness.Big)]
    [InlineData("arcade", Endianness.Little)]
    public void A_block_has_the_attributes_of_all_its_parts(string game, Endianness endianness) =>
        Run(game, GeomFixtures.BuildWithFields(endianness, Mesh), async (tools, _) =>
        {
            var before = File.ReadAllBytes(Path.Combine(tools.Folder, "stage.geom"));
            var block = tools.Collision.ListCollision(mesh: "0x222222").Blocks[0];
            Assert.Equal(["Bullet"], block.Attributes);
            Assert.Equal(2, block.Parts);
            var parts = tools.Collision.ListCollision(block: block.Block).Blocks.Single().PartList!.Select(part => part.Part).ToArray();

            var changed = (await tools.Collision.EditCollision(block.Block, parts[0], add: ["water"])).Block;
            Assert.Equal(["Bullet", "Water"], changed.Attributes);
            Assert.Equal([["Bullet", "Water"], ["Bullet"]], changed.PartList!.Select(part => part.Attributes));
            Assert.Equal([GeoCollisionAttributes.Bullet | Water, GeoCollisionAttributes.Bullet | Water, GeoCollisionAttributes.Bullet], ReadParts());

            // The other part still stops bullets.
            Assert.Equal(["Bullet", "Water"], (await tools.Collision.EditCollision(block.Block, parts[0], remove: ["Bullet"])).Block.Attributes);
            Assert.Equal([GeoCollisionAttributes.Bullet | Water, Water, GeoCollisionAttributes.Bullet], ReadParts());
            Assert.Equal(["Water"], (await tools.Collision.EditCollision(block.Block, remove: ["Bullet"], add: ["Water"])).Block.Attributes);
            Assert.Equal([Water, Water, Water], ReadParts());

            await tools.Stage.SaveStage();
            await tools.Stage.OpenStage(tools.Folder);
            var saved = tools.Collision.ListCollision("Water", mesh: "0x222222");
            Assert.Equal(["Water"], Assert.Single(saved.Blocks).Attributes);

            await Fails(() => tools.Collision.EditCollision(saved.Blocks[0].Block, add: ["Lava"]), "no attribute \"Lava\"");
            await Fails(() => tools.Collision.EditCollision(9999, add: ["Water"]), "no block 9999");
            await tools.Collision.EditCollision(saved.Blocks[0].Block, remove: ["Water"], add: ["Bullet"]);
            await tools.Stage.SaveStage();
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(tools.Folder, "stage.geom")));

            ulong[] ReadParts() => tools.Session.Stage.Collision.Blocks
                .Single(item => tools.Session.Stage.Ids.Blocks.GetId(item.Block) == block.Block)
                .Prims.Select(part => part.Prim.Attribute).ToArray();
        });

    [Theory]
    [InlineData("mgs4", Endianness.Big)]
    [InlineData("arcade", Endianness.Little)]
    public void Collision_is_built_from_a_mesh(string game, Endianness endianness) =>
        Run(game, GeomFixtures.BuildWithMarkers(endianness, GeomFixtures.Marker(0x123456, 2, new Vector3(1, 2, 3))), async (tools, temp) =>
        {
            await Fails(() => tools.Collision.ImportCollision(WriteFloor(temp), "melt"), "not a mode");

            var built = await tools.Collision.ImportCollision(WriteFloor(temp), "replace");
            Assert.Contains("Replaced all collision", built.Result);
            Assert.Contains("Floor", tools.Collision.ListCollision().Blocks.SelectMany(block => block.Attributes));
            Assert.Equal(1, tools.Markers.ListMarkers().Total);
            var ground = tools.Objects.FindGround(3000, 3000);
            Assert.Equal(500, ground.Surfaces[0].Y);
            Assert.Contains("Floor", ground.Surfaces[0].Attributes!);
        });

    [Fact]
    public void Exported_collision_comes_back_without_a_change() =>
        Run("mgs4", GeomFixtures.Build(Endianness.Big, 0x111111, Mesh), async (tools, temp) =>
        {
            var file = temp.GetPath("collision.gltf");
            await tools.Collision.ExportCollision(file);
            Assert.Contains("Moved 0 vertices", (await tools.Collision.ImportCollision(file, "move")).Result);
            await tools.Collision.ImportCollision(file, "reshape");
            Assert.Empty(tools.Stage.GetStage().Unsaved);

            File.WriteAllText(file, "{");
            await Fails(() => tools.Collision.ImportCollision(file, "move"), "Nothing was changed");
            await Fails(() => tools.Collision.ExportCollision(file), "exists already");
        });

    [Fact]
    public void Markers_come_from_another_stage() =>
        Run("mgs4", GeomFixtures.BuildWithMarkers(Endianness.Big, GeomFixtures.Marker(0x111, 2, Vector3.One)), async (tools, temp) =>
        {
            var file = temp.GetPath("other.geom");
            File.WriteAllBytes(file, GeomFixtures.BuildWithMarkers(
                Endianness.Big, GeomFixtures.Marker(0x222, 2, Vector3.One), GeomFixtures.Marker(0x333, 2, Vector3.Zero)));
            await tools.Collision.CopyMarkers(file);
            Assert.Equal(["0x000222", "0x000333"], tools.Markers.ListMarkers().Markers.Select(marker => marker.Hash).Order());
        });

    private static void Run(string game, byte[] geometry, Func<AgentTools, TempDirectory, Task> test)
    {
        using var temp = new TempDirectory();
        var folder = temp.GetPath("n001a");
        MapFixture.WriteStage(folder, "main {\n    chara 1\n}\n", geometry);
        AgentTools.Run(folder, tools => test(tools, temp), game: game);
    }

    /// <summary>A flat floor of twelve metres.</summary>
    private static string WriteFloor(TempDirectory temp)
    {
        const float size = 12000;
        var path = temp.GetPath("floor.gltf");
        using var gltf = CollisionCompilerTests.BuildGltf(new CollisionCompilerTests.Mesh(
            "floor", "attr_0x34", [(0, 500, 0), (0, 500, size), (size, 500, size), (size, 500, 0)], [0, 1, 2, 0, 2, 3]));
        File.WriteAllBytes(path, gltf.ToArray());
        return path;
    }
}
