using Avalonia;
using Avalonia.Interactivity;
using HavenStudio.Editors;

namespace HavenStudio.Windows;

/// <summary>Lists about the open map that stay beside it.</summary>
public partial class MainWindow
{
    private const double ListMargin = 12;

    private MapCheckWindow? _mapCheckWindow;

    private async void OnCheckMap(object? sender, RoutedEventArgs e)
    {
        if (_mapCheckWindow == null)
        {
            var checks = new MapCheckViewModel(_viewModel);
            _mapCheckWindow = new MapCheckWindow
            {
                DataContext = checks,
                // What a click leads to appears in the middle of the map, so the list starts at its edge.
                Position = this.PointToScreen(new Point(ListMargin, TitleBar.Bounds.Height + ListMargin))
            };
            _mapCheckWindow.Closed += (_, _) =>
            {
                checks.Dispose();
                _mapCheckWindow = null;
            };
            _mapCheckWindow.Show(this);
        }
        _mapCheckWindow.Activate();
        await ((MapCheckViewModel)_mapCheckWindow.DataContext!).RunAsync();
    }
}
