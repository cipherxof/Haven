using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Tests.TestSupport;

/// <summary>A small stage that is open in the map editor. Its only model is called "crate".</summary>
internal static class MapFixture
{
    public const string Header = "#gcl mgo2\n\n";

    /// <param name="script">GCL text without its header.</param>
    public static void Run(
        string script,
        byte[] geometry,
        Func<MapEditorViewModel, GcxEditorViewModel, CollisionEditorViewModel, Task> test) => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        File.WriteAllBytes(temp.GetPath("scenerio.gcx"), Compile(script));
        using (var file = File.Create(temp.GetPath("crate.mdn")))
        {
            MdnFile.Write(file, GameFixtures.Square(0x77), EndianBinaryReader.DefaultEndianness);
        }
        File.WriteAllBytes(temp.GetPath("stage.geom"), geometry);
        var workspace = new WorkspaceCatalog(temp.Path, EndianBinaryReader.DefaultEndianness);
        var snapshot = await workspace.ScanAsync();

        var host = new SceneHost();
        using var gcx = new GcxEditorViewModel(host);
        var collision = new CollisionEditorViewModel(host);
        using var map = new MapEditorViewModel(host, collision, gcx);
        collision.SetWorkspace(workspace);
        await Pump(collision.LoadFromWorkspacePathAsync(snapshot.WithExtension(".geom").Single().Path));
        gcx.SetWorkspace(workspace, snapshot);
        gcx.SetGeomFile(collision.GeomFile);
        await Pump(gcx.LoadFromWorkspacePathAsync(snapshot.WithExtension(".gcx").Single().Path));
        Assert.True(gcx.HasDocument);
        await test(map, gcx, collision);
    });

    public static byte[] Compile(string script) =>
        GclCompiler.Compile(new GclSource(Header + script, string.Empty, [])).Container.Build();

    public static async Task<T> Pump<T>(Task<T> task)
    {
        await Pump((Task)task);
        return await task;
    }

    public static async Task Pump(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(2);
        }
        Dispatcher.UIThread.RunJobs();
        await task;
    }
}
