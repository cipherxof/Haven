using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using HavenStudio.Editors;

namespace HavenStudio.Windows;

/// <summary>Lists about the open map that stay beside it.</summary>
public partial class MainWindow
{
    private const double ListMargin = 12;

    private MapCheckWindow? _mapCheckWindow;
    private MapChangesWindow? _mapChangesWindow;

    private async void OnCheckMap(object? sender, RoutedEventArgs e)
    {
        if (_mapCheckWindow == null)
        {
            _mapCheckWindow = new MapCheckWindow();
            ShowList(_mapCheckWindow, new MapCheckViewModel(_viewModel), () => _mapCheckWindow = null);
        }
        _mapCheckWindow.Activate();
        await ((MapCheckViewModel)_mapCheckWindow.DataContext!).RunAsync();
    }

    private async void OnShowChanges(object? sender, RoutedEventArgs e)
    {
        if (_mapChangesWindow == null)
        {
            _mapChangesWindow = new MapChangesWindow();
            ShowList(_mapChangesWindow, new MapChangesViewModel(_viewModel), () => _mapChangesWindow = null);
        }
        _mapChangesWindow.Activate();
        await ((MapChangesViewModel)_mapChangesWindow.DataContext!).CompareAsync();
    }

    private void ShowList(Window window, IDisposable list, Action closed)
    {
        window.DataContext = list;
        // What a click leads to appears in the middle of the map, so the list starts at its edge.
        window.Position = this.PointToScreen(new Point(ListMargin, TitleBar.Bounds.Height + ListMargin));
        window.Closed += (_, _) =>
        {
            list.Dispose();
            closed();
        };
        window.Show(this);
    }
}
