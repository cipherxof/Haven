namespace HavenStudio;

/// <summary>What Haven remembers of the camera of the 3D view.</summary>
public sealed partial class MainWindowViewModel
{
    public string FlySpeedText => $"Speed {ViewportControl.FlySpeed:0.##}×";

    private void ConnectCamera()
    {
        ViewportControl.FlySpeed = SettingsStore.Current.FlySpeed;
        ViewportControl.FlySpeedChanged += OnFlySpeedChanged;
    }

    private void DisconnectCamera() => ViewportControl.FlySpeedChanged -= OnFlySpeedChanged;

    private void OnFlySpeedChanged()
    {
        SettingsStore.Current.FlySpeed = ViewportControl.FlySpeed;
        OnPropertyChanged(nameof(FlySpeedText));
    }
}
