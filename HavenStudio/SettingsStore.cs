using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HavenStudio.Services;
using HavenStudio.Utils;
using Serilog;

namespace HavenStudio;

/// <summary>The settings file keeps these as numbers, so new games go at the end.</summary>
public enum GameType
{
    MetalGearSolid4,
    MetalGearArcade,
    MetalGearSolid3GcxOnly,
    MetalGearOnline2
}

public static class GameTypes
{
    public static string GetName(this GameType game) => game switch
    {
        GameType.MetalGearSolid4 => "Metal Gear Solid 4",
        GameType.MetalGearOnline2 => "Metal Gear Online 2",
        GameType.MetalGearArcade => "MGAC & MGO2 Native PC",
        _ => "Metal Gear Solid 3 (GCX only)"
    };

    public static Extensions.Endianness GetByteOrder(this GameType game) =>
        game is GameType.MetalGearSolid4 or GameType.MetalGearOnline2
            ? Extensions.Endianness.Big
            : Extensions.Endianness.Little;
}

public sealed class SettingsStore : INotifyPropertyChanged
{
    private static readonly ILogger _log = Log.ForContext<SettingsStore>();

    private const int RecentStageLimit = 8;

    private static readonly Lazy<SettingsStore> LazyInstance = new(() => new SettingsStore());
    public static SettingsStore Current => LazyInstance.Value;

    private bool _loadSceneFromGcx = true;
    private GameType _selectedGame = GameType.MetalGearSolid4;
    private bool _autoLoadGeomWhenOpeningStage;
    private bool _isLoaded;
    private Dictionary<GameType, string> _gameDirectories = [];
    private IReadOnlyList<string> _recentStages = [];
    private Dictionary<string, Services.MinimapProjection> _minimapScales = [];
    private Dictionary<string, Services.CollisionSource> _collisionSources = [];
    private WindowPlacement? _window;
    private double? _prefabTrayHeight;
    private bool _isInspectorMinimized;
    private bool _isScenePanelMinimized;
    private bool _isGameModeBarMinimized;
    private bool _isSnapping;
    private int _snapStep = DefaultSnapStep;
    private bool _letAgentsUseWindow = true;
    private bool _looksForUpdates = true;
    private float _flySpeed = 1;
    private IReadOnlyList<StageViews> _stageViews = [];
    private string? _gearFile;

    private const int DefaultSnapStep = 100;

    private SettingsStore()
    {
        Load();
        UpdateEndianness();
    }

    private void UpdateEndianness()
    {
        var endianness = _selectedGame.GetByteOrder();

        Extensions.EndianBinaryReader.DefaultEndianness = endianness;
        Extensions.EndianBinaryWriter.DefaultEndianness = endianness;
    }

    /// <summary>Keeps changes in memory only, for programs that must not change the user's settings.</summary>
    public bool IsTemporary { get; set; }

    public bool LoadSceneFromGcx
    {
        get => _loadSceneFromGcx;
        set
        {
            if (_loadSceneFromGcx == value)
            {
                return;
            }

            _loadSceneFromGcx = value;
            OnPropertyChanged();
            Save();
        }
    }

    public bool AutoLoadGeomWhenOpeningStage
    {
        get => _autoLoadGeomWhenOpeningStage;
        set
        {
            if (_autoLoadGeomWhenOpeningStage == value)
            {
                return;
            }

            _autoLoadGeomWhenOpeningStage = value;
            OnPropertyChanged();
            Save();
        }
    }

    public GameType SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (_selectedGame == value)
            {
                return;
            }

            _selectedGame = value;
            UpdateEndianness();
            OnPropertyChanged();
            OnPropertyChanged(nameof(GameDirectory));
            Save();
        }
    }

    /// <summary>The folder of the selected game. Every game has its own.</summary>
    public string? GameDirectory
    {
        get => GetGameDirectory(_selectedGame);
        set => SetGameDirectory(_selectedGame, value);
    }

    public string? GetGameDirectory(GameType game) => _gameDirectories.GetValueOrDefault(game);

    /// <summary>Raises <see cref="GameDirectoriesChanged"/>, and for the selected game also a change of <see cref="GameDirectory"/>.</summary>
    public void SetGameDirectory(GameType game, string? folder)
    {
        if (GetGameDirectory(game) == folder)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            _gameDirectories.Remove(game);
        }
        else
        {
            _gameDirectories[game] = folder;
        }
        GameDirectoriesChanged?.Invoke();
        if (game == _selectedGame)
        {
            OnPropertyChanged(nameof(GameDirectory));
        }
        Save();
    }

    public event Action? GameDirectoriesChanged;

    /// <summary>Folders of the stages opened last, newest first.</summary>
    public IReadOnlyList<string> RecentStages => _recentStages;

    public void AddRecentStage(string folder)
    {
        _recentStages = _recentStages.Where(other => other != folder).Prepend(folder).Take(RecentStageLimit).ToArray();
        OnPropertyChanged(nameof(RecentStages));
        Save();
    }

    /// <summary>
    /// The scale that a minimap was drawn with, by <see cref="Services.MinimapService.GetKey"/> of its picture. The files
    /// of a stage have no place for it.
    /// </summary>
    public Services.MinimapProjection? GetMinimapScale(string picture) =>
        _minimapScales.TryGetValue(picture, out var scale) ? scale : null;

    public void SetMinimapScale(string picture, Services.MinimapProjection scale)
    {
        _minimapScales[picture] = scale;
        Save();
    }

    /// <summary>What is remembered of the camera in a stage.</summary>
    public StageViews GetStageViews(string folder) =>
        _stageViews.FirstOrDefault(views => views.Folder == folder) ?? new StageViews(folder);

    public void SetStageViews(StageViews views)
    {
        _stageViews = StageViews.Remember(_stageViews, views);
        Save();
    }

    /// <summary>The glTF file that was imported last into a GEOM.</summary>
    public Services.CollisionSource? GetCollisionSource(string geometry) => _collisionSources.GetValueOrDefault(geometry);

    public void SetCollisionSource(string geometry, Services.CollisionSource source)
    {
        _collisionSources[geometry] = source;
        Save();
    }

    /// <summary>Where the main window was when it was closed.</summary>
    public WindowPlacement? Window
    {
        get => _window;
        set
        {
            if (_window != value)
            {
                _window = value;
                Save();
            }
        }
    }

    /// <summary>The height of the strip of models. Null until the user changes it.</summary>
    public double? PrefabTrayHeight
    {
        get => _prefabTrayHeight;
        set
        {
            if (_prefabTrayHeight != value)
            {
                _prefabTrayHeight = value;
                Save();
            }
        }
    }

    public bool IsInspectorMinimized
    {
        get => _isInspectorMinimized;
        set
        {
            if (_isInspectorMinimized != value)
            {
                _isInspectorMinimized = value;
                Save();
            }
        }
    }

    public bool IsScenePanelMinimized
    {
        get => _isScenePanelMinimized;
        set
        {
            if (_isScenePanelMinimized != value)
            {
                _isScenePanelMinimized = value;
                Save();
            }
        }
    }

    public bool IsGameModeBarMinimized
    {
        get => _isGameModeBarMinimized;
        set
        {
            if (_isGameModeBarMinimized != value)
            {
                _isGameModeBarMinimized = value;
                Save();
            }
        }
    }

    /// <summary>Whether things on the map move in steps of <see cref="SnapStep"/>.</summary>
    public bool IsSnapping
    {
        get => _isSnapping;
        set
        {
            if (_isSnapping != value)
            {
                _isSnapping = value;
                Save();
            }
        }
    }

    public int SnapStep
    {
        get => _snapStep;
        set
        {
            if (_snapStep != value)
            {
                _snapStep = value;
                Save();
            }
        }
    }

    /// <summary>Whether AI agents can work in the window of Haven.</summary>
    public bool LetAgentsUseWindow
    {
        get => _letAgentsUseWindow;
        set
        {
            if (_letAgentsUseWindow != value)
            {
                _letAgentsUseWindow = value;
                OnPropertyChanged();
                Save();
            }
        }
    }

    /// <summary>Whether Haven asks GitHub for a newer version when it starts.</summary>
    public bool LooksForUpdates
    {
        get => _looksForUpdates;
        set
        {
            if (_looksForUpdates != value)
            {
                _looksForUpdates = value;
                OnPropertyChanged();
                Save();
            }
        }
    }

    /// <summary>How fast held keys move the camera. 1 is the usual speed.</summary>
    public float FlySpeed
    {
        get => _flySpeed;
        set
        {
            if (_flySpeed != value)
            {
                _flySpeed = value;
                Save();
            }
        }
    }

    /// <summary>The gear.toml that was opened last.</summary>
    public string? GearFile
    {
        get => _gearFile;
        set
        {
            if (_gearFile != value)
            {
                _gearFile = value;
                Save();
            }
        }
    }

    public bool IsMgs3 => SelectedGame == GameType.MetalGearSolid3GcxOnly;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Load()
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        var path = AppPaths.Settings;
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(path);
            var dto = JsonSerializer.Deserialize<SettingsDto>(json);
            if (dto != null)
            {
                _loadSceneFromGcx = dto.LoadSceneFromGcx;
                _autoLoadGeomWhenOpeningStage = dto.AutoLoadGeomWhenOpeningStage;
                _selectedGame = dto.SelectedGame;
                _gameDirectories = dto.GameDirectories ?? [];
                _recentStages = dto.RecentStages ?? [];
                _minimapScales = dto.MinimapScales ?? [];
                _collisionSources = dto.CollisionSources ?? [];
                _window = dto.Window;
                _prefabTrayHeight = dto.PrefabTrayHeight;
                _isInspectorMinimized = dto.IsInspectorMinimized;
                _isScenePanelMinimized = dto.IsScenePanelMinimized;
                _isGameModeBarMinimized = dto.IsGameModeBarMinimized;
                _isSnapping = dto.IsSnapping;
                _snapStep = dto.SnapStep > 0 ? dto.SnapStep : DefaultSnapStep;
                _letAgentsUseWindow = dto.LetAgentsUseWindow;
                _looksForUpdates = dto.LooksForUpdates;
                _flySpeed = dto.FlySpeed;
                _stageViews = dto.StageViews ?? [];
                _gearFile = dto.GearFile;
            }
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Settings] Failed to load");
        }
    }

    private void Save()
    {
        if (IsTemporary)
        {
            return;
        }
        try
        {
            var path = AppPaths.Settings;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var dto = new SettingsDto
            {
                LoadSceneFromGcx = _loadSceneFromGcx,
                AutoLoadGeomWhenOpeningStage = _autoLoadGeomWhenOpeningStage,
                SelectedGame = _selectedGame,
                GameDirectories = _gameDirectories,
                RecentStages = _recentStages.ToArray(),
                MinimapScales = _minimapScales,
                CollisionSources = _collisionSources,
                Window = _window,
                PrefabTrayHeight = _prefabTrayHeight,
                IsInspectorMinimized = _isInspectorMinimized,
                IsScenePanelMinimized = _isScenePanelMinimized,
                IsGameModeBarMinimized = _isGameModeBarMinimized,
                IsSnapping = _isSnapping,
                SnapStep = _snapStep,
                LetAgentsUseWindow = _letAgentsUseWindow,
                LooksForUpdates = _looksForUpdates,
                FlySpeed = _flySpeed,
                StageViews = _stageViews.ToArray(),
                GearFile = _gearFile
            };
            var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Settings] Failed to save");
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private sealed class SettingsDto
    {
        public bool LoadSceneFromGcx { get; set; } = true;
        public bool AutoLoadGeomWhenOpeningStage { get; set; }
        public GameType SelectedGame { get; set; } = GameType.MetalGearSolid4;
        public Dictionary<GameType, string>? GameDirectories { get; set; }
        public string[]? RecentStages { get; set; }
        public Dictionary<string, Services.MinimapProjection>? MinimapScales { get; set; }
        public Dictionary<string, Services.CollisionSource>? CollisionSources { get; set; }
        public WindowPlacement? Window { get; set; }
        public double? PrefabTrayHeight { get; set; }
        public bool IsInspectorMinimized { get; set; }
        public bool IsScenePanelMinimized { get; set; }
        public bool IsGameModeBarMinimized { get; set; }
        public bool IsSnapping { get; set; }
        public int SnapStep { get; set; } = DefaultSnapStep;
        public bool LetAgentsUseWindow { get; set; } = true;
        public bool LooksForUpdates { get; set; } = true;
        public float FlySpeed { get; set; } = 1;
        public StageViews[]? StageViews { get; set; }
        public string? GearFile { get; set; }
    }
}
