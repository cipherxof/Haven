using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;
using ModelContextProtocol.Protocol;

namespace HavenStudio.Mcp;

/// <summary>
/// What one agent works on: the stage in a window of Haven, or a stage that is open for the agent only. Everything has
/// to run on the thread of the editors.
/// </summary>
public sealed class MapSession : IDisposable
{
    private static readonly TimeSpan LongestDrag = TimeSpan.FromSeconds(20);

    private readonly MainWindowViewModel? _window;
    private readonly Func<string?> _gameDirectory;
    private readonly StageIds _ids = new();
    private OpenStage? _stage;
    private (string? Folder, Endianness ByteOrder)? _loadedGame;
    private string? _message;

    /// <summary>Opens stages without a window.</summary>
    /// <param name="gameDirectory">The folder of the selected game, which can change with it.</param>
    public MapSession(GameLibrary library, Func<string?> gameDirectory)
    {
        Library = library;
        _gameDirectory = gameDirectory;
        MessageDialog.Shown += ReceiveMessage;
    }

    /// <summary>Works on what is open in a window, together with its user.</summary>
    public MapSession(MainWindowViewModel window)
    {
        _window = window;
        Library = window.Library;
        _gameDirectory = () => SettingsStore.Current.GameDirectory;
        MessageDialog.Shown += ReceiveMessage;
    }

    /// <summary>Tells the user of the window who is working there.</summary>
    public void Connect(Implementation? agent) => _window?.Agents.Connect(this, agent?.Title ?? agent?.Name);

    public GameLibrary Library { get; }
    public bool IsInWindow => _window != null;

    /// <summary>The stage that the agent looked at last.</summary>
    public OpenStage Stage
    {
        get
        {
            if (_window == null)
            {
                return _stage ?? throw new ToolException("No stage is open. Use open_stage first.");
            }
            if (_stage != null && !_stage.IsOpen)
            {
                throw new ToolException(
                    $"The user opened {_window.StageName} in the Haven window since you looked at {_stage.Name}. Nothing was changed. Use get_stage to go on with what is open now.");
            }
            return _stage ?? LookAtWindow();
        }
    }

    /// <summary>Takes over what the user of the window has open now.</summary>
    public OpenStage LookAtStage() => _window == null ? Stage : LookAtWindow();

    private OpenStage LookAtWindow()
    {
        if (_window!.Workspace == null)
        {
            throw new ToolException("No stage is open in the Haven window. Use open_stage to open one there.");
        }
        return _stage is { IsOpen: true } ? _stage : Show(_window);
    }

    /// <summary>
    /// The stage, once it can be changed without getting in the way of the user. The user of a window has to wait until
    /// <see cref="EndEdit"/>.
    /// </summary>
    public async Task<OpenStage> BeginEditAsync()
    {
        await WaitUntilLoadedAsync();
        var stage = Stage;
        for (var waited = TimeSpan.Zero; stage.Map.IsManipulating; waited += TimeSpan.FromMilliseconds(50))
        {
            if (waited > LongestDrag)
            {
                throw new ToolException("The user is moving something in the Haven window. Nothing was changed. Try again in a moment.");
            }
            await Task.Delay(50);
        }
        _window?.Agents.BeginEdit(this);
        try
        {
            await stage.Script.ApplyTextAsync();
        }
        catch (InvalidDataException exception)
        {
            throw new ToolException(
                $"The user is editing the script in the Haven window, and it does not compile now. Nothing was changed. Ask the user to finish that first.\n{exception.Message}");
        }
        return stage;
    }

    public void EndEdit() => _window?.Agents.EndEdit(this);

    /// <summary>Waits for what the user of the window opens.</summary>
    public async Task WaitUntilLoadedAsync()
    {
        while (_window is { IsLoadingStage: true })
        {
            await Task.Delay(20);
        }
        if (_stage is { IsOpen: true } stage)
        {
            await stage.WaitUntilLoadedAsync();
        }
    }

    /// <summary>Takes what an editor would show in a window.</summary>
    private void ReceiveMessage(string message) => _message = message;

    /// <summary>Lists the game, unless that was done before.</summary>
    public async Task LoadGameAsync()
    {
        if (_window != null)
        {
            while (Library.IsLoading)
            {
                await Task.Delay(50);
            }
            return;
        }
        var game = (_gameDirectory(), EndianBinaryReader.DefaultEndianness);
        if (_loadedGame != game)
        {
            await Library.LoadAsync(game.Item1, game.Item2);
            _loadedGame = game;
        }
    }

    /// <summary>Opens another stage. Without a window, the one that is open now stays open when that fails.</summary>
    /// <param name="folder">Null goes on with the stage in the window.</param>
    /// <param name="game">Null is the selected game.</param>
    public async Task<OpenStage> OpenAsync(string? folder, GameType? game, bool discardChanges, CancellationToken cancellationToken)
    {
        await WaitUntilLoadedAsync();
        folder = string.IsNullOrWhiteSpace(folder) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (folder != null && !Directory.Exists(folder))
        {
            throw new ToolException($"The folder {folder} does not exist.");
        }
        if (_window != null)
        {
            return await OpenInWindowAsync(_window, folder, game, discardChanges);
        }
        if (folder == null)
        {
            throw new ToolException("The folder of the stage is missing. Use list_stages to find it.");
        }
        if (_stage is { Map.UnsavedDocuments: { Count: > 0 } unsaved } && !discardChanges)
        {
            throw new ToolException(
                $"{_stage.Name} has unsaved changes in {string.Join(", ", unsaved)}. Save them with save_stage, or pass discard_changes to lose them.");
        }

        var settings = SettingsStore.Current;
        var gameBefore = settings.SelectedGame;
        settings.SelectedGame = game ?? gameBefore;
        MainWindowViewModel? editors = null;
        try
        {
            // The originals of a stage are only kept when the game is known before the first change.
            await LoadGameAsync();
            editors = new MainWindowViewModel(Library);
            // Nobody sees this map, so its light would be calculated for nothing after every edit.
            editors.MapEditor.Shading = ViewportShading.Shaded;
            await LoadAsync(editors, folder);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            // The stage from before is still open and still belongs to its game.
            settings.SelectedGame = gameBefore;
            editors?.Dispose();
            throw;
        }
        var before = _stage;
        Show(editors);
        before?.Editors.Dispose();
        return _stage!;
    }

    private async Task<OpenStage> OpenInWindowAsync(
        MainWindowViewModel window, string? folder, GameType? game, bool discardChanges)
    {
        if (folder == null || StageFolders.Find(folder).Root == window.Workspace?.RootPath)
        {
            return LookAtWindow();
        }
        if (game != null && game != SettingsStore.Current.SelectedGame)
        {
            throw new ToolException(
                "The Haven window is set to another game. Ask the user to change it in the preferences, or open the stage in the background.");
        }
        if (window.MapEditor.UnsavedDocuments is { Count: > 0 } unsaved)
        {
            throw new ToolException(
                $"{window.StageName} has unsaved changes in {string.Join(", ", unsaved)} in the Haven window. " +
                (discardChanges ? "Only the user can discard them there. " : string.Empty) +
                "Ask the user to save or discard them, or open the stage in the background.");
        }
        // A folder without a stage must not replace what the user has open.
        var files = new WorkspaceCatalog(folder, EndianBinaryReader.DefaultEndianness);
        ExpectStage(folder, await files.ScanAsync());
        await LoadAsync(window, folder);
        return Show(window);
    }

    private async Task LoadAsync(MainWindowViewModel editors, string folder)
    {
        _message = null;
        try
        {
            await editors.LoadFromFolderAsync(folder);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw CannotOpen(folder, exception.Message);
        }
        ExpectStage(folder, editors.WorkspaceSnapshot!);
        if (editors.WorkspaceSnapshot!.WithExtension(".geom").FirstOrDefault() is { } geometry &&
            !editors.CollisionEditor.HasGeomLoaded)
        {
            throw CannotOpen(folder, _message ?? $"{geometry.Name} could not be read.");
        }
    }

    private static void ExpectStage(string folder, WorkspaceSnapshot files)
    {
        if (!files.WithExtension(".geom").Any() && !files.WithExtension(".gcx").Any())
        {
            throw new ToolException(
                $"{folder} is not a stage, because it has no .gcx and no .geom file. Use list_stages to find one.");
        }
    }

    private static ToolException CannotOpen(string folder, string reason) => new(
        $"{Path.GetFileName(folder)} could not be opened: {reason}\n\nIt was read as a {Describe(EndianBinaryReader.DefaultEndianness)} stage. If it belongs to the other game, pass the game to open_stage.");

    private static string Describe(Endianness byteOrder) =>
        byteOrder == Endianness.Big ? "Metal Gear Solid 4 or Metal Gear Online 2" : GameType.MetalGearArcade.GetName();

    private OpenStage Show(MainWindowViewModel editors)
    {
        _stage?.Dispose();
        _ids.Clear();
        return _stage = new OpenStage(editors, _ids);
    }

    public void Dispose()
    {
        MessageDialog.Shown -= ReceiveMessage;
        _window?.Agents.Disconnect(this);
        _stage?.Dispose();
        if (_window == null)
        {
            _stage?.Editors.Dispose();
        }
        _stage = null;
    }
}
