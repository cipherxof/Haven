using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapGestures;

namespace HavenStudio.Tests.Editors;

public sealed class LightSelectionTests
{
    [Fact]
    public void The_selection_stays_on_its_light_when_others_come_and_go() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var host = new SceneHost();
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, new CollisionEditorViewModel(host), gcx);
        await OpenLightsAsync(map, temp.Path);
        var file = map.PrimaryLightDocument!.Document;
        // The window asks for the handles whenever something changes.
        var control = CreateViewport(Vector3.Zero);
        map.PropertyChanged += (_, _) => map.GetGizmo(control);

        map.AddLightGroup();
        var added = file.Groups[^1].Lights.Single();
        map.SelectedOutlineItem = Lights(map).Single(light => light.Light == added);
        map.Undo();
        Assert.False(map.HasSelection);

        var group = file.Groups.First(group => group.Lights.Count > 1);
        var (first, last) = (group.Lights[0], group.Lights[^1]);
        map.SelectedOutlineItem = Lights(map).Single(light => light.Light == first);
        map.DeleteSelectedLight();
        map.SelectedOutlineItem = Lights(map).Single(light => light.Light == last);
        map.Undo();
        Assert.Same(last, Assert.IsType<LightEntity>(map.SelectedEntity).Light);
        map.Redo();
        Assert.Same(last, Assert.IsType<LightEntity>(map.SelectedEntity).Light);
    });
}
