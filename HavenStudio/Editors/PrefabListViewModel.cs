using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using HavenStudio.Services.Game;
using HavenStudio.Utils;

namespace HavenStudio.Editors;

public sealed record PrefabRow(GamePrefab Prefab, GamePrefabSource Source, bool IsInStage)
{
    public string Title => Prefab.Title;
    public string Detail => Prefab.Sources.Count == 1
        ? Source.Stage.Name
        : $"{Source.Stage.Name} +{Prefab.Sources.Count - 1}";
    public string ToolTip =>
        $"{Prefab.Title} (0x{Prefab.Hash:X6})\n{FileSize.Format(Source.Length)}\nIn {string.Join(", ", Prefab.Sources.Take(12).Select(source => source.Stage.Name).Distinct())}" +
        (Prefab.Sources.Count > 12 ? "…" : string.Empty);
}

/// <summary>The models of the whole game, to place in the open stage.</summary>
public sealed class PrefabListViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly GameLibrary _library;
    private IReadOnlySet<uint> _stageModels = new HashSet<uint>();
    private IReadOnlyList<GamePrefab> _prefabs = [];
    private string _filter = string.Empty;
    private bool _showsOnlyNew;
    private PrefabRow? _selected;

    public PrefabListViewModel(GameLibrary library)
    {
        _library = library;
        _library.PropertyChanged += OnLibraryChanged;
    }

    public IReadOnlyList<PrefabRow> Rows { get; private set; } = [];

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

    public bool ShowsOnlyNew
    {
        get => _showsOnlyNew;
        set
        {
            if (_showsOnlyNew != value)
            {
                _showsOnlyNew = value;
                OnPropertyChanged();
                Refresh();
            }
        }
    }

    public PrefabRow? Selected
    {
        get => _selected;
        set
        {
            if (_selected != value)
            {
                _selected = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => _selected != null;
    public bool NeedsGame => !_library.HasGame && !_library.IsLoading;
    public bool HasList => _library.Prefabs.Count > 0;
    public string Message => HasList
        ? Rows.Count == 0 ? "No model matches the filter." : string.Empty
        : _library.StatusText;
    public bool HasMessage => Message.Length > 0;

    /// <summary>Tells which models the open stage has.</summary>
    public void SetStageModels(IEnumerable<uint> hashes)
    {
        _stageModels = hashes.ToHashSet();
        Refresh();
    }

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(_prefabs, _library.Prefabs))
        {
            Refresh();
        }
        else
        {
            RefreshMessage();
        }
    }

    private void Refresh()
    {
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var selected = _selected?.Prefab.Hash;
        _prefabs = _library.Prefabs;
        Rows = _prefabs
            .Where(prefab => !_showsOnlyNew || !_stageModels.Contains(prefab.Hash))
            .Select(prefab => Match(prefab, words))
            .OfType<PrefabRow>()
            .ToArray();
        OnPropertyChanged(nameof(Rows));
        Selected = Rows.FirstOrDefault(row => row.Prefab.Hash == selected);
        RefreshMessage();
    }

    private void RefreshMessage()
    {
        OnPropertyChanged(nameof(NeedsGame));
        OnPropertyChanged(nameof(HasList));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }

    /// <summary>A word can name the model or its stage. The stage that was named is the one to copy from.</summary>
    private PrefabRow? Match(GamePrefab prefab, string[] words)
    {
        var sources = prefab.Sources;
        foreach (var word in words)
        {
            if (Contains(prefab.Title, word) || Contains($"0x{prefab.Hash:x6}", word))
            {
                continue;
            }
            sources = sources.Where(source => Contains(source.Stage.Name, word)).ToArray();
            if (sources.Count == 0)
            {
                return null;
            }
        }
        return new PrefabRow(prefab, sources[0], _stageModels.Contains(prefab.Hash));

        static bool Contains(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose() => _library.PropertyChanged -= OnLibraryChanged;
}
