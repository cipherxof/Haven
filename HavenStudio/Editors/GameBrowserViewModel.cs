using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using IoPath = System.IO.Path;
using HavenStudio.Utils;

namespace HavenStudio.Editors;

/// <summary>A folder, stage, archive or file of the game. Children are made when the tree asks for them.</summary>
public sealed class GameNode
{
    private readonly GameBrowserViewModel _browser;
    private readonly Lazy<IReadOnlyList<GameNode>> _children;

    internal GameNode(
        GameBrowserViewModel browser,
        string name,
        WorkspacePath path,
        GameStage? stage,
        bool isFolder,
        string detail,
        Func<IReadOnlyList<GameNode>>? loadChildren)
    {
        _browser = browser;
        Name = name;
        Path = path;
        Stage = stage;
        IsFolder = isFolder;
        Detail = detail;
        Icon = new FileNode(name, path, [], isFolder || loadChildren != null);
        _children = new Lazy<IReadOnlyList<GameNode>>(loadChildren ?? (() => []));
    }

    public string Name { get; }
    public WorkspacePath Path { get; }
    public GameStage? Stage { get; }
    public bool IsFolder { get; }
    public bool IsStage => Stage != null;
    public bool IsArchive => !IsFolder && Icon.IsArchive;
    public bool IsFile => !IsFolder;
    public string Detail { get; }
    public FileNode Icon { get; }
    public IReadOnlyList<GameNode> Children => _children.Value;

    public bool IsExpanded
    {
        get => _browser.IsExpanded(this);
        set => _browser.SetExpanded(this, value);
    }
}

/// <summary>Every file of the game, as a tree or as a list of search results.</summary>
public sealed class GameBrowserViewModel : INotifyPropertyChanged, IDisposable
{
    private const int MaximumResults = 400;
    private const int MinimumFilterLength = 2;

    private readonly GameLibrary _library;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private GameIndex? _index;
    private Dictionary<string, GameStage> _stages = [];
    private ILookup<string, GameFile> _filesByFolder = Array.Empty<GameFile>().ToLookup(_ => string.Empty);
    private ILookup<string, string> _foldersByParent = Array.Empty<string>().ToLookup(_ => string.Empty);
    private string _filter = string.Empty;
    private int? _matchCount;

    public GameBrowserViewModel(GameLibrary library)
    {
        _library = library;
        _library.PropertyChanged += OnLibraryChanged;
    }

    /// <summary>The top of the tree, or the search results.</summary>
    public IReadOnlyList<GameNode> Nodes { get; private set; } = [];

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
                Refresh();
            }
        }
    }

    public bool NeedsGame => !_library.HasGame && !_library.IsLoading;
    public bool HasGame => _library.HasGame;
    public string Message { get; private set; } = string.Empty;
    public bool HasMessage => Message.Length > 0;

    internal bool IsExpanded(GameNode node) => _expanded.Contains(node.Path.ToString());

    internal void SetExpanded(GameNode node, bool isExpanded)
    {
        if (isExpanded)
        {
            _expanded.Add(node.Path.ToString());
        }
        else
        {
            _expanded.Remove(node.Path.ToString());
        }
    }

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(_index, _library.Index))
        {
            var isOtherGame = _index?.Root != _library.Index?.Root;
            _index = _library.Index;
            IndexFolders();
            if (isOtherGame)
            {
                ShowStages();
            }
            Refresh();
        }
        else
        {
            // Progress must not rebuild the tree under the pointer.
            RefreshMessage();
        }
    }

    private void IndexFolders()
    {
        var files = _index?.Files ?? [];
        _stages = _library.Stages.ToDictionary(stage => stage.Folder, StringComparer.Ordinal);
        _filesByFolder = files.ToLookup(file => ParentOf(file.Path), StringComparer.Ordinal);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in _filesByFolder)
        {
            for (var folder = group.Key; folder.Length > 0 && folders.Add(folder); folder = ParentOf(folder))
            {
            }
        }
        _foldersByParent = folders.Order(StringComparer.OrdinalIgnoreCase).ToLookup(ParentOf, StringComparer.Ordinal);
    }

    /// <summary>Expands the tree down to the stages.</summary>
    private void ShowStages()
    {
        _expanded.Clear();
        foreach (var location in _library.Stages.Select(stage => stage.Location).Distinct())
        {
            for (var folder = location.Replace('/', IoPath.DirectorySeparatorChar); folder.Length > 0; folder = ParentOf(folder))
            {
                _expanded.Add(WorkspacePath.Physical(IoPath.Combine(_index!.Root, folder)).ToString());
            }
        }
    }

    private void Refresh()
    {
        var filter = _filter.Trim();
        _matchCount = null;
        if (_index == null)
        {
            Nodes = [];
        }
        else if (filter.Length < MinimumFilterLength)
        {
            Nodes = CreateFolderContents(string.Empty);
        }
        else
        {
            var matches = Search(filter).Take(MaximumResults + 1).ToArray();
            _matchCount = matches.Length;
            Nodes = matches.Take(MaximumResults).ToArray();
        }
        OnPropertyChanged(nameof(Nodes));
        RefreshMessage();
    }

    private void RefreshMessage()
    {
        Message = _matchCount switch
        {
            _ when _library.IsLoading || _library.Stages.Count == 0 => _library.StatusText,
            0 => "Nothing in the game matches the filter.",
            > MaximumResults => $"These are the first {MaximumResults} matches.",
            _ => string.Empty
        };
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(NeedsGame));
        OnPropertyChanged(nameof(HasGame));
    }

    /// <summary>Finds stages first, then files, including those inside archives.</summary>
    private IEnumerable<GameNode> Search(string filter)
    {
        foreach (var stage in _library.Stages.Where(stage => Matches(stage.Name)))
        {
            yield return CreateFolder(IoPath.GetRelativePath(_index!.Root, stage.Folder), stage.Location);
        }
        foreach (var file in _index!.Files)
        {
            if (Matches(IoPath.GetFileName(file.Path)))
            {
                yield return CreateFile(file, LastFolders(file.Path, 1));
            }
            foreach (var entry in file.Entries ?? [])
            {
                if (Matches(entry.Name))
                {
                    yield return CreateEntry(file, entry.Name, LastFolders(IoPath.Combine(file.Path, entry.Name), 2));
                }
            }
        }

        bool Matches(string name) => name.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private IReadOnlyList<GameNode> CreateFolderContents(string folder) =>
    [
        .. _foldersByParent[folder].Select(child => CreateFolder(child, null)),
        .. _filesByFolder[folder].Select(file => CreateFile(file, null))
    ];

    private GameNode CreateFolder(string folder, string? detail)
    {
        var path = IoPath.GetFullPath(IoPath.Combine(_index!.Root, folder));
        return new GameNode(
            this,
            IoPath.GetFileName(path),
            WorkspacePath.Physical(path),
            _stages.GetValueOrDefault(path),
            isFolder: true,
            detail ?? string.Empty,
            () => CreateFolderContents(folder == "." ? string.Empty : folder));
    }

    private GameNode CreateFile(GameFile file, string? detail) => new(
        this,
        IoPath.GetFileName(file.Path),
        WorkspacePath.Physical(IoPath.Combine(_index!.Root, file.Path)),
        stage: null,
        isFolder: false,
        detail ?? FileSize.Format(file.Length),
        file.Entries is { Count: > 0 } entries
            ? () => entries
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .Select(entry => CreateEntry(file, entry.Name, FileSize.Format(entry.Length)))
                .ToArray()
            : null);

    private GameNode CreateEntry(GameFile file, string name, string detail) => new(
        this,
        name,
        WorkspacePath.ArchiveEntry(IoPath.Combine(_index!.Root, file.Path), name),
        stage: null,
        isFolder: false,
        detail,
        loadChildren: null);

    /// <summary>The folders right above a file. The first ones are the same for most of the game.</summary>
    private static string LastFolders(string path, int count) =>
        string.Join('/', ParentOf(path).Split(IoPath.DirectorySeparatorChar).TakeLast(count));

    private static string ParentOf(string path) => IoPath.GetDirectoryName(path) ?? string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose() => _library.PropertyChanged -= OnLibraryChanged;
}
