using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;

namespace HavenStudio.Editors;

/// <summary>
/// The models of the stage in the scene list, and the look that the map shows. A script can load models and set up
/// looks under conditions that only the running game knows. All models are shown until the user hides them, and one of
/// the looks can be chosen.
/// </summary>
public sealed partial class MapEditorViewModel
{
    // What the user hid stays hidden when the script is read again.
    private readonly HashSet<uint> _hiddenStageModels = [];
    private readonly HashSet<ScriptBranch> _hiddenBranches = [];
    private IReadOnlyList<StageModelEntity> _stageModels = [];
    private StageScript _shownScript = StageScript.Empty;
    private string? _lookName;
    private bool _isReplacingLooks;
    private bool _isGrassVisible = true;

    /// <summary>The looks that the script can give the stage.</summary>
    public IReadOnlyList<StageLookOption> Looks => _shownScript.Looks;

    /// <summary>The polygons of the whole stage, whether they are shown or not.</summary>
    public StagePolygons Polygons { get; private set; } = new(0, 0, 0);

    public bool HasGrass => _stageModels.Any(entity => entity.Reference.IsGrass);

    /// <summary>Whether the plants that the game puts on the ground are shown.</summary>
    public bool IsGrassVisible
    {
        get => _isGrassVisible;
        set
        {
            if (_isGrassVisible != value)
            {
                _isGrassVisible = value;
                OnPropertyChanged();
                ApplyStageModelVisibility();
            }
        }
    }

    /// <summary>Whether there is a choice, and a picture that shows it.</summary>
    public bool HasLooks => HasExposure && Looks.Count > 1;

    /// <summary>The look on the map. It is null only while the list of looks is replaced.</summary>
    public StageLookOption? SelectedLook
    {
        get => _isReplacingLooks ? null : CurrentLook;
        set
        {
            // A list clears its selection while its items are replaced.
            if (value == null || value.Name == CurrentLook.Name)
            {
                return;
            }
            _lookName = value.Name;
            OnPropertyChanged();
            ApplyStageModelVisibility();
            RefreshLookSettings();
            ApplyGameLighting();
        }
    }

    private StageLookOption CurrentLook => Looks.FirstOrDefault(look => look.Name == _lookName) ?? Looks[0];

    private void RefreshStageModels()
    {
        var script = _gcxEditor.StageScript;
        if (ReferenceEquals(script, StageScript.Empty))
        {
            // Another stage starts with everything shown.
            _hiddenStageModels.Clear();
            _hiddenBranches.Clear();
            _lookName = null;
        }
        var models = _sceneHost.GetLayerModels(SceneLayer.VisualModels)
            .Where(model => !_sceneHost.TryGetPlacement(model, out _))
            .ToLookup(model => model.NameHash);
        if (ReferenceEquals(script, _shownScript) &&
            _stageModels.All(entity => entity.Models.SequenceEqual(models[entity.Reference.Hash])))
        {
            return;
        }

        _shownScript = script;
        var paths = _gcxEditor.GetProjectModelPaths();
        _stageModels = script.StageModels
            .Where(reference => models.Contains(reference.Hash))
            .Select(reference => new StageModelEntity(
                reference,
                paths.TryGetValue(reference.Hash, out var path)
                    ? Path.GetFileNameWithoutExtension(path.FileName)
                    : FindModelName(reference.Hash),
                models[reference.Hash].ToArray(),
                !_hiddenStageModels.Contains(reference.Hash),
                OnStageModelToggled))
            .OrderBy(entity => entity.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // A model that is loaded in several ways is listed under the first, but shown if any of them is on.
        var conditional = _stageModels
            .Where(IsUnderCondition)
            .GroupBy(entity => entity.Reference.Ways[0][^1])
            .OrderBy(group => group.Key.Script, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Choice)
            .Select(group => new StageBranchOutline(
                group.Key,
                group.ToArray(),
                !_hiddenBranches.Contains(group.Key),
                OnBranchToggled));
        _stageModelsGroup.Count = _stageModels.Count;
        ReplaceChildren(
            _stageModelsGroup,
            conditional.Concat<object>(_stageModels.Where(entity => !IsUnderCondition(entity))));
        ApplyStageModelVisibility();
        OnPropertyChanged(nameof(HasGrass));

        // Without the change to nothing and back, the view would not select the look in the new list.
        _isReplacingLooks = true;
        OnPropertyChanged(nameof(SelectedLook));
        OnPropertyChanged(nameof(Looks));
        OnPropertyChanged(nameof(HasLooks));
        _isReplacingLooks = false;
        OnPropertyChanged(nameof(SelectedLook));
        RefreshLookSettings();
    }

    private void RefreshPolygons()
    {
        var grass = _stageModels.Where(entity => entity.Reference.IsGrass).SelectMany(entity => entity.Models).ToHashSet();
        int built = 0, objects = 0, plants = 0;
        foreach (var model in _sceneHost.GetLayerModels(SceneLayer.VisualModels))
        {
            var count = model.IndexCount / 3;
            if (_sceneHost.TryGetPlacement(model, out _))
            {
                objects += count;
            }
            else if (grass.Contains(model))
            {
                plants += count;
            }
            else
            {
                built += count;
            }
        }
        Polygons = new StagePolygons(built, objects, plants);
        OnPropertyChanged(nameof(Polygons));
    }

    // The sky follows the look instead.
    private static bool IsUnderCondition(StageModelEntity entity) =>
        entity.Reference is { IsConditional: true, IsSky: false };

    private void OnStageModelToggled(StageModelEntity entity)
    {
        Remember(_hiddenStageModels, entity.Reference.Hash, entity.IsVisible);
        ApplyStageModelVisibility();
    }

    private void OnBranchToggled(StageBranchOutline branch)
    {
        Remember(_hiddenBranches, branch.Branch, branch.IsVisible);
        ApplyStageModelVisibility();
    }

    private static void Remember<T>(HashSet<T> hidden, T item, bool isVisible)
    {
        if (isVisible)
        {
            hidden.Remove(item);
        }
        else
        {
            hidden.Add(item);
        }
    }

    private void ApplyStageModelVisibility()
    {
        // The sky belongs to the look. Those of two looks would be in the same place.
        var skies = CurrentLook.Commands
            .Where(command => command.Kind == StageScript.SkyCommand)
            .SelectMany(command => command.ReadNames(StageScript.ModelOption))
            .ToHashSet();
        foreach (var entity in _stageModels)
        {
            var isLoaded = entity.Reference.IsSky
                ? skies.Contains(entity.Reference.Hash)
                : entity.Reference.Ways.Any(way => !way.Any(_hiddenBranches.Contains)) &&
                  (_isGrassVisible || !entity.Reference.IsGrass);
            foreach (var model in entity.Models)
            {
                _sceneHost.SetModelVisible(SceneLayer.VisualModels, model, isLoaded && entity.IsVisible);
            }
        }
    }

    private string FindModelName(uint hash) =>
        _gcxEditor.SharedModels.TryGetValue(hash, out var name) ||
        HavenStudio.Utils.DictionaryFile.TryGetLookupName(hash, out name)
            ? name
            : $"0x{hash:X6}";
}
