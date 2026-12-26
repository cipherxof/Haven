using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Tests.TestSupport;

/// <summary>A small stage that is open in the map editor. Its only model is called "crate".</summary>
internal static class MapFixture
{
    public const string Header = "#gcl mgo2\n\n";

    /// <param name="script">GCL text without its header.</param>
    /// <param name="files">More files of the stage.</param>
    public static void Run(
        string script,
        byte[] geometry,
        Func<MapEditorViewModel, GcxEditorViewModel, CollisionEditorViewModel, Task> test,
        params (string Name, byte[] Data)[] files) => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        WriteStage(temp.Path, script, geometry);
        foreach (var (name, data) in files)
        {
            File.WriteAllBytes(Path.Combine(temp.Path, name), data);
        }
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

    public static void WriteStage(string folder, string script, byte[] geometry)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "scenerio.gcx"), Compile(script));
        File.WriteAllBytes(Path.Combine(folder, "stage.geom"), geometry);
        using var file = File.Create(Path.Combine(folder, "crate.mdn"));
        MdnFile.Write(file, GameFixtures.Square(0x77), EndianBinaryReader.DefaultEndianness);
    }

    /// <summary>A map with one collision mesh and no markers.</summary>
    public static byte[] NoMarkers() => GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111);

    public static byte[] Markers(params GeoEffect[] markers) =>
        GeomFixtures.BuildWithMarkers(EndianBinaryReader.DefaultEndianness, markers);

    /// <summary>Another model for the stage, twice as high as the crate.</summary>
    public static byte[] Barrel()
    {
        var model = GameFixtures.Square(0x77);
        var heights = model.VertexBuffers[0].GetElementByType(MdnVertexBuffer.TypePositions).GetFloatData();
        (heights[7], heights[10]) = (400, 400);
        using var stream = new MemoryStream();
        MdnFile.Write(stream, model, EndianBinaryReader.DefaultEndianness);
        return stream.ToArray();
    }

    /// <summary>Whether an object is drawn with one of the two models.</summary>
    public static bool IsShown(PlacementEntity entity, string model) =>
        entity.ModelName == model &&
        entity.Models is [var drawn] &&
        MathF.Abs(drawn.GetSize().Y - (model == "barrel" ? 400 : 200)) < 1;

    /// <summary>Models are loaded in the background.</summary>
    public static async Task WaitFor(Func<bool> isDone)
    {
        for (var tries = 0; tries < 500 && !isDone(); tries++)
        {
            await Pump(Task.Delay(5));
        }
        Assert.True(isDone());
    }

    public static byte[] Compile(string script, string resources = "") =>
        GclCompiler.Compile(new GclSource(Header + script, resources, [])).Container.Build();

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
