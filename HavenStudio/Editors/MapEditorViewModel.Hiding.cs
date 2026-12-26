using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using HavenStudio.Utils;

namespace HavenStudio.Editors;

/// <summary>Getting objects out of the way while others are worked on. Nothing of this is saved.</summary>
public sealed partial class MapEditorViewModel
{
    // The entities are made again after many edits, so they cannot remember it.
    private readonly HashSet<PlacedModelReference> _hiddenObjects = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PlacedModelReference> _lockedObjects = new(ReferenceEqualityComparer.Instance);

    public bool CanHideSelection => _selectedEntity is PlacementEntity or EffectEntity or MultiSelectionEntity;

    /// <summary>Takes the selected objects and effects out of the view.</summary>
    public void HideSelected() => SetSelectedVisible(false);

    /// <summary>Hides all other objects, or all other effects when only effects are selected.</summary>
    public void IsolateSelected()
    {
        var selected = SelectedTogether().ToArray();
        if (selected.Any(item => item is PlacementEntity))
        {
            foreach (var placement in _placements.Values.ToArray())
            {
                placement.IsVisible = false;
            }
        }
        if (selected.Any(item => item is EffectEntity))
        {
            _collisionEditor.SetAllEffectsVisible(false);
        }
        SetSelectedVisible(true);
    }

    /// <summary>Shows all objects and effects again.</summary>
    public void ShowAllObjects()
    {
        foreach (var placement in _placements.Values.ToArray())
        {
            placement.IsVisible = true;
        }
        _collisionEditor.SetAllEffectsVisible(true);
    }

    public bool CanLockSelection => SelectedTogether().Any(item => item is PlacementEntity);

    public bool IsSelectionLocked => SelectedTogether().OfType<PlacementEntity>().All(placement => placement.IsLocked);

    /// <summary>Locks the selected objects, or unlocks them when all of them are locked.</summary>
    public void ToggleLock()
    {
        var objects = SelectedTogether().OfType<PlacementEntity>().ToArray();
        var isLocked = !IsSelectionLocked;
        foreach (var placement in objects)
        {
            placement.IsLocked = isLocked;
        }
    }

    private void SetSelectedVisible(bool isVisible)
    {
        CancelManipulation();
        foreach (var item in SelectedTogether().ToArray())
        {
            switch (item)
            {
                case PlacementEntity placement: placement.IsVisible = isVisible; break;
                case EffectEntity effect: effect.Effect.IsVisible = isVisible; break;
            }
        }
        // The gizmo and the marks of the selection follow it.
        OnPropertyChanged(nameof(MultiSelectionPositions));
    }

    private void OnObjectViewChanged(PlacementEntity entity)
    {
        Remember(_hiddenObjects, !entity.IsVisible);
        Remember(_lockedObjects, entity.IsLocked);
        DrawIfVisible(entity);
        OnPropertyChanged(nameof(MultiSelectionPositions));

        void Remember(HashSet<PlacedModelReference> objects, bool isIn)
        {
            if (isIn)
            {
                objects.Add(entity.Placement);
            }
            else
            {
                objects.Remove(entity.Placement);
            }
        }
    }

    private void DrawIfVisible(PlacementEntity entity)
    {
        foreach (var model in entity.Models.Where(model => _sceneHost.IsModelVisible(model) != entity.IsVisible))
        {
            _sceneHost.SetModelVisible(SceneLayer.VisualModels, model, entity.IsVisible);
        }
    }

    /// <summary>Whether a click can hit a model as an object.</summary>
    private bool IsPickedObject(Model3D model) =>
        model.Visible && _sceneHost.TryGetPlacement(model, out var placement) && !_lockedObjects.Contains(placement);
}
