using System;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using HavenStudio.Windows;
using Serilog;

namespace HavenStudio.Views;

public partial class StatusBarView : UserControl
{
    private static readonly ILogger Log = Serilog.Log.ForContext<StatusBarView>();

    public StatusBarView()
    {
        InitializeComponent();
    }

    private async void OnReimport(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window)
        {
            await window.ReimportCollisionAsync();
        }
    }

    private void OnUpdateHaven(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.ShowUpdate();

    private void OnOpenMgoSite(object? sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://mgo2pc.com") { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to open SaveMGO website");
        }
    }
}
