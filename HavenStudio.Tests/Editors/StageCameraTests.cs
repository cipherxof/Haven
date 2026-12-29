using Avalonia3DControl.Core;
using Avalonia3DControl.Core.Cameras;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using HavenStudio.Rendering;
using HavenStudio.Services.Scripting;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

public sealed class StageCameraTests
{
    private const string First = "-37687 3334 -2922 -30241 1530 -5226 160";
    private const string Second = "4312 3630 208 12104 1816 260 200";

    private static readonly StageCamera FirstCamera = new(new(-37687, 3334, -2922), new(-30241, 1530, -5226), 160);
    private static readonly StageCamera SecondCamera = new(new(4312, 3630, 208), new(12104, 1816, 260), 200);

    [Theory]
    [InlineData($"-points {First} {Second}")]
    // A list that was made shorter by filling its end, as in n020a.
    [InlineData($"-points {First} {Second} ; ; ; ; ; ;")]
    // The size of the option is too small, so its last number is behind it, as in n024a.
    [InlineData($"-points {First} 4312 3630 208 12104 1816 260 \\\n        != 200")]
    // Numbers in a longer form than they need, as in n023a.
    [InlineData($"-points -37687 3334:s32 -2922:s32 -30241 1530 -5226 160 {Second}")]
    public void The_cameras_of_all_maps_can_be_read_and_changed(string points)
    {
        var document = ScriptText.Compile(Stage(points));
        var script = Read(document);
        var list = StageCameraList.Find(script)!;
        Assert.Equal([FirstCamera, SecondCamera], list.Cameras);

        var moved = SecondCamera.MoveTo(new Vector3(70000, 1, -2));
        document.MainScript = new GcxScript(GcxScriptSplicer.ReplaceCommands(
            document.MainScript.Bytes,
            new Dictionary<int, GclNode> { [list.Command.Node.Offset] = list.Write([FirstCamera, moved, SecondCamera]) }));

        var changed = Read(document);
        Assert.Equal([FirstCamera, moved, SecondCamera], StageCameraList.Find(changed)!.Cameras);
        // Nothing else in the script is touched.
        Assert.Equal(
            script.Commands.Where(command => command.Kind != StageCameraList.CommandKind).Select(Describe),
            changed.Commands.Where(command => command.Kind != StageCameraList.CommandKind).Select(Describe));
    }

    [Theory]
    [InlineData("-points $arg1 1 2 3 4 5 6")]
    [InlineData("-other 1")]
    public void A_list_that_is_not_made_of_numbers_is_left_alone(string points) =>
        Assert.Null(StageCameraList.Find(ScriptText.Read(Stage(points))));

    [Fact]
    public void The_game_uses_no_more_than_32_cameras()
    {
        var script = ScriptText.Read(Stage("-points " + string.Join(' ', Enumerable.Repeat(First, 40))));

        Assert.Equal(32, StageCameraList.Find(script)!.Cameras.Count);
    }

    [Theory]
    [InlineData(200, 53)]
    [InlineData(160, 64)]
    [InlineData(100, 90)]
    public void The_zoom_says_how_wide_the_picture_is(int zoom, int angle) =>
        Assert.Equal(angle, (FirstCamera with { Zoom = zoom }).Angle);

    [Fact]
    public void Turning_and_moving_keep_the_rest()
    {
        AssertSameDirection(FirstCamera.Direction, FirstCamera.TurnTo(FirstCamera.Rotation).Direction);

        var moved = FirstCamera.MoveTo(new Vector3(5.4f, -2.6f, 0));
        Assert.Equal(new Vector3i(5, -3, 0), moved.Position);
        Assert.Equal(FirstCamera.Direction, moved.Direction);

        var turned = FirstCamera.TurnTo(new Vector3(0, MathF.PI / 2, 0));
        Assert.Equal(FirstCamera.Position, turned.Position);
        AssertSameDirection(Vector3.UnitX, turned.Direction);
        // A target right at the camera leaves enough room for an exact direction.
        AssertSameDirection(
            Vector3.Normalize(new Vector3(1, 2, 3)),
            new StageCamera(new(9, 9, 9), new(9, 9, 9), 200).LookAlong(new Vector3(9), new Vector3(1, 2, 3).Normalized()).Direction);
    }

    [Theory]
    [InlineData(16f / 9)]
    [InlineData(3f)]
    [InlineData(1f)]
    public void The_whole_picture_fits_into_the_viewport(float aspect)
    {
        var scene = new Scene3D();
        var viewer = new EditorCameraController(scene) { FramedView = SecondCamera.ViewSize };

        viewer.UpdateCamera(aspect);

        var height = MathF.Tan(scene.Camera.FieldOfView / 2);
        Assert.True(height >= SecondCamera.ViewSize.Y - 0.0001f);
        Assert.True(height * aspect >= SecondCamera.ViewSize.X - 0.0001f);
        // It fills one of the two sides.
        Assert.True(
            MathF.Abs(height - SecondCamera.ViewSize.Y) < 0.0001f ||
            MathF.Abs(height * aspect - SecondCamera.ViewSize.X) < 0.0001f);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(400, false)]
    [InlineData(600, true)]
    [InlineData(50000, true)]
    public void The_marker_does_not_cover_the_view_of_someone_inside_it(float distance, bool isShown)
    {
        var viewer = new Camera { Position = SecondCamera.Position + new Vector3(0, distance, 0) };
        var marker = new CameraMarker(viewer, SecondCamera);

        var (min, max) = marker.GetBoundingBox();

        // The viewport shows nothing that is closer than 10.
        Assert.Equal(isShown, (max - min).Length > 10);
    }

    [Fact]
    public void Cameras_are_edited_with_undo() => RunMap((map, script) =>
    {
        var original = script.CopyDocument();
        var cameras = Cameras(map);
        Assert.Equal([FirstCamera, SecondCamera], cameras.Select(camera => camera.Camera));

        map.SelectedOutlineItem = cameras[1];
        cameras[1].PositionY = 5000;
        Assert.Equal(new Vector3i(12104, 3186, 260), cameras[1].Camera.Target);
        cameras[1].Zoom = 120;
        cameras[1].TargetX = 0;
        Assert.True(script.IsDirty);
        Assert.Same(cameras[1], map.SelectedEntity);
        Assert.Equal([false, true], cameras.Select(camera => camera.Marker.IsSelected));
        Assert.Equal(new StageCamera(new(4312, 5000, 208), new(0, 3186, 260), 120), Stored(script)[1]);
        Assert.Equal((Vector3)cameras[1].Camera.Position, cameras[1].Marker.Position);

        map.Undo();
        map.Undo();
        map.Undo();
        Assert.Equal(original, script.CopyDocument());
        Assert.Equal(SecondCamera, cameras[1].Camera);
        Assert.False(map.CanUndo);
        // The same value again is no edit.
        cameras[1].Zoom = 200;
        Assert.False(map.CanUndo);
        map.Redo();
        Assert.Equal(5000, cameras[1].PositionY);
    });

    [Fact]
    public void Cameras_can_be_added_and_deleted_but_one_stays() => RunMap((map, script) =>
    {
        var original = script.CopyDocument();
        map.AddCamera();
        Assert.Equal(3, Stored(script).Count);
        Assert.Same(Cameras(map)[2], map.ViewedCamera);
        Assert.Equal("Camera 3 of 3", map.ViewedCameraText);
        map.StepCamera(1);
        Assert.Same(Cameras(map)[0], map.SelectedEntity);

        map.DeleteSelected();
        Assert.False(map.IsCameraView);
        Assert.Equal(SecondCamera, Stored(script)[0]);
        map.SelectedOutlineItem = Cameras(map)[1];
        map.DeleteSelected();
        map.SelectedOutlineItem = Cameras(map)[0];
        map.DeleteSelected();
        Assert.Equal([SecondCamera], Stored(script));
        Assert.Contains("at least one", map.ManipulationStatus);

        while (map.CanUndo)
        {
            map.Undo();
        }
        Assert.Equal(original, script.CopyDocument());
        Assert.Equal(2, Cameras(map).Count);
    });

    [Fact]
    public void A_camera_can_be_set_to_the_current_view_without_looking_through_it() => RunMap((map, script) =>
    {
        // A new camera has the current view too.
        map.AddCamera();
        var view = Stored(script)[2];
        map.CloseCameraView();
        var camera = Cameras(map)[0];
        map.SelectedOutlineItem = camera;

        map.SetToCurrentView(camera);

        var stored = Stored(script);
        Assert.Equal(view.Position, stored[0].Position);
        AssertSameDirection(view.Direction, stored[0].Direction);
        Assert.Equal(FirstCamera.Zoom, stored[0].Zoom);
        Assert.Equal([SecondCamera, view], stored.Skip(1));
        Assert.False(map.IsCameraView);
        Assert.Same(camera, map.SelectedEntity);

        map.Undo();
        Assert.Equal([FirstCamera, SecondCamera, view], Stored(script));
    });

    [Fact]
    public void Cameras_are_hidden_until_someone_shows_or_adds_one() => RunMap((map, _) =>
    {
        foreach (var mode in new[] { EditorMode.Scene, EditorMode.Collision, EditorMode.Lighting, EditorMode.Navigation })
        {
            map.Mode = mode;
            Assert.False(map.CamerasVisible);
        }
        map.Mode = EditorMode.Scene;

        map.LookThrough(Cameras(map)[0]);
        map.CloseCameraView();
        Assert.False(map.CamerasVisible);

        map.AddCamera();
        Assert.False(map.CamerasVisible);
        map.CloseCameraView();
        Assert.True(map.CamerasVisible);
    });

    [Fact]
    public void A_copy_of_a_hidden_camera_is_shown() => RunMap((map, script) =>
    {
        map.SelectedOutlineItem = Cameras(map)[0];
        Assert.False(map.CamerasVisible);

        // A camera is copied right away. Only models have to be loaded.
        Assert.True(map.DuplicateSelectedAsync().IsCompletedSuccessfully);

        Assert.Equal(3, Stored(script).Count);
        Assert.True(map.CamerasVisible);
    });

    [Fact]
    public void Undoing_a_camera_that_is_looked_through_closes_its_view() => RunMap((map, _) =>
    {
        map.AddCamera();
        Assert.False(map.CamerasVisible);

        map.Undo();

        Assert.False(map.IsCameraView);
        Assert.Null(map.SelectedEntity);
        Assert.True(map.CamerasVisible);
    });

    private static void RunMap(Action<MapEditorViewModel, GcxEditorViewModel> test) =>
        MapFixture.Run(Stage($"-points {First} {Second}"), GeomFixtures.Build(EndianBinaryReader.DefaultEndianness), (map, script, _) =>
        {
            test(map, script);
            return Task.CompletedTask;
        });

    private static List<CameraEntity> Cameras(MapEditorViewModel map) =>
        map.Outline.Single(group => group.Layer == OutlineLayer.Cameras).Children.Cast<CameraEntity>().ToList();

    private static IReadOnlyList<StageCamera> Stored(GcxEditorViewModel script) =>
        StageCameraList.Find(Read(GcxFile.Read(new MemoryStream(script.CopyDocument()))))!.Cameras;

    private static string Stage(string points) =>
        // With an object, because a stage tells about its script in another way when it has models to load.
        $"main {{\n    chara [07a516] [222222] -model crate -pos 1 2 3\n    chara [c2c7a0] [1e9a9a] \\\n        {points}\n    chara 6\n}}";

    private static StageScript Read(Gcx document) => StageScript.Read(document, GclLanguageStore.Current.Names);

    private static string Describe(ScriptCommand command) =>
        $"{command.Kind:X} {string.Join(' ', command.Node.Body.Select(part => $"{part.Kind}{part.Value}"))}";

    private static void AssertSameDirection(Vector3 expected, Vector3 actual) =>
        Assert.True((expected - actual).Length < 0.001f, $"{expected} and {actual}");
}
