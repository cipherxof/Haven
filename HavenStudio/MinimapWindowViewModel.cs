using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Services;
using Serilog;

namespace HavenStudio;

/// <summary>A sign or a spawn on the map.</summary>
public sealed class MapPlace(CollisionEffectViewModel marker, string name)
{
    public CollisionEffectViewModel Marker { get; } = marker;
    public string Name { get; } = name;
    public string MarkerName => Marker.DisplayName;

    /// <summary>Null for a spawn.</summary>
    public MapSign? Sign { get; init; }
    public int? Number { get; init; }
    public SpawnSide? Side { get; init; }
    public bool IsRespawn { get; init; }
}

/// <summary>Spawns that are shown and hidden together.</summary>
public sealed class MapSpawnGroup(GameMapSpawns spawns, bool isShown, Action<MapSpawnGroup> changed)
{
    private bool _isShown = isShown;

    public string Name { get; } = spawns.Name;
    public SpawnSide? Side { get; } = spawns.Side;
    public bool IsRespawn { get; } = spawns.IsRespawn;
    public IReadOnlyList<MapPlace> Places { get; } =
        [.. spawns.Markers.Select(marker => new MapPlace(marker, spawns.Name) { Side = spawns.Side, IsRespawn = spawns.IsRespawn })];

    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown != value)
            {
                _isShown = value;
                changed(this);
            }
        }
    }
}

/// <summary>
/// The open stage from above, with the signs of the game for one mode. It follows the stage, the mode and every edit.
/// </summary>
public sealed class MinimapWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<MinimapWindowViewModel>();

    private readonly MainWindowViewModel _editors;
    private readonly MapEditorViewModel _map;
    private readonly HashSet<string> _hiddenSpawns = [];
    private GameModeOption _mode;
    private MinimapViewModel.MinimapLevel? _selectedLevel;
    private MapPlace? _hovered;
    private CancellationTokenSource? _reading;
    private bool _isDisposed;

    public MinimapWindowViewModel(MainWindowViewModel editors)
    {
        _editors = editors ?? throw new ArgumentNullException(nameof(editors));
        _map = editors.MapEditor;
        Modes = [.. _map.GameModes.Where(option => option.Mode != null)];
        _mode = _map.HasGameMode ? _map.SelectedGameMode : Modes.First(option => option.Mode == GameMode.TeamDeathmatch);
        _editors.PropertyChanged += OnEditorsChanged;
        _editors.Minimap.PropertyChanged += OnMinimapChanged;
        _editors.ViewportControl.ViewChanged += ShowCamera;
        _editors.CollisionEditor.EffectChanged += OnMarkerMoved;
        _map.PropertyChanged += OnMapChanged;
        _map.MarkersChanged += Refresh;
        ChooseLevels();
        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when the map has to be drawn again.</summary>
    public event Action? MapChanged;

    public string Title => _editors.HasStage ? $"Map — {_editors.StageName}" : "Map";

    public IReadOnlyList<GameModeOption> Modes { get; }

    /// <summary>
    /// The same mode as in the 3D view. While that shows the effects of all modes, the map stays at the last one.
    /// </summary>
    public GameModeOption SelectedMode
    {
        get => _mode;
        set
        {
            if (value != null && value != _mode)
            {
                _map.SelectedGameMode = value;
            }
        }
    }

    public bool IsSmallRoom
    {
        get => _map.IsSmallRoom;
        set => _map.IsSmallRoom = value;
    }

    /// <summary>The floors that the game lays over each other.</summary>
    public IReadOnlyList<MinimapViewModel.MinimapLevel> Levels { get; private set; } = [];
    public bool HasFloors => Levels.Count > 1;

    /// <summary>The floor that is drawn clearly. The others are only faint.</summary>
    public MinimapViewModel.MinimapLevel? SelectedLevel
    {
        get => _selectedLevel;
        set
        {
            if (value != null && value != _selectedLevel)
            {
                _selectedLevel = value;
                OnPropertyChanged();
                MapChanged?.Invoke();
            }
        }
    }

    /// <summary>The width of the map divided by its height.</summary>
    public double AspectRatio => SelectedLevel?.Image.Size.AspectRatio ?? 1;

    /// <summary>How world positions map to the picture. Null without a stage.</summary>
    public MinimapPlane? Plane { get; private set; }
    public MinimapCamera? Camera { get; private set; }

    public IReadOnlyList<MapPlace> Signs { get; private set; } = [];
    public IReadOnlyList<MapSpawnGroup> Spawns { get; private set; } = [];
    public bool HasSigns => Signs.Count > 0;
    public bool HasSpawns => Spawns.Count > 0;

    /// <summary>What can be clicked, in the order in which it is drawn.</summary>
    public IEnumerable<MapPlace> Places => Spawns.Where(group => group.IsShown).SelectMany(group => group.Places).Concat(Signs);

    /// <summary>Why something is missing on the map. Empty when nothing is.</summary>
    public string Message { get; private set; } = string.Empty;
    public bool HasMessage => Message.Length > 0;
    public bool CanDrawPicture => _editors.HasStage && Levels.Count == 0 && _editors.Minimap.CanGenerate;

    /// <summary>What is under the pointer, on the map or in the list.</summary>
    public MapPlace? Hovered
    {
        get => _hovered;
        set
        {
            if (_hovered != value)
            {
                _hovered = value;
                OnPropertyChanged();
                MapChanged?.Invoke();
            }
        }
    }

    /// <summary>What is selected in the 3D view.</summary>
    public CollisionEffectViewModel? SelectedMarker => (_map.SelectedEntity as EffectEntity)?.Effect;

    /// <summary>The last reading of the mode, for tests.</summary>
    public Task RefreshTask { get; private set; } = Task.CompletedTask;

    /// <summary>Selects the marker in the 3D view and moves the camera to it.</summary>
    public void Show(MapPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        _editors.ShowMap();
        _map.CloseCameraView();
        _editors.SceneHost.LookFromAbove();
        _map.Show(new MarkerTarget(place.Marker.Effect));
    }

    public void Dispose()
    {
        _isDisposed = true;
        _reading?.Cancel();
        _editors.PropertyChanged -= OnEditorsChanged;
        _editors.Minimap.PropertyChanged -= OnMinimapChanged;
        _editors.ViewportControl.ViewChanged -= ShowCamera;
        _editors.CollisionEditor.EffectChanged -= OnMarkerMoved;
        _map.PropertyChanged -= OnMapChanged;
        _map.MarkersChanged -= Refresh;
    }

    private void OnEditorsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.StageName) or nameof(MainWindowViewModel.HasStage))
        {
            OnPropertyChanged(nameof(Title));
        }
    }

    private void OnMinimapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MinimapViewModel.HasLevels))
        {
            ChooseLevels();
            FindPlane();
            UpdateMessage();
        }
    }

    private void OnMapChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MapEditorViewModel.SelectedGameMode) when _map.HasGameMode:
                _mode = _map.SelectedGameMode;
                OnPropertyChanged(nameof(SelectedMode));
                Refresh();
                break;
            case nameof(MapEditorViewModel.IsSmallRoom):
                OnPropertyChanged(nameof(IsSmallRoom));
                ChooseLevels();
                Refresh();
                break;
            case nameof(MapEditorViewModel.HasGameModes):
                // This comes with every new script.
                Refresh();
                break;
            case nameof(MapEditorViewModel.SelectedEntity):
                OnPropertyChanged(nameof(SelectedMarker));
                MapChanged?.Invoke();
                break;
        }
    }

    private void OnMarkerMoved(GeoEffect marker) => MapChanged?.Invoke();

    private void ChooseLevels()
    {
        var all = _editors.Minimap.Levels;
        var fitting = all.Where(level => level.IsForSmallRooms == IsSmallRoom).ToArray();
        Levels = fitting.Length > 0 ? fitting : [.. all];
        _selectedLevel = Levels.FirstOrDefault(level => level.Floor == _selectedLevel?.Floor) ?? Levels.FirstOrDefault();
        OnPropertyChanged(nameof(Levels));
        OnPropertyChanged(nameof(HasFloors));
        OnPropertyChanged(nameof(SelectedLevel));
        OnPropertyChanged(nameof(CanDrawPicture));
        MapChanged?.Invoke();
    }

    private void FindPlane()
    {
        Plane = _editors.CollisionEditor.GeomFile is { } geometry
            ? MinimapSpawns.GetPlane(geometry.GeoEffects, SelectedLevel?.Projection)
            : null;
        ShowCamera();
        MapChanged?.Invoke();
    }

    private void ShowCamera()
    {
        // Every frame of the 3D view ends here.
        var camera = Plane is { } plane
            ? MinimapCamera.Create(_editors.SceneHost.Scene.Camera, plane, AspectRatio)
            : (MinimapCamera?)null;
        if (camera != Camera)
        {
            Camera = camera;
            MapChanged?.Invoke();
        }
    }

    private void Refresh()
    {
        _reading?.Cancel();
        _reading = new CancellationTokenSource();
        RefreshTask = RefreshAsync(_reading);
    }

    private async Task RefreshAsync(CancellationTokenSource reading)
    {
        FindPlane();
        GameMap? map = null;
        try
        {
            map = await _map.FindGameMapAsync(_mode.Mode!.Value, IsSmallRoom, reading.Token);
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to find the signs of {Mode} for the map", _mode.Name);
            if (!reading.IsCancellationRequested)
            {
                SetMap(null, $"The script could not be followed: {exception.Message}");
            }
            return;
        }
        if (!reading.IsCancellationRequested && !_isDisposed)
        {
            SetMap(map);
        }
    }

    private void SetMap(GameMap? map, string message = "")
    {
        Signs = [.. (map?.Signs ?? []).Select(sign => new MapPlace(sign.Marker, NameOf(sign)) { Sign = sign.Sign, Number = sign.Number })];
        Spawns = [.. (map?.Spawns ?? []).Select(spawns => new MapSpawnGroup(spawns, !_hiddenSpawns.Contains(spawns.Name), OnSpawnsToggled))];
        _hovered = null;
        OnPropertyChanged(nameof(Signs));
        OnPropertyChanged(nameof(HasSigns));
        OnPropertyChanged(nameof(Spawns));
        OnPropertyChanged(nameof(HasSpawns));
        OnPropertyChanged(nameof(Hovered));
        UpdateMessage(message);
        MapChanged?.Invoke();
    }

    private void UpdateMessage(string message = "")
    {
        Message = message.Length > 0 ? message
            : !_editors.HasStage ? "Open a stage to see its map."
            : !_map.HasGameModes ? "The script of this stage has no game modes, so there is nothing to show for them."
            : !HasSigns && !HasSpawns ? $"This stage has no markers for {_mode.Name}."
            : string.Empty;
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(CanDrawPicture));
    }

    private void OnSpawnsToggled(MapSpawnGroup group)
    {
        if (group.IsShown)
        {
            _hiddenSpawns.Remove(group.Name);
        }
        else
        {
            _hiddenSpawns.Add(group.Name);
        }
        MapChanged?.Invoke();
    }

    private string NameOf(GameMapSign sign) => sign.Sign switch
    {
        MapSign.RedTerminal => "Red terminal",
        MapSign.BlueTerminal => "Blue terminal",
        MapSign.Base when _mode.Mode == GameMode.RaceMission => $"Checkpoint {sign.Number}",
        MapSign.Base when _mode.Mode == GameMode.BombMission => $"Bomb area {sign.Number}",
        MapSign.Base => $"Base {sign.Number}",
        MapSign.RedGoal => "Red goal",
        MapSign.BlueGoal => "Blue goal",
        MapSign.Kerotan => "Kerotan",
        MapSign.GaKo => "Ga-Ko",
        MapSign.Bomb => "Bomb",
        _ => sign.Sign.ToString()
    };

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
