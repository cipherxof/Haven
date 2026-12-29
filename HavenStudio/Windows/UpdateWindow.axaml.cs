using System;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using HavenStudio.Services.Updates;

namespace HavenStudio.Windows;

/// <summary>Offers a new version of Haven. Closing the window stops a download.</summary>
public partial class UpdateWindow : Window
{
    private readonly CancellationTokenSource _closed = new();

    public UpdateWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _closed.Cancel();
        _ = (DataContext as AppUpdate)?.ForgetDownloadAsync();
    }

    private async void OnUpdate(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AppUpdate update && await update.PrepareAsync(_closed.Token) && Owner is MainWindow window)
        {
            await window.InstallUpdateAsync();
        }
    }

    private async void OnShowPage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AppUpdate { Available: { } release })
        {
            await Launcher.LaunchUriAsync(release.Page);
        }
    }

    private void OnLater(object? sender, RoutedEventArgs e) => Close();
}
