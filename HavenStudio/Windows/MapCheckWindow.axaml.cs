using Avalonia.Controls;
using Avalonia.Interactivity;
using HavenStudio.Editors;
using HavenStudio.Editors.MapCheck;

namespace HavenStudio.Windows;

/// <summary>Lists what is wrong with the open map. It stays beside the map while the user fixes things.</summary>
public partial class MapCheckWindow : Window
{
    public MapCheckWindow()
    {
        InitializeComponent();
    }

    private MapCheckViewModel? Checks => DataContext as MapCheckViewModel;

    private async void OnCheckAgain(object? sender, RoutedEventArgs e)
    {
        if (Checks is { } checks)
        {
            await checks.RunAsync();
        }
    }

    private void OnShow(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MapFinding finding })
        {
            Checks?.Show(finding);
        }
    }
}
