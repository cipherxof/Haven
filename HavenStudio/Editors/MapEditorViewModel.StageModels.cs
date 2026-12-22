using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;

namespace HavenStudio.Editors;

/// <summary>
/// The models of the stage in the scene list. A script can load models under conditions that only the running game
/// knows, so all of them are shown until the user hides them.
/// </summary>
public sealed partial class MapEditorViewModel
{
    // What the user hid stays hidden when the script is read again.
    private readonly HashSet<uint> _hiddenStageModels = [];
    private readonly HashSet<ScriptBranch> _hiddenBranches = [];
    private IReadOnlyList<StageModelEntity> _stageModels = [];
    private StageScript _shownScript = StageScript.Empty;

    private void RefreshStageModels()
    {
        var script = _gcxEditor.StageScript;
        if (ReferenceEquals(script, StageScript.Empty))
        {
            // Another stage starts with everything shown.
            _hiddenStageModels.Clear();
            _hiddenBranches.Clear();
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
            .Where(entity => entity.Reference.IsConditional)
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
            conditional.Concat<object>(_stageModels.Where(entity => !entity.Reference.IsConditional)));
        ApplyStageModelVisibility();
    }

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
        foreach (var entity in _stageModels)
        {
            var isLoaded = entity.Reference.Ways.Any(way => !way.Any(_hiddenBranches.Contains));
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
