using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Mcp.Tools;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.Formats;
using HavenStudio.Tests.Services;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.AgentTools;

namespace HavenStudio.Tests.Mcp;

/// <summary>Collision, lights and navigation, in the byte order of both games.</summary>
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
    public void Collision_and_navigation_are_built_from_a_mesh(string game, Endianness endianness) =>
        Run(game, GeomFixtures.BuildWithMarkers(endianness, GeomFixtures.Marker(0x123456, 2, new Vector3(1, 2, 3))), async (tools, temp) =>
        {
            await Fails(() => Task.Run(() => tools.Navigation.ListNodes()), "no .zon file");
            await Fails(() => tools.Collision.ImportCollision(WriteFloor(temp), "melt"), "not a mode");

            var built = await tools.Collision.ImportCollision(WriteFloor(temp), "replace");
            Assert.Contains("Replaced all collision", built.Result);
            Assert.Contains("Floor", tools.Collision.ListCollision().Blocks.SelectMany(block => block.Attributes));
            Assert.Equal(1, tools.Markers.ListMarkers().Total);
            var ground = tools.Objects.FindGround(3000, 3000);
            Assert.Equal(500, ground.Surfaces[0].Y);
            Assert.Contains("Floor", ground.Surfaces[0].Attributes!);

            var navigation = await tools.Navigation.GenerateNavigation();
            Assert.True(navigation.Nodes > 1);
            Assert.Equal(["stage.zon", "stage.nv2"], navigation.Files.Select(file => file.Path));
            var node = tools.Navigation.ListNodes(near: [0, 500, 0]).Nodes[0];
            Assert.Equal(navigation.Nodes, tools.Navigation.ListNodes(limit: 1).Total);
            Assert.False(File.Exists(Path.Combine(tools.Folder, "stage.zon")));

            await tools.Stage.SaveStage();
            await tools.Stage.OpenStage(tools.Folder);
            Assert.Equal(navigation.Nodes, tools.Navigation.ListNodes().Total);
            var link = node.Links[0].Node;
            Assert.Equal(777, (await tools.Navigation.LinkNodes(0, node.Node, link, 777)).Links.Single(item => item.Node == link).Distance);
            Assert.Equal(777, Node(link).Links.Single(item => item.Node == node.Node).Distance);
            var moved = await tools.Navigation.EditNode(0, node.Node, [1, 2, 3]);
            Assert.Equal([1, 2, 3], moved.Position);
            Assert.Equal([$"edit node {node.Node}", $"link nodes {node.Node} and {link}"], (await tools.Stage.Undo(2)).Done);
            Assert.Equal(node.Position, Node(node.Node).Position);
            await Fails(() => tools.Navigation.EditNode(0, 9999, [1, 2, 3]), "no node 9999");

            NodeInfo Node(int id) => tools.Navigation.ListNodes().Nodes.Single(item => item.Node == id);
        });

    [Theory]
    [InlineData("mgs4", Endianness.Big)]
    [InlineData("arcade", Endianness.Little)]
    public void New_collision_empties_the_volumes_of_the_old_groups(string game, Endianness endianness) =>
        Run(game, GeomFixtures.Build(endianness, Mesh), async (tools, temp) =>
        {
            File.WriteAllBytes(
                Path.Combine(tools.Folder, "cache.dar"),
                GameFixtures.Dar(("n001a.vlm", StageVolumesTests.Volumes(endianness, 8))));
            await tools.Stage.OpenStage(tools.Folder);

            var built = await tools.Collision.ImportCollision(WriteFloor(temp), "replace");

            Assert.Contains("emptied n001a.vlm", built.Result);
            Assert.Null(built.Warnings);
            var volumes = WorkspacePath.ArchiveEntry(Path.Combine(tools.Folder, "cache.dar"), "n001a.vlm");
            Assert.Equal([volumes], tools.Session.Stage.Files.UnsavedFiles.Where(path => path.IsArchiveEntry));
            Assert.Equal(0x10, tools.Session.Stage.Files.ReadAllBytes(volumes).Length);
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

    [Fact]
    public void Lights_for_characters_are_boxes() =>
        Run("mgs4", GeomFixtures.Build(Endianness.Big, Mesh), async (tools, _) =>
        {
            var path = Path.Combine(tools.Folder, "stage.lt3");
            var before = File.ReadAllBytes(path);
            Assert.Equal(239, tools.Lights.ListLights("character").Total);

            var added = (await tools.Lights.AddLight([100, 200, 300], "character")).Light;
            Assert.Equal([4000, 2800, 4000], added.CharacterBox!.Size);
            Assert.Equal([1000, 0, 1000, 1000, 1000, 1000], added.CharacterBox.Fade);
            var light = (await tools.Lights.EditLight(
                added.Id, color: [1, 2, 3], ambient: [4, 5, 6, 2], size: [4000, 3000, 5000], rotation: [0, 45, 0],
                fade: [100, 0, 200, 300, 400, 500], layer: 3)).Light;
            Assert.Equal([1, 2, 3, 1], light.Color!);
            Assert.Equal([4, 5, 6, 2], light.Ambient!);
            Assert.Equal([4000, 3000, 5000], light.CharacterBox!.Size);
            Assert.Equal([0, 45, 0], light.CharacterBox.Rotation);
            Assert.Equal([100, 0, 200, 300, 400, 500], light.CharacterBox.Fade);
            Assert.Equal(3, light.CharacterBox.Layer);

            await Fails(() => tools.Lights.EditLight(light.Id, range: 5), "has no range");
            await Fails(() => tools.Lights.EditLight(light.Id, layer: 8), "from 0 to 7");
            await Fails(() => tools.Lights.EditLight(light.Id, fade: [1, 2]), "one distance or six");
            await Fails(() => tools.Lights.EditLight(tools.Lights.ListLights("global").Lights[0].Id, size: [1, 1, 1]), "Only character lights");

            await tools.Stage.Undo(2);
            await tools.Stage.SaveStage();
            Assert.Equal(before, File.ReadAllBytes(path));
        }, "n012a.lt3");

    [Theory]
    [InlineData("n012a.lt3", true)]
    [InlineData("mo_st01_d.lt2", false)]
    public void Lights_are_added_changed_and_deleted(string fixture, bool hasRange) =>
        Run("mgs4", GeomFixtures.Build(Endianness.Big, Mesh), async (tools, _) =>
        {
            var path = Path.Combine(tools.Folder, "stage" + Path.GetExtension(fixture));
            var before = File.ReadAllBytes(path);
            var count = tools.Lights.ListLights().Total;
            var sun = tools.Lights.ListLights("global").Lights[0];
            Assert.Equal([10, 20, 30], (await tools.Lights.EditLight(sun.Id, color: [10, 20, 30])).Light.Color!.Take(3));

            var spot = (await tools.Lights.AddLight([100, 200, 300], "spot", direction: [0, -5, 0], color: [1, 2, 3], range: hasRange ? 4000 : null,
                box_min: [-3900, -3800, -3700], box_max: [4100, 4200, 4300])).Light;
            Assert.Equal([100, 200, 300], spot.Position!);
            Assert.Equal([0, -1, 0], spot.Direction!);
            Assert.Equal(hasRange ? 4000f : null, spot.Range);
            Assert.Equal([-3900, -3800, -3700], spot.Box!.Min);
            var second = (await tools.Lights.AddLight([100, 200, 300], group: spot.Group!.Id)).Light;
            Assert.Equal((spot.Group.Id, 2), (second.Group!.Id, second.Group.Lights));

            // The box of the light goes with it, and stays inside the box of the group.
            var moved = (await tools.Lights.EditLight(spot.Id, position: [10100, 200, 300])).Light;
            Assert.Equal((6100, 14100), (moved.Box!.Min[0], moved.Box.Max[0]));
            Assert.True(moved.Group!.Box.Max[0] >= 14100 && moved.Group.Box.Min[0] <= -3900);
            await Fails(() => tools.Lights.EditLight(spot.Id, length: 5), "has no length");
            await Fails(() => tools.Lights.EditLight(spot.Id, color: [1, 2, 300]), "from 0 to 255");
            await Fails(() => tools.Lights.DeleteLight(sun.Id), "always has a global light");

            await tools.Lights.DeleteLight(second.Id);
            Assert.Equal(1, tools.Lights.ListLights("spot", near: [10100, 200, 300]).Lights[0].Group!.Lights);
            await tools.Lights.DeleteLight(spot.Id);
            Assert.Equal(count, tools.Lights.ListLights().Total);
            await Fails(() => tools.Lights.EditLight(spot.Id, range: 5), $"no light {spot.Id}");

            await tools.Stage.Undo(6);
            Assert.Equal(count, tools.Lights.ListLights().Total);
            await tools.Stage.SaveStage();
            Assert.Equal(before, File.ReadAllBytes(path));
        }, fixture);

    private static void Run(string game, byte[] geometry, Func<AgentTools, TempDirectory, Task> test, string? lights = null)
    {
        using var temp = new TempDirectory();
        var folder = temp.GetPath("n001a");
        MapFixture.WriteStage(folder, "main {\n    chara 1\n}\n", geometry);
        if (lights != null)
        {
            File.Copy(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", lights),
                Path.Combine(folder, "stage" + Path.GetExtension(lights)));
        }
        AgentTools.Run(folder, tools => test(tools, temp), game: game);
    }

    /// <summary>A flat floor of twelve metres.</summary>
    internal static string WriteFloor(TempDirectory temp)
    {
        const float size = 12000;
        var path = temp.GetPath("floor.gltf");
        using var gltf = CollisionCompilerTests.BuildGltf(new CollisionCompilerTests.Mesh(
            "floor", "attr_0x34", [(0, 500, 0), (0, 500, size), (size, 500, size), (size, 500, 0)], [0, 1, 2, 0, 2, 3]));
        File.WriteAllBytes(path, gltf.ToArray());
        return path;
    }
}
