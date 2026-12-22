using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

/// <summary>Adding models from the prefab tray to the script of a stage.</summary>
public sealed class PlacingTests
{
    [Fact]
    public void A_placed_model_is_selected_and_can_be_moved_and_undone() => Run(async (map, gcx) =>
    {
        var before = gcx.CopyDocument();
        Assert.True(await Pump(map.PlaceModelAsync(
            GameFixtures.Hash("crate"), "crate", new Vector3(100.4f, 20, -300), "proc1")));

        var placed = Assert.IsType<PlacementEntity>(map.SelectedEntity);
        Assert.Equal(new Vector3(100, 20, -300), placed.Placement.Position);
        Assert.Equal("proc1", placed.Placement.Binding?.ScriptName);
        await Pump(gcx.Text.RefreshAsync());
        var text = gcx.Text.Script.Text;
        var offset = Assert.IsType<int>(map.FindLastPlaced(text));
        Assert.Contains("NewPutObject", text[offset..].Split('\n')[0]);
        Assert.Equal(offset, map.FindLastPlaced(text.Replace("[6a92eb]", "crate")));
        Assert.Equal(offset, map.FindLastPlaced(text.Replace("[6a92eb]", "[6A92EB/Crate]")));
        Assert.Null(map.FindLastPlaced(text.Replace("[6a92eb]", "barrel")));

        placed.PositionX += 50;
        Assert.Equal("Undo move placement (Ctrl+Z)", map.UndoToolTip);
        await Pump(gcx.Text.RefreshAsync());
        Assert.NotNull(map.FindLastPlaced(gcx.Text.Script.Text));
        map.Undo();
        Assert.Equal("Undo place crate (Ctrl+Z)", map.UndoToolTip);
        map.Undo();
        Assert.Equal(before, gcx.CopyDocument());
        Assert.False(map.HasNotice, map.Notice);
    });

    [Fact]
    public void Undo_does_not_overwrite_a_script_that_was_edited_since() => Run(async (map, gcx) =>
    {
        await Pump(map.PlaceModelAsync(GameFixtures.Hash("crate"), "crate", Vector3.Zero, "proc1"));
        await Pump(gcx.Text.RefreshAsync());
        gcx.Text.Script.Insert(0, "// changed\n");
        var edited = gcx.CopyDocument();

        map.Undo();

        Assert.Equal(edited, gcx.CopyDocument());
        Assert.Contains("changed in the meantime", map.Notice);
    });

    [Fact]
    public void Text_that_is_still_being_edited_is_kept_when_a_model_is_placed() => Run(async (map, gcx) =>
    {
        await Pump(gcx.Text.RefreshAsync());
        var text = gcx.Text.Script;
        text.Replace(text.Text.IndexOf("chara 1", StringComparison.Ordinal), 7, "chara 7");
        Assert.True(gcx.Text.HasPendingEdits);

        Assert.True(await Pump(map.PlaceModelAsync(GameFixtures.Hash("crate"), "crate", Vector3.Zero, "main")));
        await Pump(gcx.Text.RefreshAsync());
        Assert.False(gcx.Text.IsConflict);
        Assert.Contains("chara 7", gcx.Text.Script.Text);
        Assert.Contains("NewPutObject", gcx.Text.Script.Text);

        text.Insert(text.TextLength, "nonsense {");
        Assert.False(await Pump(map.PlaceModelAsync(GameFixtures.Hash("crate"), "crate", Vector3.Zero, "main")));
        Assert.Contains("error", map.Notice);
    });

    private static async Task<T> Pump<T>(Task<T> task)
    {
        await Pump((Task)task);
        return await task;
    }

    private static async Task Pump(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(2);
        }
        Dispatcher.UIThread.RunJobs();
        await task;
    }

    private static void Run(Func<MapEditorViewModel, GcxEditorViewModel, Task> test) => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        File.WriteAllBytes(temp.GetPath("scenerio.gcx"), GclCompiler.Compile(new GclSource(
            "#gcl mgo2\n\nproc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n", string.Empty, [])).Container.Build());
        using (var file = File.Create(temp.GetPath("crate.mdn")))
        {
            MdnFile.Write(file, GameFixtures.Square(0x77), EndianBinaryReader.DefaultEndianness);
        }
        var workspace = new WorkspaceCatalog(temp.Path, EndianBinaryReader.DefaultEndianness);
        var snapshot = await workspace.ScanAsync();

        var host = new SceneHost();
        using var gcx = new GcxEditorViewModel(host);
        using var map = new MapEditorViewModel(host, new CollisionEditorViewModel(host), gcx);
        gcx.SetWorkspace(workspace, snapshot);
        await Pump(gcx.LoadFromWorkspacePathAsync(snapshot.WithExtension(".gcx").Single().Path));
        Assert.True(gcx.HasDocument);
        await test(map, gcx);
    });
}
