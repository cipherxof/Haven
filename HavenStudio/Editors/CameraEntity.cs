using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>A camera of the map in the scene list and the inspector.</summary>
public sealed record CameraEntity : MapEntity, INotifyPropertyChanged
{
    private readonly Action<CameraEntity, string, StageCamera> _change;

    /// <param name="index">Its place in the list of the script, from 0.</param>
    /// <param name="change">Writes the camera to the script. The name of the edit is for undo.</param>
    internal CameraEntity(
        int index, StageCamera camera, CameraMarker marker, Action<CameraEntity, string, StageCamera> change)
        : base($"Camera {index + 1}")
    {
        Index = index;
        Camera = camera;
        Marker = marker;
        _change = change;
    }

    public int Index { get; }
    public StageCamera Camera { get; private set; }
    public CameraMarker Marker { get; }

    public int PositionX { get => Camera.Position.X; set => Move(new Vector3i(value, PositionY, PositionZ)); }
    public int PositionY { get => Camera.Position.Y; set => Move(new Vector3i(PositionX, value, PositionZ)); }
    public int PositionZ { get => Camera.Position.Z; set => Move(new Vector3i(PositionX, PositionY, value)); }

    public int TargetX { get => Camera.Target.X; set => Aim(new Vector3i(value, TargetY, TargetZ)); }
    public int TargetY { get => Camera.Target.Y; set => Aim(new Vector3i(TargetX, value, TargetZ)); }
    public int TargetZ { get => Camera.Target.Z; set => Aim(new Vector3i(TargetX, TargetY, value)); }

    public int Zoom
    {
        get => Camera.Zoom;
        set => Change("zoom", Camera with { Zoom = Math.Max(0, value) });
    }

    public string ZoomText => Camera.Zoom == 0
        ? "0 is the usual zoom of the game. The view here is only close to it."
        : $"The camera sees {Camera.Angle}° from left to right. A larger zoom is closer.";

    public event PropertyChangedEventHandler? PropertyChanged;

    // Several cameras can have the same numbers.
    public bool Equals(CameraEntity? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);

    internal void Show(StageCamera camera)
    {
        Camera = camera;
        Marker.Show(camera);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private void Move(Vector3i position) => Change("move", Camera.MoveTo(position));

    private void Aim(Vector3i target) => Change("turn", Camera with { Target = target });

    private void Change(string action, StageCamera camera) =>
        _change(this, $"{action} {DisplayName.ToLowerInvariant()}", camera);
}
