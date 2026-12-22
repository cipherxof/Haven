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
    /// <summary>Objects are taken away or put back by an edit that can be undone.</summary>
    private bool _keepsHistory;

    public bool CanDeleteSelection => _selectedEntity is PlacementEntity or EffectEntity or LightEntity { CanEditStructure: true };

    /// <summary>Deletes the selected object, effect or light. Undo brings it back.</summary>
    public void DeleteSelected()
    {
        CancelManipulation();
        try
        {
            switch (_selectedEntity)
            {
                case PlacementEntity placement:
                    DeletePlacement(placement);
                    break;
                case EffectEntity:
                    DeleteSelectedEffect();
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
            DeleteEffect(effect, "delete effect", selectAfterUndo: null);
        }
    }

    private void DeletePlacement(PlacementEntity entity)
    {
        var placement = entity.Placement;
        var description = $"delete {entity.ModelName}";
        if (FindOwnMarker(placement) is { } marker)
        {
            DeleteEffect(marker, description, placement);
            return;
        }
        if (placement.Binding is not { } source)
        {
            throw new InvalidOperationException("The command that places this object was not found. Delete it in Scripting.");
        }

        var before = _gcxEditor.CaptureScript(source);
        var removed = _gcxEditor.RemovePlacement(placement);
        var after = _gcxEditor.CaptureScript(source);
        SetSelectedEntity(null, null);
        var models = Remove();
        _history.RecordApplied(
            description,
            () =>
            {
                ReturnToScript(after, before);
                ChangeScene(() => _sceneHost.RestorePlacements(models));
                Select(placement);
            },
            () =>
            {
                ReturnToScript(before, after);
                models = Remove();
            });
        ReportDeleted(removed.Count);

        IReadOnlyList<RemovedPlacementModel> Remove() => ChangeScene(() => _sceneHost.RemovePlacements(removed));
    }

    /// <param name="selectAfterUndo">The object that was selected instead of its marker.</param>
    private void DeleteEffect(CollisionEffectViewModel effect, string description, PlacedModelReference? selectAfterUndo)
    {
        var markers = TreeTraversal.Flatten([effect], child => child.Children).Select(child => child.Effect).ToHashSet();
        var standing = _gcxEditor.Placements
            .Where(placement => placement.SourceEffect is { } marker && markers.Contains(marker))
            .ToArray();
        var gone = standing.Where(StandsOnPropertyChild).ToHashSet();
        if (_collisionEditor.DeleteEffect(effect) is not { } change)
        {
            return;
        }

        SetSelectedEntity(null, null);
        var references = _gcxEditor.ForgetPlacements(gone);
        var models = ChangeScene(() => _sceneHost.RemovePlacements(gone));
        _history.RecordApplied(
            description,
            () =>
            {
                _collisionEditor.RestoreEffect(change, selectAfterUndo == null ? change.Effect : null);
                _gcxEditor.RestorePlacements(references);
                ChangeScene(() => _sceneHost.RestorePlacements(models));
                Select(selectAfterUndo);
            },
            () =>
            {
                _collisionEditor.RemoveEffect(change, null);
                _gcxEditor.ForgetPlacements(gone);
                models = ChangeScene(() => _sceneHost.RemovePlacements(gone));
            });

        if (standing.Length > gone.Count)
        {
            SetManipulationStatus(
                $"{Count(standing.Length - gone.Count, "object")} in the script still used the deleted effect and may appear elsewhere in the game.");
        }
        else
        {
            ReportDeleted(gone.Count);
        }
    }

    /// <summary>
    /// A command can place one object at every child of a property. To delete a single object, its child has to go. The
    /// last one goes with the command, because a property without children is a place of its own.
    /// </summary>
    private CollisionEffectViewModel? FindOwnMarker(PlacedModelReference placement) =>
        StandsOnPropertyChild(placement) &&
        _collisionEditor.FindEffect(placement.SourceEffect!) is { Parent.Children.Count: > 1 } marker
            ? marker
            : null;

    private static bool StandsOnPropertyChild(PlacedModelReference placement) =>
        placement is { EffectHash: null, PropertyPositionHash: { } property, SourceEffect: { } marker } &&
        unchecked((uint)marker.Name) != property;

    /// <summary>Takes objects out of the scene or puts them back. Unlike a new scene, this keeps the history.</summary>
    private T ChangeScene<T>(Func<T> change)
    {
        _keepsHistory = true;
        try
        {
            return change();
        }
        finally
        {
            _keepsHistory = false;
        }
    }

    private void ChangeScene(Action change) => ChangeScene<object?>(() =>
    {
        change();
        return null;
    });

    private void Select(PlacedModelReference? placement)
    {
        if (placement != null && _placements.TryGetValue(placement, out var entity))
        {
            SelectPlacement(entity);
        }
    }

    private void ReportDeleted(int objects) => SetManipulationStatus(objects > 1
        ? $"{objects} objects were deleted, because the map data places them together."
        : string.Empty);

    private static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number} {noun}s";
}
