using System;
using System.Linq;
using Avalonia3DControl;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Zon;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>The arrows and rings that move and turn the selected object.</summary>
public sealed partial class MapEditorViewModel
{
    private MapDragAxis _hoveredHandle;

    /// <summary>Raised when another part of the gizmo is highlighted.</summary>
    public event Action? GizmoChanged;

    /// <summary>The part of the gizmo that is held or under the pointer.</summary>
    public MapDragAxis ActiveHandle =>
        _manipulationController.IsPointerPressed ? _manipulationController.Handle : _hoveredHandle;

    /// <summary>Whether the selected object is moved or turned right now.</summary>
    public bool IsDraggingSelection => _manipulationController.IsDragging;

    /// <summary>How far the object was dragged since the button was pressed.</summary>
    public Vector3 DragOffset => _manipulationController.Offset;

    /// <summary>The ring that is held and the angle where it was grabbed, while the object is turned.</summary>
    public (GizmoRing Ring, double Start)? HeldRing => _manipulationController.HeldRing;

    public int TurnedDegrees => _manipulationController.TurnedDegrees;

    public MapGizmo? GetGizmo(OpenGL3DControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        var position = _manipulationController.IsDragging
            ? _manipulationController.Position
            : _activeTool == MapTool.Select ? GetMovablePosition(GetMovableSelection()) : null;
        return position is { } point
            ? MapGizmo.Create(control.Scene.Camera, control.Bounds.Size, point, CanTurnSelection)
            : null;
    }

    private bool CanTurnSelection => _selectedEntity is MultiSelectionEntity multi
        // Turning only a part of them would tear them apart. Lights without a direction just move along.
        ? multi.Items.Where(CanMove).All(item => CanTurn(item) || item is LightEntity)
        : CanTurn(_selectedEntity);

    private static bool CanTurn(MapEntity? entity) => entity switch
    {
        PlacementEntity placement => placement.CanEditRotation,
        EffectEntity effect => GeoEffectLayout.CanRotate(effect.Effect.Effect),
        CameraEntity => true,
        LightEntity { IsCharacterLight: true } => true,
        _ => false
    };

    private void FinishTurn(MapEntity entity, MapManipulationTarget target, (Vector3 Axis, float Angle) turn)
    {
        if (entity is MultiSelectionEntity multi)
        {
            TurnTogether(multi, target, turn);
            return;
        }
        if (entity is LightEntity light)
        {
            if (turn.Angle != 0)
            {
                WritePlaces("turn light", [new(light, target.Position, turn)], []);
            }
            SetManipulationStatus(string.Empty);
            return;
        }
        var rotation = EulerRotation.Turn(target.Rotation, turn.Axis, turn.Angle);
        if (entity is CameraEntity camera)
        {
            ChangeCamera(camera, $"turn {camera.DisplayName.ToLowerInvariant()}", camera.Camera.TurnTo(rotation));
            return;
        }
        var problem = rotation == target.Rotation ? null : entity switch
        {
            PlacementEntity { Placement: var placement } => RotatePlacement(placement, rotation),
            EffectEntity { Effect.Effect: var effect } => EditEffect(
                "rotate effect", effect, marker => marker.SetRotation(rotation.X, rotation.Y, rotation.Z)),
            _ => null
        };
        if (problem != null)
        {
            _manipulationController.PreviewTurn(target, turn.Axis, 0);
        }
        (entity as PlacementEntity)?.RefreshTransformFromSource();
        SetManipulationStatus(problem ?? string.Empty);
    }

    /// <summary>What is selected, if it can be moved and is shown.</summary>
    private MapEntity? GetMovableSelection() => _selectedEntity switch
    {
        MultiSelectionEntity multi when multi.Items.Any(CanMove) => multi,
        { } entity when CanMove(entity) => entity,
        null when NavigationVisible && NavigationEditor is { CanEditNode: true, Selected: { } node } &&
                  _navigation.Zon is { } session && SelectedNavigationNode >= 0 =>
            new NavigationEntity(new NavigationPrimitive(false, node.ZoneIndex, node.NodeIndex, 0), session.Id),
        _ => null
    };

    private bool CanMove(MapEntity entity) => entity switch
    {
        PlacementEntity { CanEditPosition: true, Placement.Position: not null, IsVisible: true, IsLocked: false } =>
            PlacementsVisible,
        EffectEntity { Effect.IsVisible: true } => EffectsVisible,
        LightEntity { CanEditPosition: true } => LightsVisible,
        CameraEntity => CamerasVisible,
        _ => false
    };

    private Vector3? GetMovablePosition(MapEntity? entity) => entity switch
    {
        null => null,
        NavigationEntity => NavigationEditor.Selected?.Entity is ZonNode { Position: var position }
            ? new Vector3(position.X, position.Y, position.Z)
            : null,
        MultiSelectionEntity multi => GetMiddle(multi),
        _ => GetEntityPosition(entity)
    };

    /// <summary>The middle of what can be moved in a selection. The gizmo is there.</summary>
    private Vector3 GetMiddle(MultiSelectionEntity multi)
    {
        var places = multi.Items.Where(CanMove).Select(GetEntityPosition).OfType<Vector3>().ToArray();
        return (places.Aggregate(Vector3.ComponentMin) + places.Aggregate(Vector3.ComponentMax)) / 2;
    }

    private void HoverGizmo(MapDragAxis handle)
    {
        if (_hoveredHandle != handle)
        {
            _hoveredHandle = handle;
            GizmoChanged?.Invoke();
        }
    }
}
