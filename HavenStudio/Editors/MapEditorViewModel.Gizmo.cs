using System;
using Avalonia3DControl;
using HavenStudio.Formats.Zon;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>The arrows that move the selected object.</summary>
public sealed partial class MapEditorViewModel
{
    private MapDragAxis _hoveredHandle;

    /// <summary>Raised when another part of the gizmo is highlighted.</summary>
    public event Action? GizmoChanged;

    /// <summary>The part of the gizmo that is held or under the pointer.</summary>
    public MapDragAxis ActiveHandle =>
        _manipulationController.IsPointerPressed ? _manipulationController.Handle : _hoveredHandle;

    public bool IsMovingSelection => _manipulationController.IsDragging;

    /// <summary>How far the object was dragged since the button was pressed.</summary>
    public Vector3 DragOffset => _manipulationController.Offset;

    public MapGizmo? GetGizmo(OpenGL3DControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        var position = _manipulationController.IsDragging
            ? _manipulationController.Position
            : _activeTool == MapTool.Select ? GetMovablePosition(GetMovableSelection()) : null;
        return position is { } point ? MapGizmo.Create(control.Scene.Camera, control.Bounds.Size, point) : null;
    }

    /// <summary>The selected object, if it can be moved and is shown.</summary>
    private MapEntity? GetMovableSelection() => _selectedEntity switch
    {
        PlacementEntity { CanEditPosition: true } placement when PlacementsVisible => placement,
        EffectEntity { Effect.IsVisible: true } effect when EffectsVisible => effect,
        LightEntity { CanEditPosition: true } light when LightsVisible => light,
        null when NavigationVisible && NavigationEditor is { CanEditNode: true, Selected: { } node } &&
                  _navigation.Zon is { } session && _navigationSelectionModels.Count > 0 =>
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
