using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using HavenStudio.Services.Updates;
using HavenStudio.Utils;

namespace HavenStudio.Windows;

/// <summary>Tells about new versions of Haven, and makes way for them.</summary>
public partial class MainWindow
{
    private UpdateWindow? _updateWindow;

    private void StartUpdates()
    {
        if (AppUpdate.InstallProblem is { } problem)
        {
            AppUpdate.InstallProblem = null;
            MessageDialog.Error("The update could not be installed", $"{problem}\n\nHaven is still the version from before.");
        }
        else if (SettingsStore.Current.LooksForUpdates && !AppUpdate.IsDevelopmentBuild)
        {
            _ = AppUpdate.Current.CheckAsync(isQuiet: true, _lifetimeCancellation.Token);
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        var update = AppUpdate.Current;
        await update.CheckAsync(isQuiet: false, _lifetimeCancellation.Token);
        if (update.IsAvailable)
        {
            ShowUpdate();
        }
        else if (update.HasStatus)
        {
            MessageDialog.Info(update.VersionText, update.Status);
        }
    }

    internal void ShowUpdate()
    {
        if (_updateWindow == null)
        {
            _updateWindow = new UpdateWindow { DataContext = AppUpdate.Current };
            _updateWindow.Closed += (_, _) => _updateWindow = null;
            _updateWindow.Show(this);
        }
        _updateWindow.Activate();
    }

    /// <summary>Closes Haven for a new version that is ready. It opens the same stage again.</summary>
    internal async Task InstallUpdateAsync()
    {
        // First of all, because nobody should give up changes for a version that does not start.
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime application ||
            !await AppUpdate.Current.StartInstallerAsync(_viewModel.RootFolderPath, _lifetimeCancellation.Token))
        {
            return;
        }
        // Another window can have something to save, too, and then Haven stays open.
        _isClosingConfirmed = await ConfirmLeavingStageAsync();
        if (!_isClosingConfirmed || !application.TryShutdown())
        {
            _isClosingConfirmed = false;
            AppUpdate.Current.StopInstaller();
        }
    }
}
