using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Services.Game;
using HavenStudio.Utils;

namespace HavenStudio.Mcp;

/// <summary>The stage that an agent works on. Everything has to run on the thread of the editors.</summary>
public sealed class MapSession : IDisposable
{
    private readonly Func<string?> _gameDirectory;
    private readonly StageIds _ids = new();
    private OpenStage? _stage;
    private (string? Folder, Endianness ByteOrder)? _loadedGame;
    private string? _message;

    /// <param name="gameDirectory">The folder of the selected game, which can change with it.</param>
    public MapSession(GameLibrary library, Func<string?> gameDirectory)
    {
        Library = library;
        _gameDirectory = gameDirectory;
        MessageDialog.Shown += ReceiveMessage;
    }

    public GameLibrary Library { get; }

    public OpenStage Stage => _stage ?? throw new ToolException("No stage is open. Use open_stage first.");

    /// <summary>The stage, once all edits of the script text are part of it.</summary>
    public async Task<OpenStage> BeginEditAsync()
    {
        var stage = Stage;
        await stage.WaitUntilLoadedAsync();
        await stage.Script.ApplyTextAsync();
        return stage;
    }

    /// <summary>Takes what an editor would show in a window.</summary>
    private void ReceiveMessage(string message) => _message = message;

    /// <summary>Lists the game, unless that was done before.</summary>
    public async Task LoadGameAsync()
    {
        var game = (_gameDirectory(), EndianBinaryReader.DefaultEndianness);
        if (_loadedGame != game)
        {
            await Library.LoadAsync(game.Item1, game.Item2);
            _loadedGame = game;
        }
    }

    /// <summary>Opens another stage. The one that is open now stays open when that fails.</summary>
    /// <param name="game">Null is the selected game.</param>
    public async Task<OpenStage> OpenAsync(string folder, GameType? game, bool discardChanges, CancellationToken cancellationToken)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Directory.Exists(folder))
        {
            throw new ToolException($"The folder {folder} does not exist.");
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
        if (!editors.WorkspaceSnapshot!.WithExtension(".geom").Any() && !editors.WorkspaceSnapshot.WithExtension(".gcx").Any())
        {
            throw new ToolException(
                $"{folder} is not a stage, because it has no .gcx and no .geom file. Use list_stages to find one.");
        }
        if (editors.WorkspaceSnapshot.WithExtension(".geom").FirstOrDefault() is { } geometry &&
            !editors.CollisionEditor.HasGeomLoaded)
        {
            throw CannotOpen(folder, _message ?? $"{geometry.Name} could not be read.");
        }
    }

    private static ToolException CannotOpen(string folder, string reason) => new(
        $"{Path.GetFileName(folder)} could not be opened: {reason}\n\nIt was read as a {Describe(EndianBinaryReader.DefaultEndianness)} stage. If it belongs to the other game, pass the game to open_stage.");

    private static string Describe(Endianness byteOrder) =>
        byteOrder == Endianness.Big ? "Metal Gear Solid 4 or Metal Gear Online 2" : "Metal Gear Arcade";

    private OpenStage Show(MainWindowViewModel editors)
    {
        _stage?.Dispose();
        _ids.Clear();
        return _stage = new OpenStage(editors, _ids);
    }

    public void Dispose()
    {
        MessageDialog.Shown -= ReceiveMessage;
        _stage?.Dispose();
        _stage?.Editors.Dispose();
        _stage = null;
    }
}
