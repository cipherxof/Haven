using System;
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

    private bool CanTurnSelection => _selectedEntity switch
    {
        PlacementEntity placement => placement.CanEditRotation,
        EffectEntity effect => GeoEffectLayout.CanRotate(effect.Effect.Effect),
        CameraEntity => true,
        _ => false
    };

    private void FinishTurn(MapEntity entity, MapManipulationTarget target, Vector3 rotation)
    {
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
            _manipulationController.PreviewRotation(target, target.Rotation);
        }
        (entity as PlacementEntity)?.RefreshTransformFromSource();
        SetManipulationStatus(problem ?? string.Empty);
    }

    /// <summary>The selected object, if it can be moved and is shown.</summary>
    private MapEntity? GetMovableSelection() => _selectedEntity switch
    {
        PlacementEntity { CanEditPosition: true } placement when PlacementsVisible => placement,
        EffectEntity { Effect.IsVisible: true } effect when EffectsVisible => effect,
        LightEntity { CanEditPosition: true } light when LightsVisible => light,
        CameraEntity camera when CamerasVisible => camera,
        null when NavigationVisible && NavigationEditor is { CanEditNode: true, Selected: { } node } &&
                  _navigation.Zon is { } session && SelectedNavigationNode >= 0 =>
            new NavigationEntity(new NavigationPrimitive(false, node.ZoneIndex, node.NodeIndex, 0), session.Id),
        _ => null
    };

    private Vector3? GetMovablePosition(MapEntity? entity) =>
        entity is NavigationEntity
            ? NavigationEditor.Selected?.Entity is ZonNode { Position: var position }
                ? new Vector3(position.X, position.Y, position.Z)
                : null
            : entity == null ? null : GetEntityPosition(entity);

    private void HoverGizmo(MapDragAxis handle)
    {
        if (_hoveredHandle != handle)
        {
            _hoveredHandle = handle;
            GizmoChanged?.Invoke();
        }
    }
}
