using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>The cameras of the map that spectators can switch to.</summary>
public sealed partial class MapEditorViewModel
{
    private readonly List<CameraEntity> _cameras = [];
    private CameraEntity? _viewedCamera;
    private bool _hasCameraList;
    private bool _wereCamerasVisible;

    public bool CamerasVisible
    {
        get => _sceneHost.IsLayerVisible(SceneLayer.Cameras);
        set => SetLayerVisible(SceneLayer.Cameras, value);
    }

    /// <summary>The camera that the viewport looks through.</summary>
    public CameraEntity? ViewedCamera => _viewedCamera;
    public bool IsCameraView => _viewedCamera != null;
    public string ViewedCameraText => _viewedCamera is { } camera
        ? $"{camera.DisplayName} of {_cameras.Count}"
        : string.Empty;

    public bool CanAddCamera => _hasCameraList && _cameras.Count < StageCameraList.Most;
    public string AddCameraToolTip => !_hasCameraList
        ? "The script of this stage has no list of cameras"
        : _cameras.Count >= StageCameraList.Most
            ? $"The game uses no more than {StageCameraList.Most} cameras"
            : "Add a spectator camera with the view that you have now";

    /// <summary>Shows what a camera sees. The view can be changed and then given to the camera.</summary>
    public void LookThrough(CameraEntity camera)
    {
        CancelManipulation();
        var isFirst = _viewedCamera == null;
        _viewedCamera = camera;
        if (!ReferenceEquals(_selectedEntity, camera))
        {
            SelectCamera(camera);
        }
        if (isFirst)
        {
            // The markers would stand in the picture.
            _wereCamerasVisible = CamerasVisible;
            CamerasVisible = false;
        }
        _sceneHost.ShowCamera(camera.Camera);
        NotifyCameraView();
    }

    /// <summary>Goes to another camera in the order in which the game does.</summary>
    /// <param name="step">1 for the next, -1 for the one before.</param>
    public void StepCamera(int step)
    {
        if (_viewedCamera is { } camera)
        {
            LookThrough(_cameras[(camera.Index + step + _cameras.Count) % _cameras.Count]);
        }
    }

    /// <summary>Gives a camera the view that the viewport has now. Its zoom stays.</summary>
    public void SetToCurrentView(CameraEntity camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        CancelManipulation();
        var (position, direction) = _sceneHost.CurrentView;
        ChangeCamera(
            camera, $"move {camera.DisplayName.ToLowerInvariant()}", camera.Camera.LookAlong(position, direction));
    }

    /// <summary>Gives the camera that the viewport looks through the view that was found from there.</summary>
    public void KeepCameraView()
    {
        if (_viewedCamera is { } camera)
        {
            SetToCurrentView(camera);
        }
    }

    public void CloseCameraView()
    {
        if (_viewedCamera == null)
        {
            return;
        }
        _viewedCamera = null;
        CamerasVisible = _wereCamerasVisible;
        _sceneHost.CloseCamera();
        NotifyCameraView();
    }

    /// <summary>Adds a camera with the current view and looks through it.</summary>
    public void AddCamera()
    {
        if (!CanAddCamera)
        {
            return;
        }
        var (position, direction) = _sceneHost.CurrentView;
        var zoom = _viewedCamera?.Camera.Zoom ?? StageCamera.DefaultZoom;
        var camera = new StageCamera(default, default, zoom).LookAlong(position, direction);
        if (ChangeCameras("add camera", [.. _cameras.Select(entity => entity.Camera), camera]))
        {
            LookThrough(_cameras[^1]);
            ShowNewCamera();
        }
    }

    /// <summary>A new camera would be lost while they are hidden. In the view of a camera, they are shown afterwards.</summary>
    private void ShowNewCamera()
    {
        if (IsCameraView)
        {
            _wereCamerasVisible = true;
        }
        else
        {
            CamerasVisible = true;
        }
    }

    private void DeleteCamera(CameraEntity camera)
    {
        if (_cameras.Count == 1)
        {
            // Every map has one, and what the game does without any is not known.
            SetManipulationStatus("A map needs at least one camera.");
            return;
        }
        CloseCameraView();
        SetSelectedEntity(null, null);
        ChangeCameras(
            $"delete {camera.DisplayName.ToLowerInvariant()}",
            _cameras.Where(other => other != camera).Select(other => other.Camera).ToArray());
    }

    private void ChangeCamera(CameraEntity camera, string description, StageCamera value)
    {
        if (value == camera.Camera)
        {
            // A drag may have moved the marker a little.
            camera.Show(value);
            return;
        }
        ChangeCameras(description, _cameras.Select(other => other == camera ? value : other.Camera).ToArray());
    }

    private bool ChangeCameras(string description, IReadOnlyList<StageCamera> cameras)
    {
        try
        {
            var (before, after) = _gcxEditor.UpdateCameras(cameras);
            _history.RecordApplied(
                description, () => ReturnToScript(after, before), () => ReturnToScript(before, after));
            SetManipulationStatus(string.Empty);
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            // Puts the markers back to where the script has them.
            RefreshCameras();
            SetManipulationStatus(exception.Message);
            return false;
        }
    }

    private void SelectCamera(CameraEntity camera)
    {
        _collisionEditor.ClearSelection();
        SetSelectedEntity(camera, camera);
        if (_viewedCamera != null && _viewedCamera != camera)
        {
            LookThrough(camera);
        }
    }

    private void MarkSelectedCamera()
    {
        foreach (var camera in _cameras.Where(camera => camera.Marker.IsSelected != (camera == _selectedEntity)))
        {
            camera.Marker.IsSelected = !camera.Marker.IsSelected;
            _sceneHost.ViewportControl.RequestNextFrameRendering();
        }
    }

    /// <summary>
    /// Brings the list in line with the script. A camera is known by its place, so the selection stays while it is edited.
    /// </summary>
    private void RefreshCameras()
    {
        var list = StageCameraList.Find(_gcxEditor.StageScript);
        var cameras = list?.Cameras ?? [];
        _hasCameraList = list != null;
        var viewed = _viewedCamera?.Camera;
        var isSameLength = cameras.Count == _cameras.Count;
        if (_cameras.Count > cameras.Count)
        {
            if (_viewedCamera?.Index >= cameras.Count)
            {
                CloseCameraView();
            }
            if (_selectedEntity is CameraEntity selected && selected.Index >= cameras.Count)
            {
                SetSelectedEntity(null, null);
            }
            _cameras.RemoveRange(cameras.Count, _cameras.Count - cameras.Count);
        }
        for (var index = 0; index < cameras.Count; index++)
        {
            if (index < _cameras.Count)
            {
                _cameras[index].Show(cameras[index]);
            }
            else
            {
                _cameras.Add(new CameraEntity(
                    index,
                    cameras[index],
                    new CameraMarker(_sceneHost.Scene.Camera, cameras[index]) { Name = $"Camera {index + 1}" },
                    ChangeCamera));
            }
        }
        if (!isSameLength)
        {
            _camerasGroup.Count = _cameras.Count;
            ReplaceChildren(_camerasGroup, _cameras);
            _sceneHost.ReplaceLayer(SceneLayer.Cameras, _cameras.Select(camera => camera.Marker));
        }
        if (_viewedCamera is { } shown && shown.Camera != viewed)
        {
            _sceneHost.ShowCamera(shown.Camera);
        }
        _sceneHost.ViewportControl.RequestNextFrameRendering();
        NotifyCameraView();
    }

    private void NotifyCameraView()
    {
        OnPropertyChanged(nameof(ViewedCamera));
        OnPropertyChanged(nameof(IsCameraView));
        OnPropertyChanged(nameof(ViewedCameraText));
        OnPropertyChanged(nameof(CanAddCamera));
        OnPropertyChanged(nameof(AddCameraToolTip));
    }
}
