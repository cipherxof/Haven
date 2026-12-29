using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Shows where the goals of Race Mission can go.</summary>
public sealed partial class MapEditorViewModel
{
    private CollisionEffectViewModel[] _raceCheckpoints = [];
    private IReadOnlyList<RaceLine> _allRaceLines = [];
    private bool _showRaceLinks = true;
    private bool _showNextGoals;

    public bool HasRaceCourse => _raceCheckpoints.Length > 0;

    public bool ShowRaceLinks
    {
        get => _showRaceLinks;
        set
        {
            _showRaceLinks = value;
            OnPropertyChanged();
            ChooseRaceLines();
            RefreshSigns();
        }
    }

    public bool ShowNextGoals
    {
        get => _showNextGoals;
        set
        {
            _showNextGoals = value;
            OnPropertyChanged();
            ChooseRaceLines();
            RefreshSigns();
        }
    }

    /// <summary>The lines to draw between the checkpoints.</summary>
    public IReadOnlyList<RaceLine> RaceLines { get; private set; } = [];

    /// <summary>Where the checkpoints are, also while one is dragged.</summary>
    public IEnumerable<Vector3> RaceCheckpointPositions => _raceCheckpoints.Select(checkpoint =>
        _collisionEditor.FindEffectModels(checkpoint) is [var pin, ..]
            ? pin.Position
            : new Vector3(checkpoint.X, checkpoint.Y, checkpoint.Z));

    /// <summary>The number of the selected checkpoint, or -1.</summary>
    public int SelectedRaceCheckpoint => _selectedEntity is EffectEntity { Effect: var effect }
        ? Array.IndexOf(_raceCheckpoints, effect)
        : -1;

    private void RefreshRaceCourse()
    {
        var course = HasGameModes && SelectedGameMode.Mode == GameMode.RaceMission
            ? _stageModes?.GetRaceCourse(IsSmallRoom)
            : null;
        if (course == null)
        {
            _raceCheckpoints = [];
            _allRaceLines = [];
        }
        else
        {
            var effects = TreeTraversal.Flatten(_collisionEditor.Effects, effect => effect.Children)
                .ToLookup(effect => unchecked((uint)effect.Effect.Name));
            _raceCheckpoints = course.Checkpoints
                .Select(name => effects[name].FirstOrDefault())
                .OfType<CollisionEffectViewModel>()
                .ToArray();
            _allRaceLines = course.GetLines(_raceCheckpoints.Length);
        }
        OnPropertyChanged(nameof(HasRaceCourse));
        ChooseRaceLines();
    }

    private void ChooseRaceLines()
    {
        RaceLines = _allRaceLines.Where(line => line.Kind switch
        {
            RaceLineKind.Link => ShowRaceLinks,
            RaceLineKind.NextGoal => ShowNextGoals,
            _ => ShowRaceLinks || ShowNextGoals
        }).ToArray();
        OnPropertyChanged(nameof(RaceLines));
    }
}
