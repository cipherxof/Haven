using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Formats.Lit;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

/// <summary>Changes that were not saved when Haven ended. A window that closes without asking is like a crash.</summary>
public sealed class RecoveryTests
{
    private const string Name = "n004a";
    private const string Key = "stage/" + Name;
    private const string Script = "proc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n";
    private static readonly string[] AllFiles =
        ["inside.txt", "new.bin", "notes.txt", "old.bin", "scenerio.gcx", "stage.geom", "stage.lt2", "stage.zon"];

    static RecoveryTests() => SettingsStore.Current.IsTemporary = true;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Changes_of_all_kinds_of_files_come_back(bool isEncrypted) => Run(async test =>
    {
        // The same changes, saved without a crash.
        var expected = WriteStage(test.Temp, "expected", isEncrypted);
        using (var window = await test.OpenAsync(expected))
        {
            await EditAllAsync(window);
            await SaveAsync(window);
        }
        var stage = WriteStage(test.Temp, "crashed", isEncrypted);
        var before = ReadFolder(stage);
        using (var window = await test.OpenAsync(stage))
        {
            await EditAllAsync(window);
            Assert.True(await window.KeepUnsavedWorkAsync());
        }
        Assert.Equal(before, ReadFolder(stage));

        using (var window = await test.OpenAsync(stage, (work, changed) =>
        {
            Assert.Empty(changed);
            Assert.Equal(Name, work.StageName);
            Assert.Equal(AllFiles, work.FileNames.Order());
            return RecoveryChoice.Restore;
        }))
        {
            Assert.Equal(AllFiles, window.MapEditor.UnsavedDocuments.Order());
            Assert.Equal(before, ReadFolder(stage));
            Assert.Equal(EditorMode.Scene, window.Mode);
            Assert.Equal(42, Assert.Single(window.CollisionEditor.GeomFile!.GeoEffects).X);
            Assert.Equal(42, window.MapEditor.NavigationEditor.ZonDocument!.Document.Zones[0].Nodes[0].Position.X);
            Assert.Single(window.GcxEditor.Placements);
            Assert.Equal(700, FindLight(window).Range);

            await SaveAsync(window);
        }
        Assert.Equal(ReadStage(expected), ReadStage(stage));
        Assert.Equal("090909", ReadStage(stage)["notes.txt"]);
        if (isEncrypted)
        {
            Assert.All(Directory.GetFiles(stage), file => Assert.NotNull(new CryptoService().TryDecrypt(File.ReadAllBytes(file), Key)));
        }
        Assert.False(test.HasCopies);
    });

    [Fact]
    public void Another_stage_opens_after_the_changes_were_given_up() => Run(async test =>
    {
        var stage = WriteStage(test.Temp, "edited");
        var before = ReadFolder(stage);
        using var window = await test.OpenAsync(stage);
        await EditAllAsync(window);

        window.DiscardUnsavedChanges();
        await Pump(window.LoadFromFolderAsync(WriteStage(test.Temp, "next")));
        window.RefreshUnsaved();

        Assert.False(window.HasUnsavedChanges);
        Assert.NotEqual(42, window.MapEditor.NavigationEditor.ZonDocument!.Document.Zones[0].Nodes[0].Position.X);
        Assert.Equal(before, ReadFolder(stage));
    });

    [Fact]
    public void Copying_does_not_change_what_is_open() => Run(async test =>
    {
        var expected = WriteStage(test.Temp, "expected");
        using (var window = await test.OpenAsync(expected))
        {
            await EditAllAsync(window);
            await SaveAsync(window);
        }
        var stage = WriteStage(test.Temp, "stage");
        using (var window = await test.OpenAsync(stage))
        {
            await EditAllAsync(window);
            var map = window.MapEditor;
            var before = (map.UndoDescription, map.CanRedo, window.GcxEditor.IsDirty, window.CollisionEditor.IsDirty);

            await window.KeepUnsavedWorkAsync();
            await window.KeepUnsavedWorkAsync();

            Assert.Equal(before, (map.UndoDescription, map.CanRedo, window.GcxEditor.IsDirty, window.CollisionEditor.IsDirty));
            Assert.Equal(AllFiles, map.UnsavedDocuments.Order());
            map.Undo();
            await window.KeepUnsavedWorkAsync();
            Assert.True(map.CanRedo);
            map.Redo();
            await window.KeepUnsavedWorkAsync();
            await SaveAsync(window);
        }
        Assert.Equal(ReadStage(expected), ReadStage(stage));
    });

    [Fact]
    public void Copies_are_deleted_when_the_changes_are_saved_undone_or_discarded() => Run(async test =>
    {
        var (stage, other) = (WriteStage(test.Temp, "one"), WriteStage(test.Temp, "two"));
        using var window = await test.OpenAsync(stage);

        MoveMarker(window);
        await window.KeepUnsavedWorkAsync();
        Assert.True(test.HasCopies);
        await SaveAsync(window);
        await test.WaitForCopiesAsync(false);

        await window.MapEditor.EditFilesAsync("edit", [new(FileIn(stage, "notes.txt"), [1])]);
        await window.KeepUnsavedWorkAsync();
        Assert.True(test.HasCopies);
        window.RefreshUnsaved();
        window.MapEditor.Undo();
        window.RefreshUnsaved();
        await test.WaitForCopiesAsync(false);

        window.MapEditor.Redo();
        await window.KeepUnsavedWorkAsync();
        Assert.True(test.HasCopies);
        // Opening another stage discards what is not saved. The question about that comes before.
        await Pump(window.LoadFromFolderAsync(other));
        await test.WaitForCopiesAsync(false);

        MoveMarker(window);
        await window.KeepUnsavedWorkAsync();
        Assert.True(test.HasCopies);
        window.ForgetRecovery();
        window.Dispose();
        Assert.False(test.HasCopies);
    });

    [Fact]
    public void A_stage_that_cannot_be_opened_does_not_cost_the_copies() => Run(async test =>
    {
        using var window = await test.OpenAsync(WriteStage(test.Temp, "stage"));
        MoveMarker(window);
        await window.KeepUnsavedWorkAsync();

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Pump(window.LoadFromFolderAsync(test.Temp.GetPath("missing"))));

        window.Dispose();
        Assert.True(test.HasCopies);
    });

    [Fact]
    public void Changes_do_not_come_back_when_their_file_is_a_different_one_now() => Run(async test =>
    {
        var stage = WriteStage(test.Temp, "stage");
        using (var window = await test.OpenAsync(stage))
        {
            await EditAllAsync(window);
            await window.KeepUnsavedWorkAsync();
        }
        File.WriteAllBytes(Path.Combine(stage, "stage.geom"), Geometry(new Vector3(7, 7, 7)));
        File.WriteAllBytes(Path.Combine(stage, "cache.dar"), GameFixtures.Dar(("inside.txt", [7, 7]), ("other.txt", [2])));
        // This one has no changes that could be lost.
        File.WriteAllBytes(Path.Combine(stage, "crate.mdn"), GameFixtures.Model("crate"));

        // Even an answer that was not offered must not put old contents over new ones.
        using (var window = await test.OpenAsync(stage, (_, changed) =>
        {
            Assert.Equal(["inside.txt", "stage.geom"], changed.Order());
            return RecoveryChoice.Restore;
        }))
        {
            Assert.Empty(window.MapEditor.UnsavedDocuments);
            Assert.Equal(7, Assert.Single(window.CollisionEditor.GeomFile!.GeoEffects).X);
        }
        Assert.True(test.HasCopies);

        using (await test.OpenAsync(stage, (_, _) => RecoveryChoice.Discard))
        {
        }
        Assert.False(test.HasCopies);
    });

    [Fact]
    public void Haven_can_end_while_it_saves() => Run(async test =>
    {
        var stage = WriteStage(test.Temp, "stage");
        byte[] script;
        using (var window = await test.OpenAsync(stage))
        {
            MoveMarker(window);
            await PlaceCrateAsync(window);
            script = window.GcxEditor.CopyDocument();
            await window.KeepUnsavedWorkAsync();
        }
        File.WriteAllBytes(Path.Combine(stage, "scenerio.gcx"), script);
        byte[] geometry;
        using (var window = await test.OpenAsync(stage, (_, changed) =>
        {
            Assert.Empty(changed);
            return RecoveryChoice.Restore;
        }))
        {
            Assert.Equal(["stage.geom"], window.MapEditor.UnsavedDocuments);
            Assert.Single(window.GcxEditor.Placements);
            geometry = window.Workspace!.ReadAllBytes(FileIn(stage, "stage.geom"));
        }
        // Everything was written, but Haven ended before it deleted the copies.
        File.WriteAllBytes(Path.Combine(stage, "stage.geom"), geometry);

        using (await test.OpenAsync(stage))
        {
        }
        Assert.False(test.HasCopies);
    });

    [Fact]
    public void Restored_changes_survive_the_next_crash_and_can_be_edited() => Run(async test =>
    {
        var stage = WriteStage(test.Temp, "stage");
        using (var window = await test.OpenAsync(stage))
        {
            MoveMarker(window);
            await window.KeepUnsavedWorkAsync();
        }
        using (await test.OpenAsync(stage, (_, _) => RecoveryChoice.NotNow))
        {
        }
        using (await test.OpenAsync(stage, (_, _) => RecoveryChoice.Restore))
        {
            // It ends again before the next copy.
        }
        using (var window = await test.OpenAsync(stage, (_, _) => RecoveryChoice.Restore))
        {
            MoveMarker(window, 50);
            await window.KeepUnsavedWorkAsync();
        }
        using (var window = await test.OpenAsync(stage, (work, changed) =>
        {
            Assert.Empty(changed);
            return RecoveryChoice.Restore;
        }))
        {
            Assert.Equal(50, Assert.Single(window.CollisionEditor.GeomFile!.GeoEffects).X);
            await SaveAsync(window);
        }
        Assert.Equal(50, Assert.Single(GeomFixtures.Load(
            File.ReadAllBytes(Path.Combine(stage, "stage.geom")), EndianBinaryReader.DefaultEndianness).GeoEffects).X);
        Assert.False(test.HasCopies);
    });

    [Fact]
    public void Script_text_that_does_not_compile_comes_back_as_text() => Run(async test =>
    {
        var stage = WriteStage(test.Temp, "stage");
        string text;
        using (var window = await test.OpenAsync(stage))
        {
            await PlaceCrateAsync(window);
            var editor = window.GcxEditor.Text;
            await editor.RefreshAsync();
            editor.Script.Insert(editor.Script.Text.IndexOf("chara 1"), "((");
            text = editor.Script.Text;
            await window.KeepUnsavedWorkAsync();
            Assert.Equal(text, editor.Script.Text);
        }

        using (var window = await test.OpenAsync(stage, (_, _) => RecoveryChoice.Restore))
        {
            var editor = window.GcxEditor.Text;
            Assert.Equal(EditorMode.Scripting, window.Mode);
            Assert.Equal((text, true, GclTextState.Ready), (editor.Script.Text, editor.HasPendingEdits, editor.State));
            Assert.Equal(["scenerio.gcx"], window.MapEditor.UnsavedDocuments);
            Assert.Single(window.GcxEditor.Placements);

            editor.Script.Remove(editor.Script.Text.IndexOf("(("), 2);
            await SaveAsync(window);
        }
        using var next = await test.OpenAsync(stage);
        Assert.Single(next.GcxEditor.Placements);
    });

    [Fact]
    public void A_conflict_of_text_and_map_is_still_one_after_a_crash() => Run(async test =>
    {
        var stage = WriteStage(test.Temp, "stage");
        using (var window = await test.OpenAsync(stage))
        {
            await PlaceCrateAsync(window);
            var editor = window.GcxEditor.Text;
            await editor.RefreshAsync();
            editor.Script.Replace(editor.Script.Text.IndexOf("chara 1"), 7, "chara 2");
            FindCrate(window).PositionX = 5000;
            await window.KeepUnsavedWorkAsync();
        }

        using (var window = await test.OpenAsync(stage, (_, _) => RecoveryChoice.Restore))
        {
            var editor = window.GcxEditor.Text;
            Assert.Equal(GclTextState.Conflict, editor.State);
            Assert.Contains("chara 2", editor.Script.Text);
            Assert.DoesNotContain("5000", editor.Script.Text);
            Assert.Equal(5000, FindCrate(window).PositionX);
            await editor.DiscardEditsAsync();
            Assert.Contains("chara 1", editor.Script.Text);
            Assert.Contains("5000", editor.Script.Text);
        }
    });

    [Fact]
    public void The_work_of_a_running_Haven_is_not_offered() => Run(async test =>
    {
        var stage = WriteStage(test.Temp, "stage");
        using var running = await test.OpenAsync(stage);
        MoveMarker(running);
        await running.KeepUnsavedWorkAsync();

        // Nobody is asked, or this would throw.
        using (var second = await test.OpenAsync(stage))
        {
            Assert.Empty(second.MapEditor.UnsavedDocuments);
        }
        Assert.True(test.HasCopies);
    });

    [Fact]
    public void Another_stage_can_be_opened_during_the_question() => Run(async test =>
    {
        var (stage, other) = (WriteStage(test.Temp, "stage"), WriteStage(test.Temp, "other"));
        using (var window = await test.OpenAsync(stage))
        {
            MoveMarker(window);
            await window.KeepUnsavedWorkAsync();
        }

        var question = new TaskCompletionSource<RecoveryChoice>();
        using (var window = test.CreateWindow((_, _) => question.Task))
        {
            var first = window.LoadFromFolderAsync(stage);
            while (window.Workspace == null)
            {
                await Pump(Task.Delay(1));
            }
            await Pump(window.LoadFromFolderAsync(other));
            question.SetResult(RecoveryChoice.Restore);
            await Pump(first);

            Assert.Equal(other, window.Workspace.RootPath);
            Assert.Empty(window.MapEditor.UnsavedDocuments);
        }
        // The first one still has its copies.
        using var next = await test.OpenAsync(stage, (_, _) => RecoveryChoice.Restore);
        Assert.Equal(["stage.geom"], next.MapEditor.UnsavedDocuments);
    });

    [Fact]
    public void Nothing_is_copied_while_a_document_is_written_or_an_edit_is_not_complete() => Run(async test =>
    {
        using var window = await test.OpenAsync(WriteStage(test.Temp, "stage"));
        MoveMarker(window);
        await PlaceCrateAsync(window);

        foreach (var save in new Func<Task>[] { () => window.GcxEditor.SaveAsync(), () => window.CollisionEditor.SaveAsync() })
        {
            var saving = save();
            Assert.False(await window.KeepUnsavedWorkAsync());
            await Pump(saving);
            Assert.True(await window.KeepUnsavedWorkAsync());
        }

        window.MapEditor.EditNavigation(history => history.BeginCoalesced("move", () => { }));
        Assert.False(await window.KeepUnsavedWorkAsync());
    });

    [Fact]
    public void Without_a_place_for_the_copies_the_map_still_works() => Run(async test =>
    {
        var stage = WriteStage(test.Temp, "stage");
        File.WriteAllText(test.RecoveryFolder, "not a folder");
        using var window = await test.OpenAsync(stage);
        MoveMarker(window);

        Assert.True(await window.KeepUnsavedWorkAsync());
        Assert.Contains("could not make a copy of your unsaved changes", window.MapEditor.Notice);

        // Once is enough.
        window.MapEditor.DismissNotice();
        await window.KeepUnsavedWorkAsync();
        Assert.False(window.MapEditor.HasNotice);
        await SaveAsync(window);
    });

    private static async Task EditAllAsync(MainWindowViewModel window)
    {
        var folder = window.Workspace!.RootPath;
        await window.MapEditor.EditFilesAsync("edit files",
        [
            new(FileIn(folder, "notes.txt"), [9, 9, 9]),
            new(FileIn(folder, "new.bin"), [3]),
            new(FileIn(folder, "old.bin"), null),
            new(WorkspacePath.ArchiveEntry(Path.Combine(folder, "cache.dar"), "inside.txt"), [8, 8])
        ]);
        await PlaceCrateAsync(window);
        FindLight(window).Range = 700;
        window.MapEditor.LightDocuments[0].MarkDirty();
        var graph = window.MapEditor.NavigationEditor.ZonDocument!;
        var node = graph.Document.Zones[0].Nodes[0];
        window.MapEditor.EditNavigation(history => graph.EditNode(0, 0, node.Position with { X = 42 }, node.Size, history));
        MoveMarker(window);
    }

    private static void MoveMarker(MainWindowViewModel window, float x = 42)
    {
        var marker = Assert.Single(window.CollisionEditor.GeomFile!.GeoEffects);
        Assert.True(window.CollisionEditor.TrySetEffectPosition(marker, new Vector3(x, 0, 0)));
    }

    private static async Task PlaceCrateAsync(MainWindowViewModel window)
    {
        Assert.True(await Pump(window.MapEditor.PlaceModelAsync(
            GameFixtures.Hash("crate"), "crate", new Vector3(1, 2, 3), window.GcxEditor.ProcedureNames[0])));
        while (window.GcxEditor.IsBusy)
        {
            await Pump(Task.Delay(1));
        }
    }

    private static PlacementEntity FindCrate(MainWindowViewModel window) => window.MapEditor.Outline
        .Single(group => group.Layer == OutlineLayer.Placements).Children.OfType<PlacementEntity>().Single();

    /// <summary>The window looks for unsaved changes by itself, but not at once.</summary>
    private static async Task SaveAsync(MainWindowViewModel window)
    {
        window.RefreshUnsaved();
        await Pump(window.MapEditor.SaveAsync());
        window.RefreshUnsaved();
        Assert.False(window.HasUnsavedChanges);
    }

    private static LitPointLight FindLight(MainWindowViewModel window) =>
        window.MapEditor.LightDocuments.Single().Document.Groups.SelectMany(group => group.Lights).OfType<LitPointLight>().First();

    private static WorkspacePath FileIn(string folder, string name) => WorkspacePath.Physical(Path.Combine(folder, name));

    private static byte[] Geometry(Vector3 marker) => GeomFixtures.BuildWithMarkers(
        EndianBinaryReader.DefaultEndianness, GeomFixtures.Marker(0x123, 2, marker));

    private static string WriteStage(TempDirectory temp, string place, bool isEncrypted = false)
    {
        var folder = GameFixtures.WriteStage(temp, $"{place}/{Name}",
            ("stage.zon", NavigationFixtures.Zon(EndianBinaryReader.DefaultEndianness)),
            ("stage.lt2", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Lit", "mo_st01_d.lt2"))),
            ("cache.dar", GameFixtures.Dar(("inside.txt", [1]), ("other.txt", [2]))),
            ("notes.txt", [1, 2, 3]),
            ("old.bin", [4]));
        MapFixture.WriteStage(folder, Script, Geometry(new Vector3(1, 0, 0)));
        if (isEncrypted)
        {
            foreach (var file in Directory.GetFiles(folder))
            {
                File.WriteAllBytes(file, new CryptoService().Encrypt(File.ReadAllBytes(file), Key));
            }
        }
        return folder;
    }

    private static SortedDictionary<string, string> ReadFolder(string folder) => new(Directory
        .GetFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(folder, file), file => Convert.ToHexString(File.ReadAllBytes(file))));

    private static SortedDictionary<string, string> ReadStage(string folder) => new(ReadFolder(folder).ToDictionary(
        file => file.Key,
        file => Convert.FromHexString(file.Value) is var data && new CryptoService().TryDecrypt(data, Key) is { } decrypted
            ? Convert.ToHexString(decrypted)
            : file.Value));

    private static void Run(Func<Setup, Task> test) => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        await Pump(test(new Setup(temp, library)));
    });

    private sealed record Setup(TempDirectory Temp, GameLibrary Library)
    {
        public string RecoveryFolder => Temp.GetPath("recovery");
        public bool HasCopies => Directory.Exists(RecoveryFolder) &&
            Directory.EnumerateFiles(RecoveryFolder, "*", SearchOption.AllDirectories).Any();

        public MainWindowViewModel CreateWindow(AskAboutRecovery ask)
        {
            var window = new MainWindowViewModel(Library) { Recovery = new RecoveryStore(RecoveryFolder) };
            window.StartRecovery(ask);
            return window;
        }

        /// <param name="answer">Null when no question is expected.</param>
        public async Task<MainWindowViewModel> OpenAsync(
            string stage, Func<RecoveredWork, IReadOnlyList<string>, RecoveryChoice>? answer = null)
        {
            Exception? failure = null;
            var questions = 0;
            var window = CreateWindow((work, changed) =>
            {
                questions++;
                try
                {
                    return Task.FromResult(answer!(work, changed));
                }
                catch (Exception exception)
                {
                    failure = exception;
                    return Task.FromResult(RecoveryChoice.NotNow);
                }
            });
            await Pump(window.LoadFromFolderAsync(stage));
            Assert.Null(failure);
            Assert.Equal(answer == null ? 0 : 1, questions);
            return window;
        }

        public async Task WaitForCopiesAsync(bool expected)
        {
            for (var attempt = 0; attempt < 500 && HasCopies != expected; attempt++)
            {
                await Pump(Task.Delay(5));
            }
            Assert.Equal(expected, HasCopies);
        }
    }
}
