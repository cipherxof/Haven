using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia3DControl;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Objects, effects and lights that are selected together.</summary>
public sealed record MultiSelectionEntity(IReadOnlyList<MapEntity> Items)
    : MapEntity($"{Items.Count:N0} items")
{
    /// <summary>How many there are of each kind.</summary>
    public string Summary => string.Join(", ", new (int Count, string Noun)[]
        {
            (Items.OfType<PlacementEntity>().Count(), "object"),
            (Items.OfType<EffectEntity>().Count(), "effect"),
            (Items.OfType<LightEntity>().Count(), "light")
        }
        .Where(kind => kind.Count > 0)
        .Select(kind => kind.Count == 1 ? $"1 {kind.Noun}" : $"{kind.Count:N0} {kind.Noun}s"));

    /// <summary>What can be changed for all of them at once.</summary>
    public SharedProperties? Shared { get; init; }
}

/// <summary>Selecting several things at once.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>A box that is smaller than this counts as a click.</summary>
    private const double SmallestBox = 4;

    private Point? _boxStart;
    private Rect _selectionBox;

    public Rect SelectionBox => _selectionBox;
    public bool HasSelectionBox => _selectionBox.Width > 0 || _selectionBox.Height > 0;

    /// <summary>What the scene list shows as selected.</summary>
    public IReadOnlyList<object> SelectedOutlineItems => _selectedEntity switch
    {
        MultiSelectionEntity multi => multi.Items.Select(OutlineItemOf).ToArray(),
        _ => _selectedOutlineItem is { } item ? [item] : []
    };

    /// <summary>
    /// Where the selected items are, to mark them in the viewport. Empty unless several are selected. Items of hidden
    /// layers get no mark.
    /// </summary>
    public IReadOnlyList<Vector3> MultiSelectionPositions => _selectedEntity is MultiSelectionEntity multi
        ? multi.Items
            .Where(IsLayerShown)
            // The stored places do not change until the end of a drag.
            .Select(item => CanMove(item) && GetMarkPosition(item) is { } place ? _manipulationController.Follow(place) : GetMarkPosition(item))
            .OfType<Vector3>()
            .ToArray()
        : [];

    private bool IsLayerShown(MapEntity entity) => entity switch
    {
        PlacementEntity { IsVisible: true } => PlacementsVisible,
        EffectEntity { Effect.IsVisible: true } => EffectsVisible,
        LightEntity => LightsVisible,
        _ => false
    };

    /// <summary>
    /// Selects the things of the scene list together. Only those that can be deleted take part in a selection of more
    /// than one. The last item is the one that was picked last.
    /// </summary>
    public void SelectItems(IReadOnlyList<object> outlineItems)
    {
        var entities = outlineItems.Select(EntityOf).OfType<MapEntity>().ToArray();
        if (entities.Length > 1)
        {
            SelectEntities(entities);
        }
        else
        {
            var item = outlineItems.Count > 0 ? outlineItems[^1] : null;
            // Picking one of several again leaves only that one.
            ClearMultiSelection();
            SelectedOutlineItem = item;
        }
    }

    /// <summary>Adds an object, effect or light to the selection, or takes it out.</summary>
    private void ToggleSelection(MapEntity entity)
    {
        if (!CanSelectTogether(entity))
        {
            return;
        }
        var selected = SelectedTogether().ToList();
        var key = KeyOf(entity);
        if (selected.RemoveAll(other => ReferenceEquals(KeyOf(other), key)) == 0)
        {
            selected.Add(entity);
        }
        SelectEntities(selected);
    }

    /// <summary>Selects what is under the pointer, for a menu. Anything that is already selected keeps the whole selection.</summary>
    /// <returns>Whether there is something under the pointer.</returns>
    public bool PointAt(Point point, OpenGL3DControl control)
    {
        SetSpawnPoint(point, control);
        if (PickEntityAt(point, control) is not { } entity)
        {
            return false;
        }
        if (!SelectedTogether().Any(item => ReferenceEquals(KeyOf(item), KeyOf(entity))))
        {
            SelectEntity(entity);
        }
        return true;
    }

    public bool CanSelectSameModel => SelectedTogether().Any(item => item is PlacementEntity);

    /// <summary>Selects all objects with the models of the selected objects, for example to give them another one.</summary>
    public void SelectSameModel()
    {
        var selected = SelectedTogether().OfType<PlacementEntity>().ToArray();
        var models = selected.Select(placement => placement.Placement.ModelHash).ToHashSet();
        // The scene list shows the last one.
        SelectEntities([
            .. _placements.Values.Where(placement => models.Contains(placement.Placement.ModelHash)).Except(selected),
            .. selected
        ]);
    }

    public void ClearMultiSelection()
    {
        if (_selectedEntity is MultiSelectionEntity)
        {
            ClearSelection();
        }
    }

    private IEnumerable<MapEntity> SelectedTogether() => _selectedEntity switch
    {
        MultiSelectionEntity multi => multi.Items,
        { } entity when CanSelectTogether(entity) => [entity],
        _ => []
    };

    private static bool CanSelectTogether(MapEntity entity) =>
        entity is PlacementEntity or EffectEntity or LightEntity { CanEditStructure: true };

    private void SelectEntities(IReadOnlyList<MapEntity> entities)
    {
        var distinct = entities.DistinctBy(KeyOf, ReferenceEqualityComparer.Instance).ToArray();
        if (distinct.Length > 1)
        {
            // Selected first, so that the scene list does not pass through an empty selection.
            SetSelectedEntity(CreateMultiSelection(distinct), OutlineItemOf(distinct[^1]));
            _collisionEditor.ClearSelection();
            return;
        }
        _collisionEditor.ClearSelection();
        if (distinct.Length == 1)
        {
            SelectEntity(distinct[0]);
        }
        else
        {
            SetSelectedEntity(null, null);
        }
    }

    private MultiSelectionEntity CreateMultiSelection(IReadOnlyList<MapEntity> entities) =>
        new(entities) { Shared = new SharedProperties(this, entities) };

    private MapEntity? EntityOf(object outlineItem) => outlineItem switch
    {
        PlacementEntity placement => placement,
        CollisionEffectViewModel effect => new EffectEntity(effect),
        LightEntity { CanEditStructure: true } light => light,
        _ => null
    };

    private static object OutlineItemOf(MapEntity entity) =>
        entity is EffectEntity effect ? effect.Effect : entity;

    /// <summary>What stays the same when the entities are made again after an edit.</summary>
    private static object KeyOf(MapEntity entity) => entity switch
    {
        PlacementEntity placement => placement.Placement,
        EffectEntity effect => effect.Effect,
        LightEntity { Light: { } light } => light,
        _ => entity
    };

    /// <summary>The entity that stands for the same thing now. Null when it is gone.</summary>
    private MapEntity? FindEntity(object key) => key switch
    {
        PlacedModelReference placement => _placements.GetValueOrDefault(placement),
        CollisionEffectViewModel effect => TreeTraversal
            .Flatten(_collisionEditor.Effects, parent => parent.Children)
            .Contains(effect) ? new EffectEntity(effect) : null,
        LitLight light => _lightEntities.FirstOrDefault(entity => ReferenceEquals(entity.Light, light)),
        _ => null
    };

    /// <summary>Lists were made again, so the selection has to point at their new entries.</summary>
    private void RebindMultiSelection(IReadOnlyList<object> keys)
    {
        var entities = keys.Select(FindEntity).OfType<MapEntity>().ToArray();
        if (entities.Length > 1)
        {
            SetSelectedEntity(CreateMultiSelection(entities), OutlineItemOf(entities[^1]));
        }
        else
        {
            SelectEntities(entities);
        }
    }

    /// <summary>The keys of the selection, taken before the lists are made again.</summary>
    private IReadOnlyList<object> MultiSelectionKeys() =>
        _selectedEntity is MultiSelectionEntity multi ? multi.Items.Select(KeyOf).ToArray() : [];

    private Vector3? GetMarkPosition(MapEntity entity) => entity switch
    {
        PlacementEntity { Placement.Position: { } position } => position,
        PlacementEntity { Models: [var model, ..] } => model.Position,
        _ => GetEntityPosition(entity)
    };

    /// <summary>
    /// Starts a selection box. In the camo view it takes Shift and selects faces. Elsewhere it takes the key that adds
    /// to the selection.
    /// </summary>
    private bool TryStartSelectionBox(Point point, bool isShiftHeld, bool isAddHeld)
    {
        if (!(IsCamoView ? isShiftHeld : isAddHeld) || _activeTool != MapTool.Select)
        {
            return false;
        }
        _boxStart = point;
        return true;
    }

    private bool TryDragSelectionBox(Point point)
    {
        if (_boxStart is not { } start)
        {
            return false;
        }
        SetSelectionBox(new Rect(
            new Point(Math.Min(start.X, point.X), Math.Min(start.Y, point.Y)),
            new Point(Math.Max(start.X, point.X), Math.Max(start.Y, point.Y))));
        return true;
    }

    private bool TryFinishSelectionBox(Point point, OpenGL3DControl control)
    {
        if (!TryDragSelectionBox(point))
        {
            return false;
        }
        var box = _selectionBox;
        _boxStart = null;
        SetSelectionBox(default);

        var isClick = box.Width < SmallestBox && box.Height < SmallestBox;
        if (IsCamoView)
        {
            if (isClick)
            {
                ToggleFaceAt(point, control);
            }
            else
            {
                SelectFacesInBox(box, control);
            }
        }
        else if (!isClick)
        {
            SelectInBox(box, control);
        }
        else if (PickEntityAt(point, control) is { } entity)
        {
            // Collision and navigation are not selected together with anything, so they are selected alone.
            if (CanSelectTogether(entity))
            {
                ToggleSelection(entity);
            }
            else
            {
                SelectEntity(entity);
            }
        }
        return true;
    }

    private void SetSelectionBox(Rect box)
    {
        if (_selectionBox == box)
        {
            return;
        }
        _selectionBox = box;
        OnPropertyChanged(nameof(SelectionBox));
        OnPropertyChanged(nameof(HasSelectionBox));
    }

    /// <summary>Adds everything that is shown in a box on the screen to the selection.</summary>
    private void SelectInBox(Rect box, OpenGL3DControl control)
    {
        var camera = control.Scene.Camera;
        var models = _sceneHost.GetLayerModels(SceneLayer.VisualModels)
            .Where(IsPickedObject)
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Effects))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Lights))
            .Where(model => model.Visible);
        var found = SelectionBoxPicker
            .FindTriangles(box, control.Bounds.Size, camera.GetViewMatrix() * camera.GetProjectionMatrix(), models)
            // One entry for each model is enough.
            .DistinctBy(hit => hit.Model)
            .Select(hit => EntityAt(new SelectionHit(hit.Model, hit.Triangle, 0)))
            .OfType<MapEntity>()
            .Where(CanSelectTogether);
        SelectEntities([.. SelectedTogether(), .. found]);
    }
}
