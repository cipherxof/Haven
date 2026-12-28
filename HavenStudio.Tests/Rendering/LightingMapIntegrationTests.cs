using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Rendering;
using HavenStudio.Editors;
using HavenStudio.Editors.Lighting;
using HavenStudio.Extensions;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Rendering;

public sealed class LightingMapIntegrationTests
{
    [Fact]
    public async Task Map_editor_discovers_lights_builds_outline_and_toggles_layer()
    {
        using var temp = new TempDirectory();
        var stagePath = temp.GetPath("mo_st01_d.lt2");
        var skyPath = temp.GetPath("mo_st01_sky_d.lt2");
        await File.WriteAllBytesAsync(stagePath, File.ReadAllBytes(FixturePath("mo_st01_d.lt2")));
        await File.WriteAllBytesAsync(skyPath, File.ReadAllBytes(FixturePath("mo_st01_sky_d.lt2")));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Little);
        await workspace.ScanAsync();
        var host = new SceneHost();
        var collision = new CollisionEditorViewModel(host);
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, collision, gcx);

        await map.DiscoverLightsAsync(workspace, "mo_st01");

        Assert.True(map.HasLights);
        Assert.Equal("mo_st01_d.lt2", map.PrimaryLightDocument!.DisplayName);
        Assert.Equal(2, map.LightDocuments.Count);
        var lights = map.Outline.Single(group => group.Layer == OutlineLayer.Lights);
        Assert.Equal(2, lights.Children.Count);
        var stage = Assert.IsType<LightFileOutline>(lights.Children[0]);
        Assert.Equal(82, stage.Children.Count);
        Assert.NotEmpty(host.GetLayerModels(SceneLayer.Lights));

        map.LightsVisible = false;
        Assert.All(host.GetLayerModels(SceneLayer.Lights), model => Assert.False(model.Visible));
        map.LightsVisible = true;
        Assert.Contains(host.GetLayerModels(SceneLayer.Lights), model => model.Visible);
    }

    [Fact]
    public async Task Map_editor_loads_real_n012a_lt3_without_detector_errors()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("n012a.lt3");
        await File.WriteAllBytesAsync(path, File.ReadAllBytes(FixturePath("n012a.lt3")));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Big);
        await workspace.ScanAsync();
        var host = new SceneHost();
        var collision = new CollisionEditorViewModel(host);
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, collision, gcx);

        await map.DiscoverLightsAsync(workspace, "n012a");

        Assert.True(map.HasLights);
        Assert.Equal(209, map.PrimaryLightDocument!.Document.Groups.Count);
        Assert.Empty(map.ManipulationStatus);
        Assert.NotEmpty(host.GetLayerModels(SceneLayer.Lights));
    }

    [Fact]
    public async Task Game_lighting_spatially_shades_stage_models_and_restores_baked_colors()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("n012a.lt3");
        await File.WriteAllBytesAsync(path, File.ReadAllBytes(FixturePath("n012a.lt3")));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Big);
        await workspace.ScanAsync();
        var host = new SceneHost();
        var collision = new CollisionEditorViewModel(host);
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, collision, gcx);
        var bakedColors = new[] { 0.25f, 0.25f, 0.25f, 0.6f };
        var stageModel = new Model3D
        {
            Positions = [0, 0, 0],
            Colors = (float[])bakedColors.Clone(),
            VertexCount = 1
        };
        LightVertexBaker.Register(stageModel, [0, 1, 0], bakedColors);
        host.ReplaceLayer(SceneLayer.VisualModels, [stageModel]);
        await map.DiscoverLightsAsync(workspace, "n012a");

        map.GameLightingEnabled = true;
        await map.LightingUpdateTask;

        Assert.False(bakedColors.SequenceEqual(stageModel.Colors));
        Assert.Equal(0.6f, stageModel.Colors[3]);

        map.GameLightingEnabled = false;

        Assert.Equal(bakedColors, stageModel.Colors);
    }

    [Fact]
    public async Task Game_lighting_of_an_lt3_file_lights_stage_meshes_and_follows_moved_objects()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("n012a.lt3");
        await File.WriteAllBytesAsync(path, File.ReadAllBytes(FixturePath("n012a.lt3")));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Big);
        await workspace.ScanAsync();
        var host = new SceneHost();
        var collision = new CollisionEditorViewModel(host);
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, collision, gcx);
        var mesh = new StageMesh
        {
            VertexCount = 1,
            Positions = [0, 0, 0],
            Normals = [0, 1, 0],
            Tangents = [1, 0, 0],
            TakesStageLights = true
        };
        host.ReplaceLayer(SceneLayer.VisualModels, [new Model3D { Positions = [0, 0, 0], VertexCount = 1, StageMesh = mesh }]);
        await map.DiscoverLightsAsync(workspace, "n012a");
        Assert.False(map.HasExposure);

        map.GameLightingEnabled = true;
        await map.LightingUpdateTask;

        Assert.NotNull(mesh.Light);
        Assert.NotNull(host.Scene.StageLook);
        Assert.True(map.HasExposure);
        map.LockExposure = true;
        Assert.True(host.Scene.LockExposure);
        Assert.False(map.HasFog);

        // An edit of the lights bakes again, and the picture keeps its look meanwhile.
        var version = mesh.LightVersion;
        map.PrimaryLightDocument!.MarkDirty();
        Assert.NotNull(host.Scene.StageLook);
        await map.LightingUpdateTask;
        Assert.True(mesh.LightVersion > version);

        map.GameLightingEnabled = false;
        Assert.Null(host.Scene.StageLook);
        Assert.False(map.HasExposure);
    }

    [Fact]
    public async Task Parts_of_the_look_are_shown_alone_and_only_the_light_needs_an_lt3_file()
    {
        using var temp = new TempDirectory();
        var host = new SceneHost();
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, new CollisionEditorViewModel(host), gcx);
        var mesh = new StageMesh
        {
            VertexCount = 1,
            Positions = [0, 0, 0],
            Normals = [0, 1, 0],
            Tangents = [1, 0, 0],
            TakesStageLights = true
        };
        host.ReplaceLayer(SceneLayer.VisualModels, [new Model3D { Positions = [0, 0, 0], VertexCount = 1, StageMesh = mesh }]);
        Assert.DoesNotContain(map.InspectionViews, view => view.Shading == ViewportShading.Light);

        map.IsInspecting = true;
        Assert.Equal((ViewportShading.Textures, StageView.Textures), (map.Shading, host.Scene.StageLook!.View));
        map.Shading = ViewportShading.Normals;
        Assert.Equal(StageView.Normals, host.Scene.StageLook!.View);
        Assert.Equal("Normals", map.InspectionView!.Name);
        // Nothing here has a brightness that could be locked.
        Assert.False(map.HasExposure);
        Assert.False(map.GameLightingEnabled);
        Assert.Null(mesh.Light);

        File.WriteAllBytes(temp.GetPath("n012a.lt3"), File.ReadAllBytes(FixturePath("n012a.lt3")));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Big);
        await workspace.ScanAsync();
        await map.DiscoverLightsAsync(workspace, "n012a");
        await map.LightingUpdateTask;
        Assert.Equal(StageView.Normals, host.Scene.StageLook!.View);

        map.InspectionView = map.InspectionViews.Single(view => view.Shading == ViewportShading.Light);
        await map.LightingUpdateTask;
        Assert.Equal(StageView.Light, host.Scene.StageLook!.View);
        Assert.NotNull(mesh.Light);
        Assert.True(map.HasExposure);

        map.Shading = ViewportShading.GameLighting;
        await map.LightingUpdateTask;
        Assert.Equal(StageView.Game, host.Scene.StageLook!.View);
        Assert.False(map.IsInspecting);

        // The last view comes back.
        map.IsInspecting = true;
        Assert.Equal(ViewportShading.Light, map.Shading);
        map.Shading = ViewportShading.Wireframe;
        Assert.Null(host.Scene.StageLook);
        Assert.Equal(ViewportShading.Wireframe, map.Shading);
        // The baked light would hide the colors that are painted on the model.
        map.Shading = ViewportShading.VertexColors;
        Assert.Null(mesh.Light);
        map.Shading = ViewportShading.Shaded;
        Assert.Null(host.Scene.StageLook);
    }

    [Fact]
    public void Fog_of_the_script_can_be_hidden() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        File.WriteAllBytes(temp.GetPath("n012a.lt3"), File.ReadAllBytes(FixturePath("n012a.lt3")));
        File.WriteAllBytes(temp.GetPath("scenerio.gcx"), MapFixture.Compile("""
            main {
                command [dde914] \
                    -near 10000 \
                    -far 90000
            }
            """));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Big);
        var files = await workspace.ScanAsync();
        var host = new SceneHost();
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, new CollisionEditorViewModel(host), gcx);
        gcx.SetWorkspace(workspace, files);
        await MapFixture.Pump(gcx.LoadFromWorkspacePathAsync(files.WithExtension(".gcx").Single().Path));
        var mesh = new StageMesh { VertexCount = 1, Positions = [0, 0, 0], Normals = [0, 1, 0], Tangents = [1, 0, 0] };
        host.ReplaceLayer(SceneLayer.VisualModels, [new Model3D { Positions = [0, 0, 0], VertexCount = 1, StageMesh = mesh }]);
        await MapFixture.Pump(map.DiscoverLightsAsync(workspace, "n012a"));
        Assert.False(map.HasFog);

        map.GameLightingEnabled = true;
        await MapFixture.Pump(map.LightingUpdateTask);
        Assert.True(map.HasFog);
        Assert.Equal(90000, host.Scene.StageLook!.Fog!.Far);

        map.ShowFog = false;
        Assert.Null(host.Scene.StageLook!.Fog);
        Assert.True(map.HasFog);
        map.ShowFog = true;
        Assert.NotNull(host.Scene.StageLook!.Fog);
    });

    [Fact]
    public async Task Selected_light_visual_includes_group_bounds_and_uses_local_marker_coordinates()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("sample.lt2");
        File.WriteAllBytes(path, File.ReadAllBytes(FixturePath("mo_st01_d.lt2")));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Little);
        await workspace.ScanAsync();
        var session = LitDocumentSession.Load(workspace, WorkspacePath.Physical(path));
        var pointGroupIndex = session.Document.Groups.FindIndex(group => group.Type == 1);
        var entity = new LightEntity(session, pointGroupIndex, 0, "point");

        var models = LightSceneBuilder.BuildEntity(entity, includeGroupBounds: true);

        Assert.Contains(models, model => model.Name == "light group bounds");
        Assert.All(models, model => Assert.Equal(entity.GetPosition()!.Value, model.Position));
    }

    [Fact]
    public async Task Line_light_marker_uses_normalized_direction_instead_of_aiming_at_world_origin()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("n012a.lt3");
        await File.WriteAllBytesAsync(path, File.ReadAllBytes(FixturePath("n012a.lt3")));
        var workspace = new WorkspaceCatalog(temp.Path, Endianness.Big);
        await workspace.ScanAsync();
        var session = LitDocumentSession.Load(workspace, WorkspacePath.Physical(path));
        var groupIndex = session.Document.Groups.FindIndex(group => group.Type == 4);
        var entity = new LightEntity(session, groupIndex, 0, "line");

        var marker = Assert.Single(LightSceneBuilder.BuildEntity(entity, includeGroupBounds: false),
            model => model.Name == "line light");
        var bounds = marker.GetBoundingBox();

        Assert.True(bounds.Max.X < -50_000);
        Assert.True(bounds.Max.Z < -100_000);
    }

    private static string FixturePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", name);
}
