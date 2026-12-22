using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using HavenStudio.Editors;
using HavenStudio.Windows;

namespace HavenStudio.Views;

public partial class PrefabListView : UserControl
{
    public PrefabListView()
    {
        InitializeComponent();
    }

    private MainWindow? OwnerWindow => TopLevel.GetTopLevel(this) as MainWindow;
    private PrefabRow? Selected => (DataContext as PrefabListViewModel)?.Selected;

    private Task PlaceAsync() => OwnerWindow is { } window && Selected is { } row
        ? window.AddPrefabAsync(row, place: true)
        : Task.CompletedTask;

    private async void OnPlace(object? sender, RoutedEventArgs e) => await PlaceAsync();

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window && Selected is { } row)
        {
            await window.AddPrefabAsync(row, place: false);
        }
    }

    private async void OnPreview(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window && Selected is { } row)
        {
            await window.PreviewPrefabAsync(row);
        }
    }

    private async void OnOpenStage(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window && Selected is { } row)
        {
            await window.OpenStageAsync(row.Source.Stage.Folder);
        }
    }

    private async void OnCopyName(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow?.Clipboard is { } clipboard && Selected is { } row)
        {
            await clipboard.SetTextAsync(row.Title);
        }
    }

    private async void OnChooseGame(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is { } window)
        {
            await window.ChooseGameFolderAsync();
        }
    }

    private async void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
        {
            await PlaceAsync();
        }
    }

    private async void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await PlaceAsync();
        }
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && DataContext is PrefabListViewModel { Rows.Count: > 0 } prefabs)
        {
            prefabs.Selected ??= prefabs.Rows[0];
            List.ContainerFromIndex(List.SelectedIndex)?.Focus();
            e.Handled = true;
        }
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e) => e.Cancel = Selected == null;
}
