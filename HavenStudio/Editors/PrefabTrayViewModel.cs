using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Editors;

public enum PrefabScope
{
    /// <summary>The whole game and the open stage.</summary>
    All,
    /// <summary>What the open stage can use as it is: its own models and the shared ones.</summary>
    Stage,
    /// <summary>What the open stage does not have yet.</summary>
    New
}

/// <summary>A model in the tray.</summary>
/// <param name="Source">The stage it is shown and copied from.</param>
public sealed record PrefabCard(GamePrefab Prefab, GamePrefabSource Source, bool IsInStage, ModelThumbnails Thumbnails)
{
    private const int ListedStages = 12;

    /// <summary>The open stage can use the model without copying it.</summary>
    public bool IsAvailable => IsInStage || Prefab.IsShared;
    public bool HasCollision => Prefab.Mesh != null;

    public string Title => Prefab.Title;
    public string Detail => (IsInStage, Prefab.Sources.Count) switch
    {
        _ when Prefab.IsShared => "In every stage",
        (true, _) => "In this stage",
        (_, 1) => Source.Stage.Name,
        _ => $"{Source.Stage.Name} +{Prefab.Sources.Count - 1}"
    };
    public string ToolTip =>
        $"{Prefab.Title} (0x{Prefab.Hash:X6}), {FileSize.Format(Source.Length)}\n" +
        $"In {string.Join(", ", Prefab.Sources.Select(source => source.Stage.Name).Distinct().Take(ListedStages))}" +
        (Prefab.Sources.Count > ListedStages ? "…" : string.Empty) +
        (Prefab.Mesh is { } mesh ? $"\nCollision mesh 0x{mesh.Hash:X6}" : string.Empty);
}

/// <summary>A script that placements can be added to. Without a procedure, the editor chooses.</summary>
public sealed record PlacementTarget(string? Procedure, string Title);

/// <summary>The models of the open stage and of the whole game, to place them on the map.</summary>
public sealed class PrefabTrayViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly GameLibrary _library;
    private IReadOnlyDictionary<uint, GamePrefabSource> _stageModels = new Dictionary<uint, GamePrefabSource>();
    private IReadOnlyList<GamePrefab> _gamePrefabs = [];
    private IReadOnlyList<GamePrefab> _prefabs = [];
    private string? _automaticProcedure;
    private string _filter = string.Empty;
    private string _status = string.Empty;
    private bool _withCollision = true;
    private PrefabScope _scope;
    private PrefabCard? _selected;
    private PlacementTarget _target = new(null, "Auto");

    public PrefabTrayViewModel(GameLibrary library, ModelThumbnails thumbnails)
    {
        _library = library;
        Thumbnails = thumbnails;
        Targets = [_target];
        _library.PropertyChanged += OnLibraryChanged;
    }

    public ModelThumbnails Thumbnails { get; }
    public IReadOnlyList<PrefabCard> Cards { get; private set; } = [];

    /// <summary>The scripts of the stage. The first entry leaves the choice to the editor.</summary>
    public IReadOnlyList<PlacementTarget> Targets { get; private set; }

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

    public PrefabScope Scope
    {
        get => _scope;
        set
        {
            if (_scope != value)
            {
                _scope = value;
                OnPropertyChanged();
                Refresh();
            }
        }
    }

    public PrefabCard? Selected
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

    public PlacementTarget Target
    {
        get => _target;
        set
        {
            // A list without its items has no selection for a moment.
            if (value != null && _target != value)
            {
                _target = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>New objects get the collision mesh of their model, which is copied to the stage if it has none.</summary>
    public bool WithCollision
    {
        get => _withCollision;
        set
        {
            if (_withCollision != value)
            {
                _withCollision = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The script that gets the next object. Null when the stage has none.</summary>
    public string? TargetProcedure => _target.Procedure ?? _automaticProcedure;

    public bool HasSelection => _selected != null;
    public bool NeedsGame => !_library.HasGame && !_library.IsLoading;

    /// <summary>What was placed last.</summary>
    public string Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => _status.Length > 0;

    public string Message => Cards.Count > 0
        ? string.Empty
        : _library.IsLoading ? _library.StatusText
        : _prefabs.Count > 0 ? "No model matches."
        : NeedsGame ? "Choose the folder of your game to add models from any of its stages."
        : _library.StatusText;
    public bool HasMessage => Message.Length > 0;

    /// <summary>Lists the models that the open stage has itself.</summary>
    public void SetStage(GameStage stage, IReadOnlyDictionary<uint, WorkspacePath> models, WorkspaceSnapshot snapshot)
    {
        var lengths = new Dictionary<WorkspacePath, long>();
        foreach (var file in snapshot.WithExtension(".mdn"))
        {
            lengths[file.Path] = file.Length;
        }
        _stageModels = models.ToDictionary(
            model => model.Key,
            model => new GamePrefabSource(stage, model.Value, lengths.GetValueOrDefault(model.Value)));
        Status = string.Empty;
        Collect();
    }

    /// <param name="automatic">The script that already places the objects of the stage.</param>
    public void SetProcedures(IReadOnlyList<string> procedures, string? automatic)
    {
        var selected = _target.Procedure;
        _automaticProcedure = automatic;
        Targets =
        [
            new PlacementTarget(null, automatic == null ? "Auto" : $"Auto ({automatic})"),
            .. procedures.Select(name => new PlacementTarget(name, name))
        ];
        OnPropertyChanged(nameof(Targets));
        _target = Targets.FirstOrDefault(target => target.Procedure == selected) ?? Targets[0];
        OnPropertyChanged(nameof(Target));
    }

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(_gamePrefabs, _library.Prefabs))
        {
            Collect();
        }
        else
        {
            RefreshMessage();
        }
    }

    /// <summary>
    /// Joins the models of the game with those of the stage. The stage's own copy is the one it would use. Copies of
    /// shared models often lack their textures, so those are shown from the shared stage.
    /// </summary>
    private void Collect()
    {
        _gamePrefabs = _library.Prefabs;
        var known = _gamePrefabs.Select(prefab => prefab.Hash).ToHashSet();
        _prefabs = _gamePrefabs
            .Select(prefab => !prefab.IsShared && _stageModels.TryGetValue(prefab.Hash, out var own)
                ? prefab with
                {
                    Sources = [own, .. prefab.Sources.Where(source => source.Stage.Folder != own.Stage.Folder)]
                }
                : prefab)
            .Concat(_stageModels
                .Where(model => !known.Contains(model.Key))
                .Select(model => new GamePrefab(GetTitle(model.Key, model.Value.Path), model.Key, [model.Value])))
            .OrderBy(prefab => prefab.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Refresh(keepSelected: true);
    }

    private static string GetTitle(uint hash, WorkspacePath path)
    {
        var name = Path.GetFileNameWithoutExtension(path.FileName);
        return Utils.String.IsHashName(name, out _) && DictionaryFile.TryGetLookupName(hash, out var known) ? known : name;
    }

    /// <param name="keepSelected">A new model that was just copied to the stage stays in reach, to place it again.</param>
    private void Refresh(bool keepSelected = false)
    {
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var selected = _selected?.Prefab.Hash;
        Cards = _prefabs
            .Where(prefab => _scope == PrefabScope.All ||
                             (prefab.IsShared || _stageModels.ContainsKey(prefab.Hash)) == (_scope == PrefabScope.Stage) ||
                             keepSelected && prefab.Hash == selected)
            .Select(prefab => Match(prefab, words))
            .OfType<PrefabCard>()
            // The models made for the stage would get lost between those that every stage has.
            .OrderByDescending(card => _scope == PrefabScope.Stage && !card.Prefab.IsShared)
            .ToArray();
        OnPropertyChanged(nameof(Cards));
        Selected = Cards.FirstOrDefault(card => card.Prefab.Hash == selected);
        RefreshMessage();
    }

    private void RefreshMessage()
    {
        OnPropertyChanged(nameof(NeedsGame));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }

    /// <summary>A word can name the model or its stage. The stage that was named is the one to copy from.</summary>
    private PrefabCard? Match(GamePrefab prefab, string[] words)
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
        return new PrefabCard(prefab, sources[0], _stageModels.ContainsKey(prefab.Hash), Thumbnails);

        static bool Contains(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        _library.PropertyChanged -= OnLibraryChanged;
        Thumbnails.Dispose();
    }
}
