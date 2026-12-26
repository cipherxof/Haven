using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.Navigation;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Something on the map that a list outside of it can lead to.</summary>
public abstract record MapTarget;

public sealed record MarkerTarget(GeoEffect Marker) : MapTarget;

/// <param name="Position">Where the object is, to find it again after a change of the script made all objects anew.</param>
public sealed record ObjectTarget(PlacedModelReference Placement, uint Model, Vector3? Position) : MapTarget;

public sealed record StageModelTarget(uint Model) : MapTarget;

public sealed record LightTarget(LitLight Light) : MapTarget;

/// <param name="Node">Null for the whole zone.</param>
public sealed record NavigationTarget(int Zone, int? Node) : MapTarget;

/// <summary>The sun and the ambient light of a file.</summary>
public sealed record GlobalLightTarget(LitFile Lights) : MapTarget;

/// <param name="Index">Its place in the list of the script, from 0.</param>
public sealed record CameraTarget(int Index) : MapTarget;

/// <summary>Where something was that is not on the map any more.</summary>
public sealed record PlaceTarget(Vector3 Position) : MapTarget;

public sealed partial class MapEditorViewModel
{
    /// <summary>What the camera shows around an object that has no model to look at.</summary>
    private const float EmptyPlaceRadius = 1000;

    /// <summary>Selects something and moves the camera to it. Its layer is shown for that.</summary>
    /// <returns>False when it is not on the map any more.</returns>
    public bool Show(MapTarget target)
    {
        switch (target)
        {
            case MarkerTarget { Marker: var marker } when _collisionEditor.FindEffect(marker) is { } effect:
                if (!effect.IsInMode)
                {
                    ShowAllGameModes();
                }
                EffectsVisible = true;
                SelectedOutlineItem = effect;
                break;
            case ObjectTarget wanted when FindPlacement(wanted) is { } placement:
                if (_placements.GetValueOrDefault(placement) is not { } entity)
                {
                    ClearSelection();
                    return ShowPlace(placement.Position);
                }
                PlacementsVisible = true;
                SelectedOutlineItem = entity;
                break;
            case StageModelTarget { Model: var model } when _stageModels.FirstOrDefault(stage => stage.Reference.Hash == model) is { } stageModel:
                VisualModelsVisible = true;
                SelectedOutlineItem = stageModel;
                break;
            case LightTarget { Light: var light } when FindEntity(light) is LightEntity lightEntity:
                LightsVisible = true;
                SelectedOutlineItem = lightEntity;
                break;
            case NavigationTarget { Zone: var zone, Node: var node } when FindNavigation(zone, node ?? -1) is { } item:
                NavigationVisible = true;
                SelectedOutlineItem = item;
                break;
            case CameraTarget { Index: var index } when _cameras.ElementAtOrDefault(index) is { } camera:
                CamerasVisible = true;
                SelectedOutlineItem = camera;
                break;
            case GlobalLightTarget { Lights: var lights } when FindGlobalLight(lights) is { } global:
                // It shines everywhere, so there is no place to go to.
                SelectedOutlineItem = global;
                return true;
            case PlaceTarget { Position: var place }:
                ClearSelection();
                return ShowPlace(place);
            default:
                return false;
        }
        FocusSelected();
        return true;
    }

    private PlacedModelReference? FindPlacement(ObjectTarget target) =>
        _gcxEditor.Placements.FirstOrDefault(placement => ReferenceEquals(placement, target.Placement)) ??
        _gcxEditor.Placements.FirstOrDefault(placement =>
            placement.ModelHash == target.Model && placement.Position == target.Position);

    private LightEntity? FindGlobalLight(LitFile lights) =>
        _lightEntities.FirstOrDefault(entity => entity.IsGlobal && ReferenceEquals(entity.Session.Document, lights));

    private NavigationOutlineItem? FindNavigation(int zone, int node) => TreeTraversal
        .Flatten(NavigationEditor.Outline, item => item.Children)
        .FirstOrDefault(item => item.ZoneIndex == zone && item.NodeIndex == node);

    private bool ShowPlace(Vector3? position)
    {
        if (position is not { } place)
        {
            return false;
        }
        CloseCameraView();
        _sceneHost.ViewportControl.FocusOnBounds(place, EmptyPlaceRadius, 1.5f);
        return true;
    }
}
