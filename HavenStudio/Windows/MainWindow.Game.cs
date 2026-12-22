using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using HavenStudio.Editors;
using HavenStudio.Services.FileOpening;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Windows;

/// <summary>Work with the installed game: stages, files and models from other stages.</summary>
public partial class MainWindow
{
    private static readonly HashSet<string> StageDocumentExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".gcx", ".geom", ".lt2", ".lt3", ".zon", ".nv2" };

    private bool _isClosingConfirmed;
    private bool _isBusyWithGame;

    /// <summary>Opens a stage after asking about unsaved changes in the current one.</summary>
    internal async Task<bool> OpenStageAsync(string folder)
    {
        if (!Directory.Exists(folder))
        {
            MessageDialog.Error("Stage not found", $"The folder {folder} does not exist any more.");
            return false;
        }
        if (!await ConfirmLeavingStageAsync())
        {
            return false;
        }
        try
        {
            await _viewModel.LoadFromFolderAsync(folder);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageDialog.Error("The stage could not be opened", exception.Message);
            return false;
        }
    }

    /// <summary>Returns false when the current stage must stay open.</summary>
    private async Task<bool> ConfirmLeavingStageAsync()
    {
        _viewModel.RefreshUnsaved();
        if (!_viewModel.HasUnsavedChanges)
        {
            return true;
        }
        switch (await MessageDialog.AskToSaveAsync(this, _viewModel.MapEditor.UnsavedDocuments))
        {
            case SaveChoice.Save:
                await SaveMapAsync();
                return !_viewModel.HasUnsavedChanges;
            case SaveChoice.Discard:
                return true;
            default:
                return false;
        }
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _viewModel.RefreshUnsaved();
        if (_isClosingConfirmed || !_viewModel.HasUnsavedChanges)
        {
            SettingsStore.Current.Window = new WindowPlacement(
                Position.X, Position.Y, _restoredSize.Width, _restoredSize.Height, WindowState == WindowState.Maximized);
            return;
        }
        // The question is answered after this event, so the window closes in a second attempt.
        e.Cancel = true;
        if (await ConfirmLeavingStageAsync())
        {
            _isClosingConfirmed = true;
            Close();
        }
    }

    private async void OnChooseGameFolder(object? sender, RoutedEventArgs e) => await ChooseGameFolderAsync();

    /// <param name="game">Null is the selected game.</param>
    internal async Task ChooseGameFolderAsync(Window? owner = null, GameType? game = null)
    {
        var chosen = game ?? SettingsStore.Current.SelectedGame;
        var folders = await (owner ?? this).StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = $"Choose the folder of {chosen.GetName()}",
            AllowMultiple = false
        });
        if (folders.FirstOrDefault()?.Path.LocalPath is { } folder)
        {
            SettingsStore.Current.SetGameDirectory(chosen, Path.TrimEndingDirectorySeparator(folder));
        }
    }

    /// <summary>Opens a file of the game. Files that belong to a map are opened together with their stage.</summary>
    internal async Task OpenGameFileAsync(WorkspacePath path)
    {
        var stage = _viewModel.Library.FindStage(path.PhysicalPath);
        var isOpen = stage != null && stage.Folder == _viewModel.Workspace?.RootPath;
        if (stage != null && !isOpen && StageDocumentExtensions.Contains(path.Extension))
        {
            if (!await OpenStageAsync(stage.Folder))
            {
                return;
            }
            isOpen = true;
        }

        IWorkspaceCatalog? workspace = _viewModel.Workspace;
        if (stage != null && !isOpen)
        {
            workspace = null;
            await RunWithGameAsync(async token => workspace = await _viewModel.Library.OpenAsync(
                stage, Extensions.EndianBinaryReader.DefaultEndianness, token));
            if (workspace == null)
            {
                return;
            }
        }
        // Some files open in a dialog, so this can take until the dialog is closed.
        FileOpenResultPresenter.Present(
            await _fileOpenCoordinator.OpenAsync(path, workspace, _lifetimeCancellation.Token));
    }

    internal async Task ExtractGameFileAsync(GameNode node)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = $"Choose where to extract {node.Name}",
            AllowMultiple = false
        });
        if (folders.FirstOrDefault()?.Path.LocalPath is { } output)
        {
            await ExtractGameFileAsync(node, output);
        }
    }

    internal Task ExtractGameFileAsync(GameNode node, string output) =>
        RunWithGameAsync(async token =>
        {
            var folder = Path.GetDirectoryName(node.Path.PhysicalPath)!;
            var stage = _viewModel.Library.FindStage(node.Path.PhysicalPath) ??
                        new GameStage(Path.GetFileName(folder), folder, string.Empty);
            var workspace = await _viewModel.Library.OpenAsync(
                stage, Extensions.EndianBinaryReader.DefaultEndianness, token);
            var target = Path.Combine(output, node.Name);
            var count = await Task.Run(() =>
            {
                if (node.IsArchive)
                {
                    return workspace.ExtractArchive(node.Path, target).ExtractedCount;
                }
                if (!node.IsFolder)
                {
                    Directory.CreateDirectory(output);
                    File.WriteAllBytes(target, workspace.ReadAllBytes(node.Path));
                    return 1;
                }
                var folder = workspace.GetRelativePath(node.Path.PhysicalPath);
                var files = workspace.Snapshot!.Files
                    .Where(file => !file.IsArchiveEntry && StageFolders.IsInside(file.RelativePath, folder))
                    .ToArray();
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    var destination = Path.Combine(
                        target, Path.GetRelativePath(folder, file.RelativePath));
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.WriteAllBytes(destination, workspace.ReadAllBytes(file.Path));
                }
                return files.Length;
            }, token);
            MessageDialog.Info("Extracted", $"{count} {(count == 1 ? "file is" : "files are")} now in {output}.");
        });

    internal Task PreviewPrefabAsync(PrefabCard card) => RunWithGameAsync(async token =>
        ModelViewerWindow.Open(
            this,
            card.Source.Path,
            await _viewModel.Library.OpenAsync(
                card.Source.Stage, Extensions.EndianBinaryReader.DefaultEndianness, token)));

    /// <summary>Places a model in the open stage. The stage gets a copy of the model first if it has none.</summary>
    /// <param name="drop">Where the model was dropped in the viewport.</param>
    internal async Task AddPrefabAsync(PrefabCard card, bool place, Point? drop = null)
    {
        if (_viewModel.Workspace is not { Snapshot: not null } target)
        {
            MessageDialog.Info("No stage open", "Open the stage that should get the model first.");
            return;
        }
        if (place && !_viewModel.GcxEditor.HasDocument)
        {
            MessageDialog.Info("This stage has no script", "Models are placed by the stage's script, so there is nothing to add it to.");
            return;
        }
        // The camera can move while the copy is confirmed.
        var map = _viewModel.MapEditor;
        var position = drop is { } point ? map.FindSurface(point, _viewModel.ViewportControl) : map.SpawnPosition;

        await RunWithGameAsync(async token =>
        {
            var import = card.Prefab.IsShared ? null : await PrepareImportAsync(card, target, token);
            var collision = await PrepareCollisionAsync(card, token);
            if (import?.Changes.Count > 0)
            {
                if (!await MessageDialog.ConfirmAsync(
                        this,
                        $"Copy {card.Title} to {_viewModel.StageName}?",
                        DescribeImport(card, import, collision),
                        place ? "Copy and place" : "Copy",
                        import.Warnings.Count > 0 || collision.Warning != null ? MessageType.Warning : MessageType.Info))
                {
                    return;
                }
                await Task.Run(() => target.Apply(import.Changes), token);
                _viewModel.RefreshWorkspaceFiles();
                RefreshGame();
            }
            if (!place)
            {
                var status = import switch
                {
                    null => $"{card.Title} is in every stage, so this one needs no copy.",
                    { Changes.Count: > 0 } => $"{card.Title} is now part of this stage.",
                    _ => $"{card.Title} is already part of this stage."
                };
                if (collision.Mesh?.Missing is { } mesh)
                {
                    map.AddCollisionMesh(mesh, card.Title);
                    status += " Its collision mesh was added too. Save the map to keep it.";
                }
                map.ReportAddObjectStatus(status);
                return;
            }

            if (_viewModel.Prefabs.TargetProcedure is { } procedure &&
                await map.PlaceModelAsync(card.Prefab.Hash, card.Title, position, procedure, collision.Mesh, token))
            {
                _viewModel.Prefabs.Status = collision.Mesh == null
                    ? $"{card.Title} is in {procedure}."
                    : $"{card.Title} is in {procedure}, with collision.";
                if (collision.Warning != null)
                {
                    map.ReportAddObjectStatus(collision.Warning);
                }
            }
        });
    }

    /// <param name="Mesh">Null when the object gets no collision.</param>
    /// <param name="Source">The stage that a missing mesh was read from.</param>
    /// <param name="Warning">Why a model that has a collision mesh is placed without it.</param>
    private sealed record CollisionImport(PlacedCollision? Mesh = null, GameStage? Source = null, string? Warning = null);

    private async Task<CollisionImport> PrepareCollisionAsync(PrefabCard card, CancellationToken token)
    {
        if (!_viewModel.Prefabs.WithCollision || card.Prefab.Mesh is not { } mesh)
        {
            return new CollisionImport();
        }
        switch (_viewModel.MapEditor.HasCollisionMesh(mesh.Hash))
        {
            case null:
                return new CollisionImport(
                    Warning: $"This stage has no GEOM open, so {card.Title} comes without its collision.");
            case true:
                return new CollisionImport(new PlacedCollision(mesh.Hash));
        }
        return await _viewModel.Library.ReadMeshAsync(mesh, Extensions.EndianBinaryReader.DefaultEndianness, token) is { } copy
            ? new CollisionImport(new PlacedCollision(mesh.Hash, copy.Mesh), copy.Stage)
            : new CollisionImport(
                Warning: $"The collision mesh of {card.Title} could not be read, so it comes without collision.");
    }

    private async Task<ModelImport> PrepareImportAsync(PrefabCard card, IWorkspaceCatalog target, CancellationToken token)
    {
        var source = await _viewModel.Library.OpenAsync(card.Source.Stage, target.Endianness, token);
        var shared = await _viewModel.Library.OpenSharedAsync(target.Endianness, token);
        return await Task.Run(() => ModelImporter.Prepare(source, card.Source.Path, target, shared, token), token);
    }

    /// <summary>Shows the command that was added for the object placed last.</summary>
    internal async Task ShowPlacedInScriptAsync()
    {
        _viewModel.Mode = EditorMode.Scripting;
        var text = _viewModel.GcxEditor.Text;
        await text.RefreshAsync(_lifetimeCancellation.Token);
        if (_viewModel.MapEditor.FindLastPlaced(text.Script.Text) is { } offset)
        {
            text.Navigate(new Services.Scripting.GclLocation(offset, false));
        }
    }

    private string DescribeImport(PrefabCard card, ModelImport import, CollisionImport collision)
    {
        var textures = import.TextureCount switch
        {
            0 => "without new textures",
            1 => "with 1 texture",
            var count => $"with {count} textures"
        };
        var text = $"The model comes from {card.Source.Stage.Name} {textures} ({FileSize.Format(import.AddedBytes)}). " +
                   $"This changes {string.Join(", ", import.FileNames)} right away.";
        if (collision.Mesh is { } mesh)
        {
            text += collision.Source is { } source
                ? $"\n\nIts collision mesh (0x{mesh.Hash:X6}) comes from {source.Name}. It is written when you save the map."
                : $"\n\nIts collision mesh (0x{mesh.Hash:X6}) is already in this stage.";
        }
        var warnings = import.Warnings.Append(collision.Warning).OfType<string>().Distinct().ToArray();
        if (warnings.Length > 0)
        {
            text += "\n\n" + string.Join("\n", warnings);
        }
        return IsGameStage
            ? text + "\n\nThe original files are kept. File > Restore original files brings them back."
            : text;
    }

    private async void OnExportStage(object? sender, RoutedEventArgs e) => await ExportStageAsync();

    private async Task ExportStageAsync()
    {
        var game = SettingsStore.Current.SelectedGame;
        if (_viewModel.RootFolderPath is not { } stage)
        {
            MessageDialog.Info("No stage is open", "Open the stage that you want to export first.");
            return;
        }
        if (StageExporter.TargetOf(game) is not { } target)
        {
            MessageDialog.Info(
                "This stage cannot be exported",
                "Stages can be exported between Metal Gear Online 2 and Metal Gear Arcade. " +
                "Choose the game of the stage in the preferences.");
            return;
        }
        // The export reads the files of the stage, so unsaved changes would be missing.
        if (!await ConfirmLeavingStageAsync())
        {
            return;
        }
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = $"Choose where to put the stage for {target.GetName()}",
            AllowMultiple = false
        });
        if (folders.FirstOrDefault()?.Path.LocalPath is not { } output)
        {
            return;
        }
        var targetGame = SettingsStore.Current.GetGameDirectory(target);
        await RunWithGameAsync(async token =>
        {
            var result = await Task.Run(() => StageExporter.Export(stage, game, output, targetGame, token), token);
            MessageDialog.Info(
                $"Exported for {target.GetName()}",
                string.Join("\n\n", [$"The stage is in {result.Folder}.", .. result.Warnings]));
        });
    }

    private bool IsGameStage =>
        _viewModel.RootFolderPath is { } folder && _viewModel.Library.FindStage(folder) != null;

    private async void OnRestoreOriginals(object? sender, RoutedEventArgs e)
    {
        var stage = _viewModel.Workspace;
        var originals = _viewModel.Library.Originals;
        var files = stage?.Folders.SelectMany(folder => originals?.GetChangedFiles(folder) ?? []).ToArray() ?? [];
        if (stage == null || originals == null || files.Length == 0)
        {
            MessageDialog.Info("Nothing to restore", "Originals are kept for stages that you change inside the game folder.");
            return;
        }
        if (!await MessageDialog.ConfirmAsync(
                this,
                $"Restore the original files of {_viewModel.StageName}?",
                $"All your changes to {string.Join(", ", files.Select(stage.GetRelativePath))} will be lost.",
                "Restore",
                MessageType.Warning))
        {
            return;
        }
        await RunWithGameAsync(async token =>
        {
            await Task.Run(() =>
            {
                foreach (var folder in stage.Folders)
                {
                    originals.Restore(folder);
                }
            }, token);
            await _viewModel.LoadFromFolderAsync(stage.RootPath);
            RefreshGame();
        });
    }

    /// <summary>Lists changed files again. Files that did not change are not read.</summary>
    private void RefreshGame()
    {
        if (IsGameStage)
        {
            _ = _viewModel.LoadGameAsync();
        }
    }

    /// <summary>Runs one task at a time and shows what went wrong.</summary>
    private async Task RunWithGameAsync(Func<CancellationToken, Task> run)
    {
        if (_isBusyWithGame)
        {
            return;
        }
        _isBusyWithGame = true;
        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.AppStarting);
        try
        {
            await run(_lifetimeCancellation.Token);
        }
        catch (OperationCanceledException) when (_isClosed)
        {
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException
                                              or UnauthorizedAccessException or NotSupportedException)
        {
            _log.Error(exception, "Work with the game files failed");
            MessageDialog.Error("That did not work", exception.Message);
        }
        finally
        {
            _isBusyWithGame = false;
            Cursor = null;
        }
    }

    /// <summary>Fills the menu of the stage button with the stages used last.</summary>
    private void OnStageMenuOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu)
        {
            return;
        }
        menu.Items.Clear();
        foreach (var stage in _viewModel.RecentStages.Where(stage => stage.Folder != _viewModel.RootFolderPath))
        {
            Add(stage.Name, () => _ = OpenStageAsync(stage.Folder), stage.Folder);
        }
        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }
        if (_viewModel.Library.HasGame)
        {
            Add("Choose from the game…", ScenePanelView.ShowGame);
        }
        Add("Open stage folder…", () => _ = OpenFolderAsync());
        if (_viewModel.HasStage)
        {
            Add("Show stage files", () => OnShowFiles(this, new RoutedEventArgs()));
        }

        void Add(string text, Action run, string? toolTip = null)
        {
            var item = new MenuItem { Header = text.Replace("_", "__") };
            ToolTip.SetTip(item, toolTip);
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
    }

    private IReadOnlyList<PaletteEntry> BuildPaletteStages() => _viewModel.Library.Stages
        .Select(stage => new PaletteEntry($"Open stage {stage.Name}", stage.Location, () => _ = OpenStageAsync(stage.Folder)))
        .ToArray();
}
