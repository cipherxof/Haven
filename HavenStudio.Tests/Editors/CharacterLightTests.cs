using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Editors;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

/// <summary>The boxes that say how characters and objects are lit.</summary>
public sealed class CharacterLightTests
{
    [Fact]
    public void Every_edit_keeps_the_bounds_right_and_can_be_undone_byte_for_byte() => Run((map, file) =>
    {
        var original = file.ToArray();
        // One of several in a group, and turned, so that both bounds have to be calculated.
        var light = Characters(map).First(light => light.Group!.Lights.Count > 1 && MathF.Abs(light.TurnY) > 5);
        var edits = new Action[]
        {
            () => light.PositionX += 90_000,
            () => light.SizeY = 5000,
            () => light.TurnY = 12.5f,
            () => light.FadeMaxX = 3000,
            () => light.FadeMinZ = 0,
            () => light.DirectionX = 0.5f,
            () => light.ColorR = 200,
            () => light.AmbientB = 100,
            () => light.Layer = 6
        };
        foreach (var edit in edits)
        {
            var before = file.ToArray();
            edit();
            Assert.NotEqual(before, file.ToArray());
            AssertBounds(light);
            map.Undo();
            Assert.Equal(before, file.ToArray());
            map.Redo();
        }
        Assert.Equal((5000f, 12.5f, 3000f, 0f), (light.SizeY, light.TurnY, light.FadeMaxX, light.FadeMinZ));
        Assert.Equal((200, 100, 6), (light.ColorR, light.AmbientB, light.Layer));
        Assert.True(float.IsInfinity(light.Area!.Value.FadeMin.Z));

        while (map.CanUndo)
        {
            map.Undo();
        }
        Assert.Equal(original, file.ToArray());
        return Task.CompletedTask;
    });

    [Fact]
    public void Leaving_a_field_does_not_change_the_box() => Run((map, file) =>
    {
        var original = file.ToArray();
        foreach (var light in Characters(map))
        {
            (light.SizeX, light.SizeY, light.SizeZ) = (light.SizeX, light.SizeY, light.SizeZ);
            (light.TurnX, light.TurnY, light.TurnZ) = (light.TurnX, light.TurnY, light.TurnZ);
            (light.FadeMinX, light.FadeMinY, light.FadeMinZ) = (light.FadeMinX, light.FadeMinY, light.FadeMinZ);
            (light.FadeMaxX, light.FadeMaxY, light.FadeMaxZ) = (light.FadeMaxX, light.FadeMaxY, light.FadeMaxZ);
            (light.PositionX, light.Layer) = (light.PositionX, light.Layer);
        }
        Assert.False(map.CanUndo);
        Assert.Equal(original, file.ToArray());
        return Task.CompletedTask;
    });

    [Fact]
    public void A_box_is_moved_and_turned_with_its_handles() => Run((map, file) =>
    {
        var original = file.ToArray();
        var light = Characters(map).First(light => MathF.Abs(light.TurnY) > 5 && MathF.Abs(light.DirectionX) > 0.1f);
        var (record, axes) = (light.Light, light.Area!.Value.Axes);
        var (place, direction) = (light.GetPosition()!.Value, light.GetDirection()!.Value.Xyz);
        map.SelectedOutlineItem = light;
        var control = CreateViewport(place);

        var end = HoldRing(map, control, MapDragAxis.TurnY, 90);
        map.PointerReleased(end, control, isShiftHeld: true);

        light = Characters(map).Single(entity => entity.Light == record);
        var quarter = Matrix3.CreateRotationY(MathF.PI / 2);
        Assert.Equal(place, light.GetPosition());
        Assert.InRange((light.GetDirection()!.Value.Xyz - direction * quarter).Length, 0, 0.001f);
        Assert.InRange((light.Area!.Value.Axes.Row0 - (axes * quarter).Row0).Length, 0, 0.001f);
        AssertBounds(light);
        map.Undo();
        Assert.Equal(original, file.ToArray());

        map.SelectedOutlineItem = Characters(map).Single(entity => entity.Light == record);
        DragArrow(map, control, MapDragAxis.X);
        light = Characters(map).Single(entity => entity.Light == record);
        Assert.NotEqual(place.X, light.PositionX);
        Assert.Equal((place.Y, place.Z), (light.PositionY, light.PositionZ));
        AssertBounds(light);
        map.Undo();
        Assert.Equal(original, file.ToArray());
        Assert.False(map.CanUndo);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_new_box_changes_nothing_until_it_is_edited() => Run((map, file) =>
    {
        var original = file.ToArray();
        var below = Characters(map).First(light => light.Layer == 2 && light.Area!.Value.GetStrength(light.GetPosition()!.Value) == 1);
        var place = below.GetPosition()!.Value;
        var before = CharacterLightSampler.Sample([file], place, new())!;

        map.AddLightGroup(64, place);

        var added = Assert.IsType<LitCharacterLight>(file.Groups[^1].Lights.Single());
        Assert.True(file.Groups[^1].Pad > 2);
        var after = CharacterLightSampler.Sample([file], place, new())!;
        Assert.InRange((after.FrontColor - before.FrontColor).Length, 0, 0.005f);
        Assert.InRange((after.BackColor - before.BackColor).Length, 0, 0.005f);
        Assert.InRange((after.Direction - before.Direction).Length, 0, 0.001f);
        using var stream = new MemoryStream(file.ToArray());
        Assert.Equal(added.Area, Assert.IsType<LitCharacterLight>(LitFile.Read(stream).Groups[^1].Lights.Single()).Area);

        map.Undo();
        Assert.Equal(original, file.ToArray());
        return Task.CompletedTask;
    });

    [Fact]
    public void Boxes_are_added_on_the_ground_and_selected() => Run((map, file) =>
    {
        map.AddCharacterLight();

        var light = Assert.IsType<LightEntity>(map.SelectedOutlineItem);
        Assert.Same(file.Groups[^1].Lights.Single(), light.Light);
        Assert.Equal((4000f, 2800f, 0f), (light.SizeX, light.SizeY, light.FadeMinY));

        map.AddLightToSelectedGroup();
        Assert.Equal(2, file.Groups[^1].Lights.Count);
        Assert.False(map.HasLightBoundsWarning);
        return Task.CompletedTask;
    });

    [Fact]
    public void Copies_stay_in_their_layer() => Run(async (map, file) =>
    {
        var original = file.ToArray();
        var light = Characters(map).First(light => light.Layer == 2);
        var count = light.Group!.Lights.Count;
        map.SelectedOutlineItem = light;
        await map.DuplicateSelectedAsync();
        var copy = Assert.IsType<LightEntity>(map.SelectedOutlineItem);
        Assert.Equal((2, count + 1), (copy.Layer, copy.Group!.Lights.Count));
        AssertBounds(copy);
        map.Undo();
        Assert.Equal(original, file.ToArray());

        map.SelectedOutlineItem = Characters(map).First(light => light.Layer == 2);
        var clip = map.CopySelected()!;
        // Without the original, the copy gets a group of its own.
        map.DeleteSelectedLight();
        await map.PasteAsync(clip, new Vector3(1000, 2000, 3000), null, []);
        Assert.False(map.HasNotice, map.Notice);
        Assert.Equal((2u, 64u), (file.Groups[^1].Pad, file.Groups[^1].Kind));
        AssertBounds(Characters(map).Last());
    });

    [Fact]
    public void Light_files_without_boxes_get_none() => Run((map, file) =>
    {
        var count = file.Groups.Count;
        Assert.False(map.CanAddCharacterLight);
        map.AddCharacterLight();
        map.AddLightGroup(64, Vector3.Zero);
        Assert.Equal(count, file.Groups.Count);
        return Task.CompletedTask;
    }, "mo_st01_d.lt2");

    [Fact]
    public void The_ball_has_the_light_and_a_selected_box_shows_its_size() => Run((map, _) =>
    {
        var light = Characters(map).First(light => MathF.Abs(light.TurnY) > 5);
        var ball = Assert.Single(light.Models);
        Assert.Equal((light.GetPosition()!.Value, StageShader.Object), (ball.Position, ball.StageMaterial!.Shader));
        Assert.True(Brightness(ball, -light.GetDirection()!.Value.Xyz) > Brightness(ball, light.GetDirection()!.Value.Xyz));

        map.SelectedOutlineItem = light;
        light = Assert.IsType<LightEntity>(map.SelectedOutlineItem);
        var fade = Assert.Single(light.Models, model => model.Name == "character light fade");
        var (min, max) = fade.GetBoundingBox();
        var area = light.Area!.Value;
        Assert.InRange((min - area.BoundsMin.Xyz).Length + (max - area.BoundsMax.Xyz).Length, 0, 3);
        // What stands in the box can still be clicked.
        Assert.True(fade.IsDecoration);
        Assert.False(light.Models[0].IsDecoration);
        return Task.CompletedTask;

        static float Brightness(Model3D ball, Vector3 side) => Enumerable.Range(0, ball.VertexCount)
            .Select(index => (
                Normal: Vector3.TransformNormal(
                    new(ball.Positions[index * 3], ball.Positions[index * 3 + 1], ball.Positions[index * 3 + 2]), ball.GetModelMatrix()),
                Color: ball.Colors[index * 4]))
            .MaxBy(vertex => Vector3.Dot(vertex.Normal, side)).Color;
    });

    private static IEnumerable<LightEntity> Characters(MapEditorViewModel map) => Lights(map).Where(light => light.IsCharacterLight);

    private static void AssertBounds(LightEntity light)
    {
        var (area, group) = (light.Area!.Value, light.Group!);
        var fitted = area.WithBounds();
        Assert.InRange((area.BoundsMin - fitted.BoundsMin).Length + (area.BoundsMax - fitted.BoundsMax).Length, 0, 0.2f);
        var areas = group.Lights.Cast<LitCharacterLight>().Select(other => other.Area).ToArray();
        Assert.Equal(areas.Select(other => other.BoundsMin.Xyz).Aggregate(Vector3.ComponentMin), group.BoundsMin.Xyz);
        Assert.Equal(areas.Select(other => other.BoundsMax.Xyz).Aggregate(Vector3.ComponentMax), group.BoundsMax.Xyz);
    }

    private static void Run(Func<MapEditorViewModel, LitFile, Task> test, string fixture = "n012a.lt3") => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var host = new SceneHost();
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, new CollisionEditorViewModel(host), gcx);
        await OpenLightsAsync(map, temp.Path, fixture);
        await test(map, map.PrimaryLightDocument!.Document);
    });
}
