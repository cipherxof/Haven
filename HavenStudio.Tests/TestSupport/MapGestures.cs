using Avalonia3DControl;
using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using HavenStudio.Extensions;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.TestSupport;

/// <summary>What a user does with the pointer in the map editor, and what is on the map then.</summary>
internal static class MapGestures
{
    public static IReadOnlyList<PlacementEntity> Objects(MapEditorViewModel map) =>
        map.Outline.Single(group => group.Layer == OutlineLayer.Placements).Children.Cast<PlacementEntity>().ToArray();

    public static PlacementEntity Object(MapEditorViewModel map, float x) =>
        Objects(map).Single(entity => entity.PositionX == x);

    public static IEnumerable<LightEntity> Lights(MapEditorViewModel map) => map.Outline
        .Single(group => group.Layer == OutlineLayer.Lights).Children
        .OfType<LightFileOutline>().SelectMany(file => file.Children)
        .OfType<LightGroupOutline>().SelectMany(group => group.Children)
        .Cast<LightEntity>();

    /// <summary>Opens the light file of the tests in the map.</summary>
    public static async Task OpenLightsAsync(MapEditorViewModel map, string folder)
    {
        File.Copy(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", "mo_st01_d.lt2"),
            Path.Combine(folder, "mo_st01_d.lt2"));
        var workspace = new WorkspaceCatalog(folder, Endianness.Little);
        await workspace.ScanAsync();
        await MapFixture.Pump(map.DiscoverLightsAsync(workspace, "mo_st01"));
        map.LightsVisible = true;
    }

    /// <summary>A viewport that looks at a point from above.</summary>
    public static OpenGL3DControl CreateViewport(Vector3 target)
    {
        var control = new OpenGL3DControl();
        control.Measure(new Avalonia.Size(1200, 800));
        control.Arrange(new Avalonia.Rect(0, 0, 1200, 800));
        control.Scene.Camera.Position = target + new Vector3(3000, 4000, 6000);
        control.Scene.Camera.Target = target;
        return control;
    }

    public static Avalonia.Point PointAt(OpenGL3DControl control, Vector3 place) => ScreenProjection.Project(
        control.Scene.Camera.GetViewMatrix() * control.Scene.Camera.GetProjectionMatrix(), control.Bounds.Size, place)!.Value;

    /// <summary>Drags an arrow of the gizmo by a part of its length.</summary>
    public static void DragArrow(MapEditorViewModel map, OpenGL3DControl control, MapDragAxis axis, bool isCopyHeld = false)
    {
        var arrow = map.GetGizmo(control)!.Arrows.Single(arrow => arrow.Axis == axis);
        var grab = arrow.Start + (arrow.Tip - arrow.Start) * 0.9;
        var end = grab + (arrow.Tip - arrow.Start) * 0.7;
        map.PointerPressed(grab, control, isCopyHeld: isCopyHeld);
        Assert.Equal(axis, map.ActiveHandle);
        map.PointerMoved(end, control, isShiftHeld: false);
        map.PointerReleased(end, control, isShiftHeld: false);
    }
}
