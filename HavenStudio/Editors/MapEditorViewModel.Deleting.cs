using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.Lighting;
using HavenStudio.Rendering;
using HavenStudio.Utils;

namespace HavenStudio.Editors;

/// <summary>Deleting what is selected on the map.</summary>
public sealed partial class MapEditorViewModel
{
    public bool CanDeleteSelection => _selectedEntity is
        PlacementEntity or EffectEntity or CameraEntity or LightEntity { CanEditStructure: true } or MultiSelectionEntity;

    /// <summary>Deletes the selected objects, effects and lights. One undo brings them all back.</summary>
    public void DeleteSelected()
    {
        CancelManipulation();
        try
        {
            switch (_selectedEntity)
            {
                case MultiSelectionEntity multi:
                    DeleteTogether(multi.Items);
                    break;
                case PlacementEntity placement:
                    Report(DeletePlacement(placement));
                    break;
                case EffectEntity:
                    DeleteSelectedEffect();
                    break;
                case CameraEntity camera:
                    DeleteCamera(camera);
                    break;
                case LightEntity { CanEditStructure: true }:
                    DeleteSelectedLight();
                    break;
                case LightEntity:
                    SetManipulationStatus("The global light belongs to the whole stage and cannot be deleted.");
                    break;
                case BlockEntity or PrimEntity:
                    SetManipulationStatus("Collision geometry cannot be deleted.");
                    break;
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            SetManipulationStatus(exception.Message);
        }
    }

    public void DeleteSelectedEffect()
    {
        if (_collisionEditor.SelectedEffect is { } effect)
        {
            Report(DeleteEffect(effect, "delete effect", selectAfterUndo: null));
        }
    }

    private void DeleteTogether(IReadOnlyList<MapEntity> items)
    {
        // Objects go first, because an object with a marker of its own takes the marker with it.
        var keys = items
            .OrderBy(item => item is PlacementEntity ? 0 : 1)
            .Select(KeyOf)
            .ToArray();
        var selected = items.Select(KeyOf).ToArray();
        var objects = _placements.Keys.ToArray();
        var description = $"delete {Count(keys.Length, "item")}";
        using var group = _history.BeginGroup(description);
        // Undo runs from the last step to the first, so everything is back when this selects it again.
        _history.RecordApplied(description, () => RebindMultiSelection(selected), ClearSelection);
        ClearSelection();

        var stranded = 0;
        var kept = new List<string>();
        var deleted = 0;
        foreach (var key in keys)
        {
            try
            {
                switch (FindEntity(key))
                {
                    case PlacementEntity placement:
                        stranded += DeletePlacement(placement).Stranded;
                        break;
                    case EffectEntity effect:
                        stranded += DeleteEffect(effect.Effect, "delete effect", selectAfterUndo: null).Stranded;
                        break;
                    case LightEntity light:
                        DeleteLight(light);
                        break;
                }
                // What is not found any more went with something deleted before it.
                deleted++;
            }
            catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
            {
                kept.Add(exception.Message);
            }
        }
        if (deleted == 0)
        {
            // Leaving the group takes the first step back, so the selection is as before.
            SetManipulationStatus(kept[0]);
            return;
        }
        group.Complete();

        var messages = new List<string>();
        var more = objects.Count(placement =>
            !_placements.ContainsKey(placement) && !selected.Contains(placement, ReferenceEqualityComparer.Instance));
        if (more > 0)
        {
            messages.Add($"{Count(more, "more object")} went too, because the map data places them together.");
        }
        if (stranded > 0)
        {
            messages.Add(Stranded(stranded));
        }
        if (kept.Count > 0)
        {
            messages.Add($"{Count(kept.Count, "item")} could not be deleted: {string.Join(" ", kept.Distinct())}");
        }
        SetManipulationStatus(string.Join(" ", messages));
    }

    /// <param name="Objects">How many objects left the map.</param>
    /// <param name="Stranded">How many objects still use a deleted marker.</param>
    private readonly record struct Deletion(int Objects = 0, int Stranded = 0);

    private void Report(Deletion deletion)
    {
        if (deletion.Stranded > 0)
        {
            SetManipulationStatus(Stranded(deletion.Stranded));
            return;
        }
        SetManipulationStatus(deletion.Objects > 1
            ? $"{deletion.Objects} objects were deleted, because the map data places them together."
            : string.Empty);
    }

    private static string Stranded(int objects) =>
        $"{Count(objects, "object")} in the script still used the deleted effect and may appear elsewhere in the game.";

    private Deletion DeletePlacement(PlacementEntity entity)
    {
        var placement = entity.Placement;
        var description = $"delete {entity.ModelName}";
        if (FindOwnMarker(placement) is { } marker)
        {
            return DeleteEffect(marker, description, placement);
        }
        if (placement.Binding is not { } source)
        {
            throw new InvalidOperationException("The command that places this object was not found. Delete it in Scripting.");
        }

        var before = _gcxEditor.CaptureScript(source.Source);
        var removed = _gcxEditor.RemovePlacement(placement);
        var after = _gcxEditor.CaptureScript(source.Source);
        SetSelectedEntity(null, null);
        var models = Remove();
        _history.RecordApplied(
            description,
            () =>
            {
                ReturnToScript(after, before);
                _sceneHost.RestorePlacements(models);
                Select(placement);
            },
            () =>
            {
                ReturnToScript(before, after);
                models = Remove();
            });
        return new Deletion(removed.Count);

        IReadOnlyList<RemovedPlacementModel> Remove() => _sceneHost.RemovePlacements(removed);
    }

    /// <param name="selectAfterUndo">The object that was selected instead of its marker.</param>
    private Deletion DeleteEffect(
        CollisionEffectViewModel effect, string description, PlacedModelReference? selectAfterUndo)
    {
        var markers = TreeTraversal.Flatten([effect], child => child.Children).Select(child => child.Effect).ToHashSet();
        var standing = _gcxEditor.Placements
            .Where(placement => placement.SourceEffect is { } marker && markers.Contains(marker))
            .ToArray();
        var gone = standing.Where(placement => placement.StandsOnPropertyChild).ToHashSet();
        if (_collisionEditor.DeleteEffect(effect) is not { } change)
        {
            throw new InvalidOperationException("The effects of this GEOM cannot be changed.");
        }

        SetSelectedEntity(null, null);
        var references = _gcxEditor.ForgetPlacements(gone);
        var models = _sceneHost.RemovePlacements(gone);
        _history.RecordApplied(
            description,
            () =>
            {
                _collisionEditor.RestoreEffect(change, selectAfterUndo == null ? change.Effect : null);
                _gcxEditor.RestorePlacements(references);
                _sceneHost.RestorePlacements(models);
                Select(selectAfterUndo);
            },
            () =>
            {
                _collisionEditor.RemoveEffect(change, null);
                _gcxEditor.ForgetPlacements(gone);
                models = _sceneHost.RemovePlacements(gone);
            });

        return new Deletion(gone.Count, standing.Length - gone.Count);
    }

    /// <summary>
    /// A command can place one object at every child of a property. To delete a single object, its child has to go. The
    /// last one goes with the command, because a property without children is a place of its own.
    /// </summary>
    private CollisionEffectViewModel? FindOwnMarker(PlacedModelReference placement) =>
        placement.StandsOnPropertyChild &&
        _collisionEditor.FindEffect(placement.SourceEffect!) is { Parent.Children.Count: > 1 } marker
            ? marker
            : null;

    private void Select(PlacedModelReference? placement)
    {
        if (placement != null && _placements.TryGetValue(placement, out var entity))
        {
            SelectPlacement(entity);
        }
    }

    private static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number} {noun}s";
}
