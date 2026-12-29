using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Utils;

namespace HavenStudio.Editors;

/// <param name="Mode">Null for the effects of all modes.</param>
public sealed record GameModeOption(GameMode? Mode, string Name);

/// <summary>
/// The game mode that the map is shown for. A stage has the spawns, bases, targets and items of all modes at once, so
/// those of one mode are hard to tell from the others.
/// </summary>
public sealed partial class MapEditorViewModel
{
    private StageScript _gameModeScript = StageScript.Empty;
    private StageModes? _stageModes;
    private CancellationTokenSource? _gameModeReading;
    private GameModeOption? _selectedGameMode;
    private bool _isSmallRoom;
    private bool _showSharedEffects;

    public IReadOnlyList<GameModeOption> GameModes { get; } =
    [
        new(null, "All modes"),
        new(GameMode.Deathmatch, "Deathmatch"),
        new(GameMode.TeamDeathmatch, "Team Deathmatch"),
        new(GameMode.RescueMission, "Rescue Mission"),
        new(GameMode.CaptureMission, "Capture Mission"),
        new(GameMode.SneakingMission, "Sneaking Mission"),
        new(GameMode.BaseMission, "Base Mission"),
        new(GameMode.BombMission, "Bomb Mission"),
        new(GameMode.TeamSneaking, "Team Sneaking"),
        new(GameMode.StealthDeathmatch, "Stealth Deathmatch"),
        new(GameMode.Interval, "Interval"),
        new(GameMode.SoloCapture, "Solo Capture"),
        new(GameMode.RaceMission, "Race Mission")
    ];

    /// <summary>Whether the stage is one of Metal Gear Online 2 or Arcade, whose scripts ask for the mode.</summary>
    public bool HasGameModes => StageModes.IsAskedFor(_gameModeScript);

    public bool HasGameMode => SelectedGameMode.Mode != null;

    /// <summary>It stays when another stage is opened, to compare the stages.</summary>
    public GameModeOption SelectedGameMode
    {
        get => _selectedGameMode ?? GameModes[0];
        set
        {
            if (value == null || value == SelectedGameMode)
            {
                return;
            }
            _selectedGameMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasGameMode));
            if (HasGameMode)
            {
                EffectsVisible = true;
            }
            UpdateGameMode();
        }
    }

    /// <summary>The game uses other spawns when there are few players.</summary>
    public bool IsSmallRoom
    {
        get => _isSmallRoom;
        set
        {
            if (_isSmallRoom != value)
            {
                _isSmallRoom = value;
                OnPropertyChanged();
                UpdateGameMode();
            }
        }
    }

    /// <summary>Whether a mode is shown with the effects that every mode has. They are most of the effects.</summary>
    public bool ShowSharedEffects
    {
        get => _showSharedEffects;
        set
        {
            if (_showSharedEffects != value)
            {
                _showSharedEffects = value;
                OnPropertyChanged();
                UpdateGameMode();
            }
        }
    }

    public bool IsGameModeBarOpen
    {
        get => !SettingsStore.Current.IsGameModeBarMinimized;
        set
        {
            if (value != IsGameModeBarOpen)
            {
                SettingsStore.Current.IsGameModeBarMinimized = !value;
                OnPropertyChanged();
            }
        }
    }

    public Task GameModeUpdateTask { get; private set; } = Task.CompletedTask;

    /// <summary>Raised when the map got other effects, or shows those of another mode.</summary>
    public event Action? MarkersChanged;

    public void ShowAllGameModes() => SelectedGameMode = GameModes[0];

    private void RefreshGameModes()
    {
        if (ReferenceEquals(_gameModeScript, _gcxEditor.StageScript))
        {
            return;
        }
        _gameModeScript = _gcxEditor.StageScript;
        _gameModeReading?.Cancel();
        _gameModeReading = null;
        _stageModes = null;
        _scriptModels = EffectModels.Find(_gameModeScript.Commands);
        OnPropertyChanged(nameof(HasGameModes));
        if (HasGameMode)
        {
            UpdateGameMode();
        }
        else
        {
            RefreshSigns();
            RefreshGameModels();
        }
    }

    /// <summary>Which markers the modes use. Null when the script does not ask for the mode.</summary>
    private async Task<StageModes?> GetStageModesAsync(CancellationToken cancellationToken)
    {
        // The script is maybe followed already.
        await GameModeUpdateTask;
        if (_stageModes != null || !HasGameModes)
        {
            return _stageModes;
        }
        var script = _gameModeScript;
        var modes = await _gcxEditor.ReadModesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return ReferenceEquals(script, _gameModeScript) ? _stageModes ??= modes : null;
    }

    private void UpdateGameMode()
    {
        if (!HasGameModes || !HasGameMode || _stageModes != null)
        {
            ApplyGameMode();
        }
        else if (_gameModeReading == null)
        {
            // What the map shows stays until the script was followed.
            _gameModeReading = new CancellationTokenSource();
            GameModeUpdateTask = ReadGameModesAsync(_gameModeReading);
        }
    }

    private async Task ReadGameModesAsync(CancellationTokenSource reading)
    {
        try
        {
            var modes = await _gcxEditor.ReadModesAsync(reading.Token);
            if (reading.IsCancellationRequested || _disposed)
            {
                return;
            }
            _stageModes = modes;
            ApplyGameMode();
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!reading.IsCancellationRequested && !_disposed)
            {
                SetManipulationStatus($"The effects of the game modes could not be found: {exception.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_gameModeReading, reading))
            {
                _gameModeReading = null;
            }
            reading.Dispose();
        }
    }

    /// <summary>Shows the effects of the mode on the map and in the scene list.</summary>
    private void ApplyGameMode()
    {
        if (SelectedGameMode.Mode is not { } mode || !HasGameModes)
        {
            _collisionEditor.LeaveOutEffects(new HashSet<GeoEffect>());
        }
        else if (_stageModes != null)
        {
            _collisionEditor.LeaveOutEffects(_stageModes.FindOthers(
                _collisionEditor.GeomFile?.GeoEffects ?? [],
                mode,
                IsSmallRoom,
                ShowSharedEffects));
        }

        _effectsGroup.Count = TreeTraversal.Flatten(_collisionEditor.Effects, effect => effect.Children)
            .Count(effect => effect.IsInMode);
        ReplaceChildren(_effectsGroup, _collisionEditor.Effects.Where(effect => effect.IsInMode));
        if (_selectedEntity is EffectEntity { Effect.IsInMode: false })
        {
            ClearSelection();
        }
        RefreshRaceCourse();
        RefreshSigns();
        RefreshGameModels();
        MarkersChanged?.Invoke();
    }
}
