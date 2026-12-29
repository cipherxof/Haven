using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl;
using Avalonia3DControl.Core;
using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Mdn;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

public enum SceneLayer
{
    VisualModels,
    Collision,
    Effects,
    Lights,
    Cameras,
    Grid,
    Navigation,
    NavigationSelection,
    Overlay
}

/// <summary>A model of an object that was taken out of the scene.</summary>
/// <param name="Index">Its place in the list of visual models.</param>
public sealed record RemovedPlacementModel(
    Model3D Model,
    PlacedModelReference Placement,
    int Index,
    bool IsVisible,
    RenderMode? RenderMode);

public sealed class SceneHost
{
    /// <summary>From here on, the camera is well above what it looks at, and still sees what is around it.</summary>
    private static readonly float PitchFromAbove = MathHelper.DegreesToRadians(-25);

    private readonly Dictionary<SceneLayer, List<Model3D>> _layers =
        Enum.GetValues<SceneLayer>().ToDictionary(layer => layer, _ => new List<Model3D>());
    private readonly Dictionary<SceneLayer, bool> _layerVisibility =
        Enum.GetValues<SceneLayer>().ToDictionary(
            layer => layer,
            layer => layer is not SceneLayer.Collision
                and not SceneLayer.Effects
                and not SceneLayer.Lights
                and not SceneLayer.Cameras
                and not SceneLayer.Navigation
                and not SceneLayer.NavigationSelection);
    private readonly Dictionary<Model3D, bool> _modelVisibility = new();
    private readonly Dictionary<Model3D, RenderMode?> _modelRenderModes = new();
    private readonly Dictionary<SceneLayer, RenderMode?> _layerRenderModes =
        Enum.GetValues<SceneLayer>().ToDictionary(layer => layer, _ => (RenderMode?)null);
    private readonly Dictionary<Model3D, PlacedModelReference> _placementByModel = new();
    private bool _stageModelsVisible = true;
    private float _visualModelsMute;
    private IReadOnlyList<Model3D> _outlinedModels = [];
    private bool _areEditingAidsVisible = true;
    private static readonly Vector3 ViewportBackground = new(0.102f, 0.110f, 0.125f);

    private bool _placementsVisible = true;
    private (Vector3 Position, Vector3 Target)? _viewBeforeOverhead;
    private (Vector3 Position, Vector3 Forward)? _viewBeforeCamera;

    public OpenGL3DControl ViewportControl { get; } = new();
    public Scene3D Scene => ViewportControl.Scene;

    public event Action<SceneLayer>? LayerChanged;

    public SceneHost()
    {
        ViewportControl.CameraMode = CameraMode.Editor;
        ViewportControl.CameraSpeedScale = 10f;
        ViewportControl.Scene.BackgroundColor = ViewportBackground;
    }

    /// <summary>True while the camera looks straight down.</summary>
    public bool IsOverhead => ViewportControl.EditorCamera is { } camera &&
        camera.Pitch < -MathHelper.DegreesToRadians(89.5f);

    /// <summary>Looks straight down on the whole stage, or returns to the view from before.</summary>
    public void SetOverhead(bool overhead)
    {
        if (overhead == IsOverhead || ViewportControl.EditorCamera is not { } camera)
        {
            return;
        }
        if (overhead)
        {
            _viewBeforeOverhead = (Scene.Camera.Position, Scene.Camera.Target);
            ViewportControl.ShowOverheadView();
        }
        else if (_viewBeforeOverhead is { } view)
        {
            camera.SetPosition(view.Position);
            camera.LookAt(view.Target);
        }
        else
        {
            camera.Reset();
        }
        ViewportControl.RequestNextFrameRendering();
    }

    /// <summary>Where the viewer is and where they look.</summary>
    public (Vector3 Position, Vector3 Direction) CurrentView => ViewportControl.EditorCamera is { } camera
        ? (camera.Position, camera.Forward)
        : (Scene.Camera.Position, Vector3.Normalize(Scene.Camera.Target - Scene.Camera.Position));

    /// <summary>The view of the viewer as it can be stored. Null in a viewport without an editor camera.</summary>
    public CameraView? View => ViewportControl.EditorCamera is { } camera
        ? new CameraView(camera.Position.X, camera.Position.Y, camera.Position.Z, camera.Yaw, camera.Pitch)
        : null;

    public void GoTo(CameraView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (ViewportControl.EditorCamera is not { } camera)
        {
            return;
        }
        if (!IsOverhead)
        {
            // The view can look straight down, and leaving that returns to here.
            _viewBeforeOverhead = (camera.Position, camera.Position + camera.Forward);
        }
        camera.SetView(new Vector3(view.X, view.Y, view.Z), view.Yaw, view.Pitch);
        ViewportControl.RequestNextFrameRendering();
    }

    /// <summary>
    /// Turns the view down when it is level or goes up. A camera that looks up at something on the ground would be below
    /// the ground.
    /// </summary>
    public void LookFromAbove()
    {
        if (ViewportControl.EditorCamera is { } camera && camera.Pitch > PitchFromAbove)
        {
            camera.SetView(camera.Position, camera.Yaw, PitchFromAbove);
        }
    }

    /// <summary>Shows what a camera of the map sees, until <see cref="CloseCamera"/>.</summary>
    public void ShowCamera(StageCamera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        if (ViewportControl.EditorCamera is not { } editor)
        {
            return;
        }
        _viewBeforeCamera ??= CurrentView;
        editor.FramedView = camera.ViewSize;
        SetView(editor, camera.Position, camera.Direction);
    }

    /// <summary>Returns to the view from before <see cref="ShowCamera"/>.</summary>
    public void CloseCamera()
    {
        if (_viewBeforeCamera is not { } view || ViewportControl.EditorCamera is not { } editor)
        {
            return;
        }
        _viewBeforeCamera = null;
        editor.FramedView = null;
        SetView(editor, view.Position, view.Forward);
    }

    private void SetView(EditorCameraController editor, Vector3 position, Vector3 direction)
    {
        // The direction comes from the difference, so it needs a place where that is exact.
        editor.SetPosition(Vector3.Zero);
        editor.LookAt(direction);
        editor.SetPosition(position);
        ViewportControl.RequestNextFrameRendering();
    }

    public void AddModel(string modelType)
    {
        var model = Scene.CreateModel(modelType);
        if (model is null)
        {
            return;
        }

        var models = _layers[SceneLayer.VisualModels].ToList();
        models.Add(model);
        ReplaceLayer(SceneLayer.VisualModels, models);
    }

    public void ClearModels()
    {
        foreach (var layer in Enum.GetValues<SceneLayer>())
        {
            ClearLayer(layer);
        }
    }

    public void ReplaceLayer(SceneLayer layer, IEnumerable<Model3D> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        ExchangeModels(layer, models);
        ViewportControl.RequestNextFrameRendering();
        LayerChanged?.Invoke(layer);
    }

    private void ExchangeModels(SceneLayer layer, IEnumerable<Model3D> models)
    {
        var replacement = models.Distinct().ToList();
        var current = _layers[layer];
        var desiredVisibility = replacement.ToDictionary(
            model => model,
            model => _modelVisibility.GetValueOrDefault(model, model.Visible));
        var desiredRenderModes = replacement.ToDictionary(
            model => model,
            model => _modelRenderModes.GetValueOrDefault(model, model.RenderModeOverride));
        var retainedPlacements = layer == SceneLayer.VisualModels
            ? replacement
                .Where(model => _placementByModel.ContainsKey(model))
                .ToDictionary(model => model, model => _placementByModel[model])
            : new Dictionary<Model3D, PlacedModelReference>();

        // A layer can have thousands of models, so searching the list for each of them takes long.
        var leaving = current.ToHashSet();
        Scene.Models.RemoveAll(leaving.Contains);
        foreach (var model in current)
        {
            _modelVisibility.Remove(model);
            _modelRenderModes.Remove(model);
            if (layer == SceneLayer.VisualModels)
            {
                _placementByModel.Remove(model);
            }
        }

        current.Clear();
        var present = Scene.Models.ToHashSet();
        foreach (var model in replacement)
        {
            current.Add(model);
            _modelVisibility[model] = desiredVisibility[model];
            _modelRenderModes[model] = desiredRenderModes[model];
            if (layer == SceneLayer.VisualModels && retainedPlacements.TryGetValue(model, out var placement))
            {
                _placementByModel[model] = placement;
            }
            ApplyModelVisibility(layer, model);
            ApplyModelRenderMode(layer, model);
            if (layer == SceneLayer.VisualModels)
            {
                model.Mute = _visualModelsMute;
            }
            if (present.Add(model))
            {
                Scene.Models.Add(model);
            }
        }
    }

    public void ClearLayer(SceneLayer layer)
    {
        ReplaceLayer(layer, Array.Empty<Model3D>());
    }

    public void SetLayerVisible(SceneLayer layer, bool visible)
    {
        if (_layerVisibility[layer] == visible)
        {
            return;
        }

        _layerVisibility[layer] = visible;
        foreach (var model in _layers[layer])
        {
            ApplyModelVisibility(layer, model);
            model.VerticesNeedUpdate = true;
        }

        ViewportControl.RequestNextFrameRendering();
        LayerChanged?.Invoke(layer);
    }

    public bool IsLayerVisible(SceneLayer layer) => _layerVisibility[layer];

    public void SetLayerRenderMode(SceneLayer layer, RenderMode? renderMode)
    {
        if (_layerRenderModes[layer] == renderMode)
        {
            return;
        }

        _layerRenderModes[layer] = renderMode;
        foreach (var model in _layers[layer])
        {
            ApplyModelRenderMode(layer, model);
        }
        ViewportControl.RequestNextFrameRendering();
    }

    /// <summary>Draws the stage and its objects grey and dark, from 0 (unchanged) to 1.</summary>
    public void MuteVisualModels(float mute)
    {
        if (_visualModelsMute == mute)
        {
            return;
        }

        _visualModelsMute = mute;
        foreach (var model in _layers[SceneLayer.VisualModels])
        {
            model.Mute = mute;
        }
        ViewportControl.RequestNextFrameRendering();
    }

    /// <summary>Draws a line around these models, and around no others.</summary>
    public void OutlineModels(IReadOnlyList<Model3D> models)
    {
        if (_outlinedModels.SequenceEqual(models))
        {
            return;
        }

        foreach (var model in _outlinedModels)
        {
            model.HasOutline = false;
        }
        _outlinedModels = models;
        ShowOutlines();
    }

    /// <summary>Shows or hides the outline of the selection and the axes in the corner.</summary>
    public void SetEditingAidsVisible(bool visible)
    {
        _areEditingAidsVisible = visible;
        Scene.MiniAxes.Visible = visible;
        ShowOutlines();
    }

    private void ShowOutlines()
    {
        foreach (var model in _outlinedModels)
        {
            model.HasOutline = _areEditingAidsVisible;
        }
        ViewportControl.RequestNextFrameRendering();
    }

    public bool StageModelsVisible => _stageModelsVisible;

    public bool PlacementsVisible => _placementsVisible;

    public void SetStageModelsVisible(bool visible)
    {
        if (_stageModelsVisible == visible)
        {
            return;
        }

        _stageModelsVisible = visible;
        foreach (var model in _layers[SceneLayer.VisualModels].Where(model => !_placementByModel.ContainsKey(model)))
        {
            ApplyModelVisibility(SceneLayer.VisualModels, model);
        }
        ViewportControl.RequestNextFrameRendering();
    }

    public void SetPlacementsVisible(bool visible)
    {
        if (_placementsVisible == visible)
        {
            return;
        }

        _placementsVisible = visible;
        foreach (var model in _placementByModel.Keys)
        {
            ApplyModelVisibility(SceneLayer.VisualModels, model);
        }
        ViewportControl.RequestNextFrameRendering();
    }

    public IReadOnlyList<Model3D> GetLayerModels(SceneLayer layer) => _layers[layer];

    public void SetModelVisible(SceneLayer layer, Model3D model, bool visible)
    {
        if (!_layers[layer].Contains(model))
        {
            return;
        }

        _modelVisibility[model] = visible;
        ApplyModelVisibility(layer, model);
        model.VerticesNeedUpdate = true;
        ViewportControl.RequestNextFrameRendering();
    }

    /// <summary>Whether a model is shown when its layer is.</summary>
    public bool IsModelVisible(Model3D model) => _modelVisibility.GetValueOrDefault(model, model.Visible);

    public bool TryGetPlacement(Model3D model, out PlacedModelReference placement)
    {
        return _placementByModel.TryGetValue(model, out placement!);
    }

    public IReadOnlyList<PlacedModelReference> GetPlacements()
    {
        return _placementByModel.Values.Distinct().ToArray();
    }

    public void LoadMdn(Mdn mdn, IWorkspaceCatalog workspace)
    {
        var models = MdnSceneRenderer.BuildModels(mdn);
        ReplaceLayer(SceneLayer.VisualModels, models);
        FocusCameraOnMdn(mdn);
        MdnSceneRenderer.ApplyTextures(ViewportControl, mdn, models, MdnSceneRenderer.ResolveTextures(mdn, workspace));
        ViewportControl.RequestNextFrameRendering();
    }

    public void AppendMdn(Mdn mdn, IWorkspaceCatalog workspace)
    {
        var appended = MdnSceneRenderer.BuildModels(mdn);
        var models = _layers[SceneLayer.VisualModels].Concat(appended).ToList();
        ReplaceLayer(SceneLayer.VisualModels, models);
        MdnSceneRenderer.ApplyTextures(ViewportControl, mdn, appended, MdnSceneRenderer.ResolveTextures(mdn, workspace));
        ViewportControl.RequestNextFrameRendering();
    }

    public void ReplaceModels(IReadOnlyList<MdnSceneBatch> batches)
    {
        ArgumentNullException.ThrowIfNull(batches);
        var models = batches.SelectMany(batch => batch.Models).ToList();
        // The change is reported when the objects of the models are known, so that a selected object stays selected.
        ExchangeModels(SceneLayer.VisualModels, models);
        _placementByModel.Clear();

        foreach (var batch in batches)
        {
            if (batch.Placement != null)
            {
                foreach (var model in batch.Models)
                {
                    _placementByModel[model] = batch.Placement;
                }
            }

            MdnSceneRenderer.ApplyTextures(ViewportControl, batch.Document, batch.Models, batch.Textures);
        }

        foreach (var model in models)
        {
            ApplyModelVisibility(SceneLayer.VisualModels, model);
        }

        LayerChanged?.Invoke(SceneLayer.VisualModels);
        ViewportControl.RequestNextFrameRendering();
    }

    public void ReplacePlacementModels(
        IEnumerable<PlacedModelReference> placements,
        IReadOnlyList<MdnSceneBatch> batches)
    {
        ArgumentNullException.ThrowIfNull(placements);
        ArgumentNullException.ThrowIfNull(batches);
        var targets = placements.ToHashSet();
        if (targets.Count == 0)
        {
            return;
        }
        if (batches.Any(batch => batch.Placement == null || !targets.Contains(batch.Placement)))
        {
            throw new ArgumentException(
                "Targeted placement batches must belong to one of the replaced placements.",
                nameof(batches));
        }

        TakePlacements(targets);
        var models = _layers[SceneLayer.VisualModels];
        foreach (var batch in batches)
        {
            foreach (var model in batch.Models)
            {
                if (models.Contains(model))
                {
                    continue;
                }

                models.Add(model);
                _modelVisibility[model] = model.Visible;
                _modelRenderModes[model] = model.RenderModeOverride;
                Scene.Models.Add(model);
                _placementByModel[model] = batch.Placement!;
                ApplyModelVisibility(SceneLayer.VisualModels, model);
                ApplyModelRenderMode(SceneLayer.VisualModels, model);
                model.Mute = _visualModelsMute;
            }

            MdnSceneRenderer.ApplyTextures(ViewportControl, batch.Document, batch.Models, batch.Textures);
        }

        ViewportControl.RequestNextFrameRendering();
        LayerChanged?.Invoke(SceneLayer.VisualModels);
    }

    /// <summary>Takes objects out of the scene. <see cref="RestorePlacements"/> puts them back with their textures.</summary>
    public IReadOnlyList<RemovedPlacementModel> RemovePlacements(IReadOnlySet<PlacedModelReference> placements)
    {
        ArgumentNullException.ThrowIfNull(placements);
        var removed = TakePlacements(placements);
        ViewportControl.RequestNextFrameRendering();
        LayerChanged?.Invoke(SceneLayer.VisualModels);
        return removed;
    }

    public void RestorePlacements(IReadOnlyList<RemovedPlacementModel> removed)
    {
        ArgumentNullException.ThrowIfNull(removed);
        var models = _layers[SceneLayer.VisualModels];
        foreach (var item in removed.OrderBy(item => item.Index))
        {
            models.Insert(Math.Min(item.Index, models.Count), item.Model);
            Scene.Models.Add(item.Model);
            _modelVisibility[item.Model] = item.IsVisible;
            _modelRenderModes[item.Model] = item.RenderMode;
            _placementByModel[item.Model] = item.Placement;
            ApplyModelVisibility(SceneLayer.VisualModels, item.Model);
            ApplyModelRenderMode(SceneLayer.VisualModels, item.Model);
            item.Model.Mute = _visualModelsMute;
        }
        ViewportControl.RequestNextFrameRendering();
        LayerChanged?.Invoke(SceneLayer.VisualModels);
    }

    private List<RemovedPlacementModel> TakePlacements(IReadOnlySet<PlacedModelReference> placements)
    {
        var removed = new List<RemovedPlacementModel>();
        var models = _layers[SceneLayer.VisualModels];
        for (var index = models.Count - 1; index >= 0; index--)
        {
            var model = models[index];
            if (!_placementByModel.TryGetValue(model, out var placement) || !placements.Contains(placement))
            {
                continue;
            }

            removed.Add(new(
                model,
                placement,
                index,
                _modelVisibility.GetValueOrDefault(model, true),
                _modelRenderModes.GetValueOrDefault(model)));
            models.RemoveAt(index);
            Scene.Models.Remove(model);
            _modelVisibility.Remove(model);
            _modelRenderModes.Remove(model);
            _placementByModel.Remove(model);
        }
        return removed;
    }

    private void ApplyModelVisibility(SceneLayer layer, Model3D model)
    {
        var categoryVisible = true;
        if (layer == SceneLayer.VisualModels)
        {
            categoryVisible = _placementByModel.ContainsKey(model)
                ? _placementsVisible
                : _stageModelsVisible;
        }

        model.Visible = _layerVisibility[layer] &&
            _modelVisibility.GetValueOrDefault(model, true) &&
            categoryVisible;
    }

    private void ApplyModelRenderMode(SceneLayer layer, Model3D model)
    {
        model.RenderModeOverride = _layerRenderModes[layer] ??
            _modelRenderModes.GetValueOrDefault(model);
    }

    private void FocusCameraOnMdn(Mdn mdn)
    {
        var bounds = mdn.Bounds;
        if (bounds is null)
        {
            return;
        }

        var min = new Vector3(bounds.MinX, bounds.MinY, bounds.MinZ);
        var max = new Vector3(bounds.MaxX, bounds.MaxY, bounds.MaxZ);
        var center = (min + max) * 0.5f;
        var size = max - min;
        var radius = Math.Max(size.X, Math.Max(size.Y, size.Z)) * 0.5f;
        if (radius <= 0.001f)
        {
            radius = 1.0f;
        }

        ViewportControl.FocusOnBounds(center, radius, 1.5f);
    }
}
