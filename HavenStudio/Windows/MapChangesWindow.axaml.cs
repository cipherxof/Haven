using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using HavenStudio.Editors;
using HavenStudio.Editors.MapChanges;

namespace HavenStudio.Windows;

/// <summary>Lists what is different from the original stage. It stays beside the map.</summary>
public partial class MapChangesWindow : Window
{
    public MapChangesWindow()
    {
        InitializeComponent();
    }

    private MapChangesViewModel? Changes => DataContext as MapChangesViewModel;

    private async void OnCompareAgain(object? sender, RoutedEventArgs e)
    {
        if (Changes is { } changes)
        {
            await changes.CompareAsync();
        }
    }

    private async void OnUseOriginals(object? sender, RoutedEventArgs e)
    {
        if (Changes is { } changes)
        {
            await changes.CompareWithAsync(null);
        }
    }

    private async void OnChooseFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose another copy of the stage",
            AllowMultiple = false
        });
        if (Changes is { } changes && folders.FirstOrDefault()?.Path.LocalPath is { } folder)
        {
            await changes.CompareWithAsync(folder);
        }
    }

    private void OnShow(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MapChange change })
        {
            Changes?.Show(change);
        }
    }

    private void OnTakeBack(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MapChange change })
        {
            Changes?.TakeBack(change);
        }
    }
}
