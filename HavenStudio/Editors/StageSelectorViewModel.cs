using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HavenStudio.Services.Game;

namespace HavenStudio.Editors;

/// <summary>A stage in the selector, or the heading above a group of them.</summary>
/// <param name="Folder">Null for a heading.</param>
public sealed record StageRow(string Title, string Detail = "", string? Folder = null, bool IsOpen = false)
{
    public bool IsStage => Folder != null;
}

/// <summary>
/// A short list of the stages of the selected game to switch to another one. The game browser has all of its files.
/// </summary>
public sealed class StageSelectorViewModel : INotifyPropertyChanged, IDisposable
{
    private const int MaximumRecent = 4;

    private readonly GameLibrary _library;
    private readonly Func<GameType> _getGame;
    private readonly Func<string?> _getOpenFolder;
    private readonly Func<IEnumerable<string>> _getRecentFolders;
    private GameIndex? _index;
    private string _filter = string.Empty;
    private int _selectedIndex = -1;

    /// <param name="getOpenFolder">The folder of the stage that is open. Null while another one is being opened.</param>
    /// <param name="getRecentFolders">The stages opened last, newest first. They can be outside the game.</param>
    public StageSelectorViewModel(
        GameLibrary library,
        Func<GameType> getGame,
        Func<string?> getOpenFolder,
        Func<IEnumerable<string>> getRecentFolders)
    {
        _library = library;
        _getGame = getGame;
        _getOpenFolder = getOpenFolder;
        _getRecentFolders = getRecentFolders;
        _library.PropertyChanged += OnLibraryChanged;
    }

    public string GameName => _getGame().GetName();
    public bool NeedsGame => !_library.HasGame && !_library.IsLoading;
    public IReadOnlyList<StageRow> Rows { get; private set; } = [];
    public string Message { get; private set; } = string.Empty;
    public bool HasMessage => Message.Length > 0;

    public string Filter
    {
        get => _filter;
        set
        {
            value ??= string.Empty;
            if (_filter != value)
            {
                _filter = value;
                OnPropertyChanged();
                Refresh(selected: null);
            }
        }
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (_selectedIndex != value)
            {
                _selectedIndex = value;
                OnPropertyChanged();
            }
        }
    }

    public StageRow? Selected => Rows.ElementAtOrDefault(_selectedIndex) is { IsStage: true } row ? row : null;

    /// <summary>
    /// The folder of the selected stage. Null when it is open already, because opening it again would lose its undo
    /// history.
    /// </summary>
    public string? GetFolderToOpen() => Selected?.Folder is { } folder && folder != _getOpenFolder() ? folder : null;

    /// <summary>Shows what is there now. The open stage and the ones before it change without a notice.</summary>
    public void Open()
    {
        _filter = string.Empty;
        OnPropertyChanged(nameof(Filter));
        OnPropertyChanged(nameof(GameName));
        Refresh(selected: null);
    }

    public void MoveSelection(int step)
    {
        for (var index = _selectedIndex + step; index >= 0 && index < Rows.Count; index += step)
        {
            if (Rows[index].IsStage)
            {
                SelectedIndex = index;
                return;
            }
        }
    }

    /// <summary>
    /// Leaves out stages in the folders of other games. Their files have another byte order, so they would not open.
    /// </summary>
    public static IEnumerable<string> WithoutOtherGames(
        IEnumerable<string> stages, string? game, IEnumerable<string?> otherGames)
    {
        var others = otherGames.OfType<string>().ToArray();
        return stages.Where(stage =>
            game != null && Services.Workspace.StageFolders.IsInside(stage, game) ||
            !others.Any(other => Services.Workspace.StageFolders.IsInside(stage, other)));
    }

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(_index, _library.Index))
        {
            _index = _library.Index;
            Refresh(Selected?.Folder);
        }
        else
        {
            // Progress must not rebuild the list under the pointer.
            RefreshMessage();
        }
    }

    private void Refresh(string? selected)
    {
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Rows = words.Length > 0
            ? _library.Stages.Select(CreateRow).Concat(FindRecent(isInGame: false))
                .Where(row => words.All(word => $"{row.Title} {row.Detail}".Contains(word, StringComparison.OrdinalIgnoreCase)))
                .ToArray()
            :
            [
                .. AddHeading("Recent", FindRecent().Where(row => !row.IsOpen).Take(MaximumRecent)),
                .. AddHeading("Maps", FindMaps().Select(CreateRow))
            ];
        OnPropertyChanged(nameof(Rows));

        var rows = Rows.ToList();
        var index = rows.FindIndex(row => row.IsStage && row.Folder == selected);
        if (index < 0 && words.Length == 0)
        {
            index = rows.FindIndex(row => row.IsOpen);
        }
        // The list drops its selection when it gets new rows, so the same index has to be set again.
        _selectedIndex = index >= 0 ? index : rows.FindIndex(row => row.IsStage);
        OnPropertyChanged(nameof(SelectedIndex));
        RefreshMessage();
    }

    private static IEnumerable<StageRow> AddHeading(string heading, IEnumerable<StageRow> stages)
    {
        var rows = stages.ToArray();
        return rows.Length > 0 ? rows.Prepend(new StageRow(heading)) : [];
    }

    /// <summary>The stages with something to walk on. Without any, the game is of a kind that has none to tell by.</summary>
    private IReadOnlyList<GameStage> FindMaps()
    {
        var maps = _library.Stages.Where(stage => _library.Index!.HasMap(stage)).ToArray();
        return maps.Length > 0 ? maps : _library.Stages;
    }

    /// <param name="isInGame">False leaves out the stages that the game's own list has.</param>
    private IEnumerable<StageRow> FindRecent(bool isInGame = true) => _getRecentFolders()
        .Where(Directory.Exists)
        .Select(folder => _library.Index?.GetStage(folder) is { } stage
            ? isInGame ? CreateRow(stage) : null
            : CreateRow(
                Path.GetFileName(folder),
                folder,
                string.Join('/', folder.Split(Path.DirectorySeparatorChar)[..^1].TakeLast(2))))
        .OfType<StageRow>()
        .DistinctBy(row => row.Folder);

    private StageRow CreateRow(GameStage stage) => CreateRow(
        stage.Name,
        stage.Folder,
        // Most names are there once, and then the place says nothing.
        _library.Stages.Count(other => other.Name.Equals(stage.Name, StringComparison.OrdinalIgnoreCase)) > 1
            ? stage.Location
            : null);

    private StageRow CreateRow(string name, string folder, string? place)
    {
        var title = StageTitles.Find(_getGame(), name);
        return new StageRow(
            title ?? name,
            string.Join(" · ", new[] { title == null ? null : name, place }.Where(part => !string.IsNullOrEmpty(part))),
            folder,
            folder == _getOpenFolder());
    }

    private void RefreshMessage()
    {
        var hidden = _library.HasGame ? _library.Stages.Count - FindMaps().Count : 0;
        Message = this switch
        {
            { NeedsGame: true } when _library.StatusText.Length == 0 => $"Choose the folder of {GameName} to see its stages here.",
            _ when _library.Stages.Count == 0 => _library.StatusText,
            _ when Rows.Count == 0 => "No stage matches.",
            _ when _filter.Trim().Length == 0 && hidden > 0 =>
                $"{hidden} {(hidden == 1 ? "stage has" : "stages have")} no map. Type a name to find {(hidden == 1 ? "it" : "them")}.",
            _ => string.Empty
        };
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(NeedsGame));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose() => _library.PropertyChanged -= OnLibraryChanged;
}
