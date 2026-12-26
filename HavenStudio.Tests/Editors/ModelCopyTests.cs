using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Editors;

/// <summary>Models of another stage that are copied to the open one and placed there.</summary>
public sealed class ModelCopyTests
{
    static ModelCopyTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void A_copied_model_is_one_step_with_its_object_until_the_map_is_saved() => Run(async (map, gcx, files, changes) =>
    {
        var before = ReadDisk(files);
        var script = gcx.CopyDocument();

        await MapFixture.Pump(map.AddWithFilesAsync("place lamp", changes, () => PlaceAsync(map)));

        Assert.Equal("place lamp", map.UndoDescription);
        Assert.True(IsLampShown(map));
        Assert.Contains("lamp.mdn", map.UnsavedDocuments);
        AssertSame(before, ReadDisk(files));

        map.Undo();
        await MapFixture.Pump(map.WaitUntilLoadedAsync());
        Assert.False(map.CanUndo);
        Assert.Empty(files.UnsavedFiles);
        Assert.Equal(Hash("crate"), Assert.Single(gcx.Placements).ModelHash);
        Assert.Equal(script, gcx.CopyDocument());

        // The files are loaded in the background, and the object must still be there after that.
        map.Redo();
        await MapFixture.Pump(map.WaitUntilLoadedAsync());
        Assert.True(IsLampShown(map));
        AssertSame(before, ReadDisk(files));

        await MapFixture.Pump(map.SaveAsync());
        Assert.Empty(map.UnsavedDocuments);
        var reopened = await OpenAsync(files.RootPath);
        Assert.Contains(reopened.Snapshot!.Files, file => file.Name == "lamp.mdn");
        Assert.Contains(reopened.Snapshot!.Files, file => file.Name == "props.txn");
    });

    [Fact]
    public void Objects_that_are_pasted_from_another_stage_bring_their_models()
    {
        MapClip? clip = null;
        MapFixture.Run(
            "main {\n    chara [07a516] [111111] -model lamp -pos 100 0 0\n}\n",
            MapFixture.NoMarkers(),
            (map, _, _) =>
            {
                map.SelectItems([Objects(map).Single()]);
                clip = map.CopySelected();
                return Task.CompletedTask;
            },
            ("lamp.mdn", Lamp()));

        Run(async (map, gcx, files, changes) =>
        {
            var script = gcx.CopyDocument();
            // When nothing is pasted, the stage does not get the model either.
            var nothing = new MapClip
            {
                StageFolder = "", Objects = [], Effects = [], LightGroups = [], Originals = [new object()],
                Anchor = null, Document = null, Geometry = null, Files = null
            };
            await MapFixture.Pump(map.PasteAsync(nothing, Vector3.Zero, null, changes));
            Assert.Empty(files.UnsavedFiles);
            Assert.False(map.CanUndo);

            // The script was chosen in another stage.
            await MapFixture.Pump(map.PasteAsync(clip!, new Vector3(700, 0, 0), "no_such_script", changes));
            Assert.False(map.HasNotice, map.Notice);
            Assert.Equal("proc1", Assert.IsType<PlacementEntity>(map.SelectedEntity).Placement.Binding?.ScriptName);
            Assert.True(IsLampShown(map));
            Assert.Equal(700, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);
            Assert.Contains("lamp.mdn", map.UnsavedDocuments);

            map.Undo();
            await MapFixture.Pump(map.WaitUntilLoadedAsync());
            Assert.False(map.CanUndo);
            Assert.Empty(files.UnsavedFiles);
            Assert.Equal(script, gcx.CopyDocument());
            map.Redo();
            await MapFixture.Pump(map.WaitUntilLoadedAsync());
            Assert.True(IsLampShown(map));
            Assert.Equal(700, Assert.IsType<PlacementEntity>(map.SelectedEntity).PositionX);
        });
    }

    [Fact]
    public void Undo_and_redo_do_not_wait_for_the_models() => Run(async (map, gcx, files, changes) =>
    {
        await MapFixture.Pump(map.PlaceModelAsync(Hash("crate"), "crate", new Vector3(900, 0, 0), "proc1"));
        await MapFixture.Pump(map.AddWithFilesAsync("place lamp", changes, () => PlaceAsync(map)));
        await MapFixture.Pump(map.EditFilesAsync(
            "add notes", [new WorkspaceChange(WorkspacePath.Physical(Path.Combine(files.RootPath, "notes.txt")), [1])]));
        await MapFixture.Pump(map.WaitUntilLoadedAsync());

        for (var step = 0; step < 3; step++)
        {
            map.Undo();
        }
        Assert.Empty(files.UnsavedFiles);
        Assert.Single(gcx.Placements);
        for (var step = 0; step < 3; step++)
        {
            map.Redo();
        }
        await MapFixture.Pump(map.WaitUntilLoadedAsync());

        Assert.Equal("add notes", map.UndoDescription);
        Assert.True(IsLampShown(map));
        Assert.Contains("notes.txt", map.UnsavedDocuments);
    });

    [Fact]
    public void Quick_edits_of_objects_and_files_keep_the_undo_history() => Run(async (map, gcx, _, changes) =>
    {
        await MapFixture.Pump(map.EditFilesAsync("import lamp", changes));
        await MapFixture.Pump(map.WaitUntilLoadedAsync());
        var crate = Objects(map).Single();
        crate.SelectedProjectModel = crate.ProjectModels.Single(model => model.Hash == Hash("lamp"));

        // Each step starts to load models before the one before it is done.
        map.Undo();
        map.Undo();
        Assert.True(map.CanRedo);
        map.Redo();
        map.Redo();
        await MapFixture.Pump(map.PlaceModelAsync(Hash("crate"), "crate", new Vector3(900, 0, 0), "proc1"));
        await MapFixture.Pump(map.WaitUntilLoadedAsync());

        Assert.True(IsLampShown(map));
        Assert.Equal(2, Objects(map).Count(entity => entity.Models.Count == 1));
        for (var step = 0; step < 3; step++)
        {
            Assert.True(map.CanUndo);
            map.Undo();
        }
        await MapFixture.Pump(map.WaitUntilLoadedAsync());
        Assert.False(map.CanUndo);
        Assert.Equal(Hash("crate"), Assert.Single(gcx.Placements).ModelHash);
        Assert.Single(Assert.Single(Objects(map)).Models);
    });

    [Fact]
    public void The_files_are_taken_back_when_the_object_cannot_be_placed() => Run(async (map, _, files, changes) =>
    {
        await MapFixture.Pump(map.AddWithFilesAsync("place lamp", changes, () => PlaceAsync(map, "no_such_script")));
        Assert.Empty(files.UnsavedFiles);
        Assert.False(map.CanUndo);

        await Assert.ThrowsAsync<IOException>(() => MapFixture.Pump(
            map.AddWithFilesAsync("place lamp", changes, () => throw new IOException())));
        Assert.Empty(files.UnsavedFiles);
        Assert.False(map.CanUndo);
    });

    [Fact]
    public void A_script_that_was_typed_does_not_split_the_step() => Run(async (map, gcx, files, changes) =>
    {
        await MapFixture.Pump(gcx.Text.RefreshAsync());
        gcx.Text.Script.Text = gcx.Text.Script.Text.Replace("100", "150");
        Assert.True(gcx.Text.HasPendingEdits);

        await MapFixture.Pump(map.AddWithFilesAsync("place lamp", changes, () => PlaceAsync(map)));
        Assert.True(IsLampShown(map));
        map.Undo();
        await MapFixture.Pump(map.WaitUntilLoadedAsync());

        Assert.Empty(files.UnsavedFiles);
        Assert.Equal(150, Assert.Single(gcx.Placements).Position?.X);
    });

    private static void Run(
        Func<MapEditorViewModel, GcxEditorViewModel, WorkspaceCatalog, IReadOnlyList<WorkspaceChange>, Task> test) => MapFixture.Run(
        "proc 1 {\n    chara [07a516] [222222] -model crate -pos 100 0 0\n}\nmain {\n    @proc1\n}\n",
        GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111),
        async (map, gcx, _) =>
        {
            using var temp = new TempDirectory();
            var source = await OpenAsync(WriteStage(temp, "source",
                ("cache.dar", Dar(("lamp.mdn", Lamp()))),
                ("cache.qar", Qar(("props.txn", TextureList("props", "wood")))),
                ("cache.dlz", TextureData(".dlz", ("props", 0, DldPriority.Main, 5)))));
            var files = await OpenAsync(Path.GetDirectoryName(gcx.GcxWorkspacePath!.PhysicalPath)!);
            map.Files = files;
            await test(map, gcx, files, ModelImporter.Prepare(source, [Hash("lamp")], files).Changes);
        },
        ("cache.qar", Qar(("house.txn", TextureList("house", "brick")))),
        ("cache.dlz", TextureData(".dlz", ("house", 0, DldPriority.Main, 9))));

    private static byte[] Lamp()
    {
        var model = Square((int)Hash("wood"));
        model.TxnFilenameHash = (int)Hash("props");
        using var stream = new MemoryStream();
        MdnFile.Write(stream, model, EndianBinaryReader.DefaultEndianness);
        return stream.ToArray();
    }

    private static Task<bool> PlaceAsync(MapEditorViewModel map, string script = "proc1") =>
        map.PlaceModelAsync(Hash("lamp"), "lamp", new Vector3(500, 0, 0), script);

    private static IEnumerable<PlacementEntity> Objects(MapEditorViewModel map) => map.Outline
        .Single(group => group.Layer == OutlineLayer.Placements).Children
        .OfType<PlacementEntity>();

    private static bool IsLampShown(MapEditorViewModel map) => Objects(map)
        .Any(entity => entity.Placement.ModelHash == Hash("lamp") && entity.Models.Count == 1);

    private static Dictionary<string, byte[]> ReadDisk(WorkspaceCatalog files) =>
        Directory.EnumerateFiles(files.RootPath).ToDictionary(file => file, File.ReadAllBytes);

    private static void AssertSame(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        Assert.All(expected, file => Assert.Equal(file.Value, actual[file.Key]));
    }
}
