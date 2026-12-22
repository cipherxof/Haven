using Avalonia;
using Avalonia3DControl;
using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Octocamo;
using HavenStudio.Rendering;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

public sealed class OctocamoViewTests
{
    private const uint Mesh = 0x111111;
    private const uint Stone = 0xAAAAAA, Soil = 0xBBBBBB;
    private const uint Green = 0x61C291, Brown = 0x61C292;
    private const uint Leaves = 0x123456, Bricks = 0x234567;
    /// <summary>A bit of a polygon's attribute that the camo editor has no business with.</summary>
    private const ushort OtherBit = 1;

    [Fact]
    public void Camo_view_shows_cloth_colours_and_edits_a_face_with_undo() => Run(async (map, collision, files) =>
    {
        var face = Faces(collision)[0];
        var block = face.ParentPrim.ParentBlock!;
        await MapFixture.Pump(map.SetCamoViewAsync(true));
        Assert.True(map.IsCamoView);
        Assert.False(map.VisualModelsVisible);
        Assert.Equal([0f, 1f, 0f, 1f], collision.FindBlockModel(block)!.Colors[..4]);

        Select(collision, face);
        var camo = map.Camo!;
        Assert.Equal([Stone, Soil], camo.Materials.Select(choice => choice.Hash));
        Assert.Equal(Stone, camo.Material!.Hash);
        camo.Material = camo.Materials[1];
        camo = map.Camo!;
        camo.Colour = camo.Colours[1];

        Assert.Equal(OtherBit | GeoSurface.Pack(1, 1), face.Poly!.Attribute);
        Assert.Equal(Soil, map.Camo!.Material!.Hash);
        Assert.True(collision.IsDirty);
        map.Undo();
        map.Undo();
        Assert.Equal(OtherBit, face.Poly.Attribute);
        Assert.Equal(Stone, map.Camo!.Material!.Hash);
        Assert.Empty(files.UnsavedFiles);

        map.Mode = EditorMode.Scene;
        Assert.False(map.IsCamoView);
        Assert.Null(map.Camo);
        Assert.True(map.VisualModelsVisible);
    });

    [Fact]
    public void Pattern_of_a_material_is_saved_with_the_map_and_can_be_undone() => Run(async (map, collision, files) =>
    {
        var table = files.Snapshot!.WithExtension(".octt").Single().Path;
        var before = files.ReadAllBytes(table);
        await MapFixture.Pump(map.SetCamoViewAsync(true));
        await MapFixture.Pump(map.LoadCamoPatternsAsync(Path.Combine(files.RootPath, "patterns.slot")));
        await MapFixture.Pump(map.ShowCamoPatternsAsync(true));
        Select(collision, Faces(collision)[0]);
        Assert.True(map.Camo!.CanSetPattern);

        map.Camo.Pattern = map.Camo.Patterns.Single(choice => choice.Hash == Bricks);

        Assert.Equal(Bricks, map.Camo!.Pattern!.Hash);
        Assert.Equal([table], files.UnsavedFiles);
        map.Undo();
        Assert.Equal(before, files.ReadAllBytes(table));
        Assert.Empty(files.UnsavedFiles);
        map.Redo();
        files.SaveEdits();
        Assert.NotEqual(before, File.ReadAllBytes(table.PhysicalPath));
    });

    [Fact]
    public void Registry_of_the_newest_update_decides_which_patterns_are_offered() =>
        Run(async (map, collision, files) =>
        {
            await MapFixture.Pump(map.SetCamoViewAsync(true));
            await MapFixture.Pump(map.LoadCamoPatternsAsync(Path.Combine(files.RootPath, "patterns.slot")));
            Select(collision, Faces(collision)[0]);

            Assert.Equal([Leaves, Bricks], map.Camo!.Patterns.Select(choice => choice.Hash).Order());
        });

    [Fact]
    public void The_longest_pattern_list_of_the_game_is_used()
    {
        using var temp = new TempDirectory();
        GameFixtures.WriteStage(temp, "a", (OctocamoPatternFile.FileName, new byte[10]));
        var longest = GameFixtures.WriteStage(temp, "b", (OctocamoPatternFile.FileName, new byte[20]));
        GameFixtures.WriteStage(temp, "c", (OctocamoPatternFile.FileName, new byte[15]));

        var found = OctocamoPatterns.FindFile(GameIndex.Scan(temp.Path));

        Assert.Equal(Path.Combine(longest, OctocamoPatternFile.FileName), found);
    }

    [Fact]
    public void Patterns_that_arrive_after_the_view_was_left_are_not_shown() => Run(async (map, collision, files) =>
    {
        await MapFixture.Pump(map.SetCamoViewAsync(true));
        map.FindPatternFile = () => Path.Combine(files.RootPath, "patterns.slot");

        var showing = map.ShowCamoPatternsAsync(true);
        await MapFixture.Pump(map.SetCamoViewAsync(false));
        await MapFixture.Pump(showing);
        await MapFixture.Pump(map.SetCamoViewAsync(true));

        Assert.True(map.IsCamoCloth);
    });

    [Fact]
    public void Several_faces_offer_only_what_all_of_them_have() => Run(async (map, collision, files) =>
    {
        await MapFixture.Pump(map.SetCamoViewAsync(true));
        var faces = Faces(collision).Take(2).ToArray();
        var geometry = collision.GeomFile!;
        var stage = new OctocamoStage(
            geometry, WorkspacePath.Physical("/stage.octt"),
            new(OctocamoFixtures.Table([]), null));
        // The second block only knows one of the materials.
        var lists = stage.GetLists(faces[1].ParentPrim.ParentBlock!.Block)!;
        lists.Materials.Remove(Stone);
        IReadOnlyList<(CollisionGeoPrimViewModel Polygon, ushort Attribute)> changes = [];

        var camo = new OctocamoFacesViewModel(stage, null, faces, 2, set => changes = set, (_, _) => { });
        Assert.Equal([Soil], camo.Materials.Select(choice => choice.Hash));
        camo.Material = camo.Materials[0];

        // Each polygon gets the position of the material in its own list.
        Assert.Equal([OtherBit | GeoSurface.Pack(1, 0), OtherBit | GeoSurface.Pack(0, 0)],
            changes.Select(change => (int)change.Attribute));
    });

    [Fact]
    public void Shift_and_a_click_adds_a_face_and_takes_it_out_again() => Run(async (map, collision, files) =>
    {
        await MapFixture.Pump(map.SetCamoViewAsync(true));
        var control = ViewOfFaces(collision);
        void ShiftClick()
        {
            map.PointerPressed(new(600, 400), control, isShiftHeld: true);
            map.PointerReleased(new(600, 400), control, isShiftHeld: false);
        }

        ShiftClick();
        Assert.IsType<PrimEntity>(map.SelectedEntity);
        ShiftClick();
        Assert.Null(map.SelectedEntity);
    });

    [Fact]
    public void Shift_selects_faces_with_a_box_and_takes_one_out_with_a_click() => Run(async (map, collision, files) =>
    {
        await MapFixture.Pump(map.SetCamoViewAsync(true));
        var control = ViewOfFaces(collision);

        map.PointerPressed(new(0, 0), control, isShiftHeld: true);
        map.PointerReleased(new(1200, 800), control, isShiftHeld: false);
        Assert.Equal(2, Assert.IsType<CamoFacesEntity>(map.SelectedEntity).Faces.Count);

        map.PointerPressed(new(600, 400), control, isShiftHeld: true);
        map.PointerReleased(new(600, 400), control, isShiftHeld: false);
        // One face is left, which is shown the way a clicked face is.
        Assert.IsType<PrimEntity>(map.SelectedEntity);
    });

    [Fact]
    public void Box_selection_finds_triangles_behind_each_other_and_around_the_box()
    {
        Model3D Triangle(float depth, float size) => new()
        {
            Positions = [-size, -size, depth, size, -size, depth, 0, size, depth],
            Indices = [0, 1, 2]
        };
        // In the middle of a view of 200 by 200, the screen is from -1 to 1 in both directions.
        var view = new Size(200, 200);
        Model3D[] models = [Triangle(0, 0.5f), Triangle(0.5f, 50), Triangle(0, 0.01f)];

        var found = SelectionBoxPicker
            .FindTriangles(new Rect(60, 90, 20, 20), view, Matrix4.Identity, models)
            .Select(hit => hit.Model);

        Assert.Equal(models[..2], found);
    }

    private static CollisionGeoPrimViewModel[] Faces(CollisionEditorViewModel collision) => collision.Blocks
        .SelectMany(block => block.Prims)
        .SelectMany(prim => prim.Children)
        .Where(OctocamoStage.CanBeSampled)
        .ToArray();

    private static void Select(CollisionEditorViewModel collision, CollisionGeoPrimViewModel face) =>
        collision.Select(new CollisionSceneSelection(face.ParentPrim.ParentBlock, face.ParentPrim, face, null));

    /// <summary>Two faces of one mesh, which the player touches, with two materials and two colours to choose.</summary>
    private static byte[] Geometry()
    {
        var geometry = GeomFixtures.Load(GeomFixtures.Build(Endianness.Big, Mesh), Endianness.Big);
        foreach (var block in geometry.GeomRefBlocks.Values.Single())
        {
            var lists = new GeoMaterialHeader([Stone, Soil], [Green, Brown]);
            geometry.BlockMaterialData[block] = lists;
            // Only the last block of a mesh is followed by its lists.
            if (geometry.GeomRefBlockMaterial.ContainsKey(block))
            {
                geometry.GeomRefBlockMaterial[block] = lists;
            }
            foreach (var prim in geometry.BlockFaceData[block])
            {
                prim.Attribute |= GeoCollisionAttributes.Player;
                prim.Poly![0].Attribute = OtherBit;
            }
        }
        return GeomFixtures.Save(geometry, Endianness.Big);
    }

    /// <summary>A viewport of 1200 by 800 with the first block of faces in its middle.</summary>
    private static OpenGL3DControl ViewOfFaces(CollisionEditorViewModel collision)
    {
        var bounds = collision.FindBlockModel(Faces(collision)[0].ParentPrim.ParentBlock!)!.GetBoundingBox();
        var center = (bounds.Min + bounds.Max) / 2;
        var control = new OpenGL3DControl();
        control.Measure(new Size(1200, 800));
        control.Arrange(new Rect(0, 0, 1200, 800));
        control.Scene.Camera.Target = center;
        control.Scene.Camera.Position = center + new Vector3((bounds.Max - bounds.Min).Length * 3 + 10);
        // A viewport that is never drawn keeps a camera that sees next to nothing.
        control.Scene.Camera.Mode = ProjectionMode.Perspective;
        control.Scene.Camera.AspectRatio = 1.5f;
        control.Scene.Camera.NearPlane = 1;
        control.Scene.Camera.FarPlane = 10000000;
        return control;
    }

    private static void Run(
        Func<MapEditorViewModel, CollisionEditorViewModel, WorkspaceCatalog, Task> test) =>
        SingleThreadPump.Run(async () =>
        {
            using var temp = new TempDirectory();
            var folder = GameFixtures.WriteStage(temp, "stage",
                ("stage.geom", Geometry()),
                ("stage.octt", OctocamoFixtures.Table(
                    [(Stone, Leaves), (Soil, Leaves)], (Green, 0, 1, 0), (Brown, 0.5f, 0.3f, 0.1f))),
                // The registry of the first release, and the longer one of an update.
                ("cache.dar", GameFixtures.Dar(("list.octl", OctocamoFixtures.Registry([Leaves], [Stone, Soil])))),
                ("cache_013000.dar",
                    GameFixtures.Dar(("list.octl", OctocamoFixtures.Registry([Leaves, Bricks], [Stone, Soil])))),
                ("patterns.slot", OctocamoFixtures.PatternList(Leaves, Bricks)));
            var files = await GameFixtures.OpenAsync(folder);

            var host = new SceneHost();
            using var gcx = new GcxEditorViewModel(host);
            var collision = new CollisionEditorViewModel(host);
            using var map = new MapEditorViewModel(host, collision, gcx) { Files = files };
            collision.SetWorkspace(files);
            await MapFixture.Pump(collision.LoadFromWorkspacePathAsync(
                files.Snapshot!.WithExtension(".geom").Single().Path));
            map.Mode = EditorMode.Collision;
            await test(map, collision, files);
        });
}
