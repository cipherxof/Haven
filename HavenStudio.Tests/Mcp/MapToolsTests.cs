using Avalonia3DControl.Core.Models;
using HavenStudio.Extensions;
using HavenStudio.Mcp;
using HavenStudio.Mcp.Tools;
using HavenStudio.Rendering;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.AgentTools;

namespace HavenStudio.Tests.Mcp;

public sealed class MapToolsTests
{
    private const string Script = "proc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n";
    private const uint Mesh = 0x222222;

    /// <summary>
    /// Reading the settings chooses the byte order, which the files of the tests need from the start. They belong to
    /// whoever runs the tests.
    /// </summary>
    static MapToolsTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void An_object_is_placed_changed_and_saved() => Run(async tools =>
    {
        var placed = (await tools.Objects.PlaceObject("crate", [100, 200, 300], [0, 90, 0], "proc 1", "0x222222")).Object;
        Assert.Equal([100, 200, 300], placed.Position!);
        Assert.Equal(90, placed.Rotation![1], 0.01f);
        Assert.Equal("0x222222", placed.Collision);
        Assert.Equal("proc1", placed.Script);
        // The crate is 200 units wide and high, and was turned by 90 degrees.
        Assert.Equal(200, placed.Bounds!.Min[1], 1f);
        Assert.Equal(400, placed.Bounds.Max[1], 1f);
        Assert.Equal(200, placed.Bounds.Max[2] - placed.Bounds.Min[2], 1f);

        var moved = (await tools.Objects.EditObject(placed.Id, position: [5, 6, 7], collision: "none")).Object;
        Assert.Equal(placed.Id, moved.Id);
        Assert.Equal([5, 6, 7], moved.Position!);
        Assert.Null(moved.Collision);
        Assert.Equal(["scenerio.gcx"], tools.Stage.GetStage().Unsaved);

        Assert.Equal(["scenerio.gcx"], (await tools.Stage.SaveStage()).Saved);
        Assert.Empty(tools.Stage.GetStage().Unsaved);
        await tools.Stage.OpenStage(tools.Folder);
        var saved = Assert.Single(tools.Objects.ListObjects().Objects);
        Assert.Equal([5, 6, 7], saved.Position!);
        await Fails(() => tools.Objects.EditObject(placed.Id, [0, 0, 0]), $"no object {placed.Id}");
        Assert.Equal(90, saved.Rotation![1], 0.01f);
    });

    [Fact]
    public void Every_call_is_one_undo_step() => Run(async tools =>
    {
        var id = (await tools.Objects.PlaceObject("crate", [1, 2, 3], [0, 45, 0])).Object.Id;
        await tools.Objects.EditObject(id, [4, 5, 6], [0, 0, 90], collision: "0x222222");

        var undone = await tools.Stage.Undo();
        Assert.Equal(["edit crate"], undone.Done);
        var crate = Assert.Single(tools.Objects.ListObjects().Objects);
        Assert.Equal(id, crate.Id);
        Assert.Equal([1, 2, 3], crate.Position!);
        Assert.Equal(45, crate.Rotation![1], 0.01f);
        Assert.Null(crate.Collision);

        Assert.Equal(["place crate"], (await tools.Stage.Undo(5)).Done);
        Assert.Empty(tools.Objects.ListObjects().Objects);
        Assert.Equal(["place crate", "edit crate"], (await tools.Stage.Redo(2)).Done);
        Assert.Equal([4, 5, 6], Assert.Single(tools.Objects.ListObjects().Objects).Position!);
    });

    [Fact]
    public void An_object_gets_a_shape_in_the_static_collision_that_follows_it() => Run(async tools =>
    {
        var placed = (await tools.Objects.PlaceObject("crate", [100, 0, 300])).Object;
        Assert.Null(placed.Shape);

        var boxed = (await tools.Objects.EditObject(placed.Id, position: [900, 0, 300], shape: "Box")).Object;
        Assert.Equal("box", boxed.Shape);
        Assert.Equal(["scenerio.gcx", "stage.geom"], tools.Stage.GetStage().Unsaved.Order());
        var copy = (await tools.Objects.DuplicateObject(placed.Id, [-2000, 0, 300])).Object;
        Assert.Equal("box", copy.Shape);

        await tools.Stage.SaveStage();
        await tools.Stage.OpenStage(tools.Folder);
        Assert.Equal(["box", "box"], tools.Objects.ListObjects().Objects.Select(item => item.Shape));
        var first = tools.Objects.ListObjects().Objects[0];
        Assert.Null((await tools.Objects.EditObject(first.Id, shape: "none")).Object.Shape);
        await Fails(() => tools.Objects.EditObject(first.Id, shape: "game"), "It can have: none, box");
        await Fails(() => tools.Objects.EditObject(first.Id, shape: "ball"), "ball is not a shape");
    }, GeomFixtures.BuildWithGround(EndianBinaryReader.DefaultEndianness, 0x111111, Mesh));

    [Fact]
    public void An_edit_that_fails_changes_nothing() => Run(async tools =>
    {
        var id = (await tools.Objects.PlaceObject("crate", [1, 2, 3])).Object.Id;
        await tools.Stage.SaveStage();
        var before = tools.Session.Stage.Script.CopyDocument();

        await Fails(() => tools.Objects.EditObject(id, [4, 5, 6], model: "barrel"), "no model barrel");
        await Fails(() => tools.Objects.EditObject(id, [4, 5, 6], collision: "0x333333"), "no collision mesh");
        await Fails(() => tools.Objects.EditObject(id, [4, 5]), "three numbers");
        await Fails(() => tools.Objects.PlaceObject("crate", [1, 2, 3], procedure: "proc9"), "There are main, proc1");
        // The first change works and has to be taken back.
        var stage = tools.Session.Stage;
        var entity = stage.FindEntity(stage.Script.Placements[0])!;
        await Assert.ThrowsAsync<ToolException>(() => stage.EditAsync("edit", () =>
        {
            Assert.True(entity.TryUpdatePosition(new Vector3(7, 8, 9)));
            throw new ToolException("no");
        }));

        Assert.Equal([1, 2, 3], Assert.Single(tools.Objects.ListObjects().Objects).Position!);
        Assert.Equal(before, stage.Script.CopyDocument());
        Assert.Equal("place crate", tools.Stage.GetStage().Undo);
    });

    [Fact]
    public void Objects_are_copied_deleted_and_found() => Run(async tools =>
    {
        var first = (await tools.Objects.PlaceObject("crate", [0, 0, 0])).Object;
        var second = (await tools.Objects.DuplicateObject(first.Id, [1000, 0, 0])).Object;
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal("duplicate crate", tools.Stage.GetStage().Undo);

        Assert.Equal([second.Id, first.Id], tools.Objects.ListObjects(near: [900, 0, 0]).Objects.Select(item => item.Id));
        Assert.Equal([second.Id], tools.Objects.ListObjects("CRATE", [900, 0, 0], radius: 500).Objects.Select(item => item.Id));
        var limited = tools.Objects.ListObjects(limit: 1);
        Assert.Equal((2, 1), (limited.Total, limited.Objects.Count));

        Assert.Equal([first.Id], (await tools.Objects.DeleteObject(first.Id)).Deleted);
        await Fails(() => tools.Objects.EditObject(first.Id, [1, 1, 1]), $"no object {first.Id}");
        await tools.Stage.Undo();
        var restored = (await tools.Objects.EditObject(first.Id)).Object;
        Assert.Equal([0, 0, 0], restored.Position!);
    });

    [Fact]
    public void Changes_are_not_lost_and_do_not_overwrite_those_of_others() => Run(async tools =>
    {
        await tools.Objects.PlaceObject("crate", [1, 2, 3]);
        await Fails(() => tools.Stage.OpenStage(tools.Folder), "unsaved changes in scenerio.gcx");

        var path = Path.Combine(tools.Folder, "scenerio.gcx");
        var other = MapFixture.Compile("proc 1 {\n    chara 2\n}\nmain {\n    @proc1\n}\n");
        File.WriteAllBytes(path, other);
        await Fails(() => tools.Stage.SaveStage(), "changed by another program");
        Assert.Equal(other, File.ReadAllBytes(path));

        await tools.Stage.OpenStage(tools.Folder, discard_changes: true);
        Assert.Empty(tools.Objects.ListObjects().Objects);
    });

    [Fact]
    public void Opening_and_saving_without_an_edit_leaves_the_files_alone() => Run(async tools =>
    {
        var before = Directory.GetFiles(tools.Folder).ToDictionary(path => path, File.ReadAllBytes);
        await tools.Script.ReadScript();
        tools.Markers.ListMarkers();
        tools.Models.ListModels();
        Assert.Empty((await tools.Stage.SaveStage()).Saved);
        Assert.All(before, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
    });

    [Fact]
    public void Markers_are_added_moved_and_deleted() => Run(async tools =>
    {
        var start = Assert.Single(tools.Markers.ListMarkers().Markers);
        Assert.Equal([10, 20, 30], start.Position!);

        var added = (await tools.Markers.AddMarker("spawn_a", [1, 2, 3], [0, 90, 0])).Marker;
        Assert.Equal($"0x{GameFixtures.Hash("spawn_a"):X6}", added.Hash);
        Assert.Equal(90, added.Rotation![1], 0.01f);
        await tools.Markers.EditMarker(added.Id, [4, 5, 6]);
        await tools.Stage.Undo();
        Assert.Equal([1, 2, 3], tools.Markers.ListMarkers(near: [0, 0, 0]).Markers[0].Position!);
        await tools.Stage.Redo();
        await tools.Markers.DeleteMarker(start.Id);
        await Fails(() => tools.Markers.EditMarker(start.Id, [0, 0, 0]), $"no marker {start.Id}");

        Assert.Equal(["stage.geom"], (await tools.Stage.SaveStage()).Saved);
        await tools.Stage.OpenStage(tools.Folder);
        var saved = Assert.Single(tools.Markers.ListMarkers().Markers);
        Assert.Equal(added.Hash, saved.Hash);
        Assert.Equal([4, 5, 6], saved.Position!);
        Assert.Equal(90, saved.Rotation![1], 0.01f);
    }, GeomFixtures.BuildWithMarkers(
        EndianBinaryReader.DefaultEndianness, GeomFixtures.Marker(0xAAAA, 4098, new Vector3(10, 20, 30))));

    [Fact]
    public void The_script_is_read_and_edited_as_text() => Run(async tools =>
    {
        var id = (await tools.Objects.PlaceObject("crate", [1, 2, 3], procedure: "proc1")).Object.Id;
        Assert.Equal(["proc 1", "main"], (await tools.Script.ListProcs()).Procs.Select(proc => proc.Title));
        var match = Assert.Single((await tools.Script.SearchScript("-pos")).Matches);
        Assert.Equal("proc 1", match.Proc);
        Assert.Contains("-pos 1", (await tools.Script.ReadScript(match.Line, 1)).Text);

        var before = tools.Session.Stage.Script.CopyDocument();
        await Fails(() => tools.Script.EditScript("chara 1", "chara {{{"), "would not compile");
        await Fails(() => tools.Script.EditScript("not there", ""), "not in the script");
        await Fails(() => tools.Script.EditScript("proc", "x"), "more than once");
        Assert.Equal(before, tools.Session.Stage.Script.CopyDocument());
        var kept = (await tools.Objects.EditObject(id)).Object;
        Assert.Equal([1, 2, 3], kept.Position!);

        var edit = await tools.Script.EditScript("-pos 1", "-pos 50");
        Assert.Equal((match.Line, 1), (edit.Line, edit.Objects));
        await Fails(() => tools.Objects.EditObject(id, [1, 1, 1]), $"no object {id}");
        var crate = Assert.Single(tools.Objects.ListObjects().Objects);
        Assert.Equal([50, 2, 3], crate.Position!);
        await tools.Objects.EditObject(crate.Id, [60, 2, 3]);
        Assert.Single((await tools.Script.SearchScript("-pos 60")).Matches);
    });

    [Fact]
    public void A_model_is_copied_from_another_stage_with_its_collision()
    {
        using var temp = new TempDirectory();
        var game = temp.GetPath("game");
        var mesh = CollisionMeshName.GetCandidates("barrel").First();
        MapFixture.WriteStage(Path.Combine(game, "n001a"), Script, Geometry(0x111111));
        MapFixture.WriteStage(Path.Combine(game, "n002a"), Script, Geometry(0x111111, mesh));
        File.Move(Path.Combine(game, "n002a", "crate.mdn"), Path.Combine(game, "n002a", "barrel.mdn"));
        AgentTools.Run(Path.Combine(game, "n001a"), root: game, test: async tools =>
        {
            Assert.Equal(["n001a", "n002a"], (await tools.Stage.ListStages()).Stages.Select(stage => stage.Name));
            Assert.True(tools.Stage.GetStage().OriginalsKept);
            Assert.Equal(["crate"], tools.Models.ListModels().Models.Select(model => model.Name));
            var barrel = Assert.Single(tools.Models.ListModels("barrel", whole_game: true).Models);
            Assert.Equal(("game", "n002a"), (barrel.Source, Assert.Single(barrel.Stages!)));

            await Fails(() => tools.Objects.PlaceObject("barrel", [0, 0, 0]), "Use import_model");
            var import = await tools.Models.ImportModel("barrel");
            Assert.Equal("n002a", import.From);
            Assert.Contains("barrel.mdn", import.Files);
            Assert.False(File.Exists(Path.Combine(tools.Folder, "barrel.mdn")));

            var placed = await tools.Objects.PlaceObject("barrel", [0, 0, 0]);
            Assert.Null(placed.Notice);
            Assert.True(barrel.Collision);
            Assert.Equal($"0x{mesh:X6}", placed.Object.Collision);
            Assert.NotNull(placed.Object.Bounds);
            Assert.Equal(["place barrel", "import barrel"], (await tools.Stage.Undo(2)).Done);
            Assert.DoesNotContain(tools.Models.ListModels().Models, model => model.Name == "barrel");
            Assert.DoesNotContain("barrel.mdn", tools.Stage.GetStage().Unsaved);
            await tools.Stage.Redo(2);
            Assert.Equal(["scenerio.gcx", "stage.geom", "barrel.mdn"], (await tools.Stage.SaveStage()).Saved);
            Assert.True(File.Exists(Path.Combine(tools.Folder, "barrel.mdn")));
        });
    }

    [Fact]
    public void All_surfaces_along_a_ray_are_found()
    {
        var models = new[] { Plate(100), Plate(-50), Plate(300) };
        var hits = SelectionRaycaster.FindSurfaces(new Vector3(1, 200, 2), -Vector3.UnitY, models);
        Assert.Equal([100, 250], hits.Select(hit => MathF.Round(hit.Distance)));
        Assert.Same(models[0], hits[0].Model);
        Assert.Empty(SelectionRaycaster.FindSurfaces(new Vector3(50, 200, 0), -Vector3.UnitY, models));
    }

    private static Model3D Plate(float height) => new()
    {
        Position = new Vector3(0, height, 0),
        Positions = [-10, 0, -10, 10, 0, -10, 10, 0, 10, -10, 0, 10],
        Vertices = [-10, 0, -10, 10, 0, -10, 10, 0, 10, -10, 0, 10],
        Indices = [0, 1, 2, 0, 2, 3]
    };

    private static byte[] Geometry(params uint[] meshes) => GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, meshes);

    private static void Run(Func<AgentTools, Task> test, byte[]? geometry = null)
    {
        using var temp = new TempDirectory();
        var folder = temp.GetPath("n001a");
        MapFixture.WriteStage(folder, Script, geometry ?? Geometry(0x111111, Mesh));
        AgentTools.Run(folder, test);
    }
}
