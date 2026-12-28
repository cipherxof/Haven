using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using HavenStudio.Editors;
using HavenStudio.Services.FileExplorer;
using HavenStudio.Utils;
using HavenStudio.Windows;

namespace HavenStudio.Views;

/// <summary>The 3D viewport and the tools that float over it.</summary>
public partial class MapEditorView : UserControl
{
    private const double Gap = 14;

    private FileExplorerOperations? _operations;

    public MapEditorView()
    {
        InitializeComponent();
        LayoutUpdated += (_, _) => AvoidOverlaps();
    }

    public MinimapView MinimapCard => Minimap;

    public void InitializeOperations(FileExplorerOperations operations) => _operations = operations;

    public void ClearOperations() => _operations = null;

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    /// <summary>In a narrow viewport, stacks the bars that would otherwise cover each other.</summary>
    private void AvoidOverlaps()
    {
        ModeBar.IsVisible = ViewModel is { } viewModel &&
            (viewModel.MapEditor.IsCollisionMode || viewModel.MapEditor.IsNavigationMode);
        PlaceOnTheRight(GameModeBar, ViewBar, LookBar);
        PlaceOnTheRight(ModeBar, ViewBar, LookBar, GameModeBar);
        var stackBottom = Dock.Bounds.Width + 2 * (Minimap.Bounds.Width + 2 * Gap) > Bounds.Width;
        SetMargin(Minimap, new Thickness(Gap, Gap, Gap, stackBottom ? Dock.Bounds.Height + 2 * Gap : Gap));

        void PlaceOnTheRight(Control bar, params Control[] others)
        {
            var place = new Rect(Bounds.Width - Gap - bar.Bounds.Width, Gap, bar.Bounds.Width, bar.Bounds.Height);
            foreach (var other in others.Where(other => other.IsVisible).Select(other => other.Bounds).OrderBy(other => other.Top))
            {
                if (place.Left < other.Right + Gap && place.Top < other.Bottom && place.Bottom > other.Top)
                {
                    place = place.WithY(other.Bottom + Gap);
                }
            }
            SetMargin(bar, new Thickness(Gap, place.Top, Gap, Gap));
        }

        static void SetMargin(Control control, Thickness margin)
        {
            if (control.Margin != margin)
            {
                control.Margin = margin;
            }
        }
    }

    private async void OnOpenStage(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window)
        {
            await window.OpenFolderAsync();
        }
    }

    private async void OnChooseGame(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window)
        {
            await window.ChooseGameFolderAsync();
        }
    }

    private async void OnNewMap(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window)
        {
            await window.CreateMapAsync();
        }
    }

    private void OnChooseStage(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowStageSelector();

    private async void OnOpenRecent(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RecentStage stage } && TopLevel.GetTopLevel(this) is MainWindow window)
        {
            await window.OpenStageAsync(stage.Folder);
        }
    }

    private void OnDismissNotice(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.DismissNotice();
    private void OnFrame(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.FocusSelected();
    private void OnAddLight(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.AddLightToSelectedGroup();
    private void OnAddLightGroup(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.AddLightGroup();
    private void OnAddCharacterLight(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.AddCharacterLight();

    private void OnAddCamera(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.AddCamera();
    private void OnPreviousCamera(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.StepCamera(-1);
    private void OnNextCamera(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.StepCamera(1);
    private void OnKeepCameraView(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.KeepCameraView();
    private void OnCloseCameraView(object? sender, RoutedEventArgs e) => ViewModel?.MapEditor.CloseCameraView();

    private void OnEditLook(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.IsInspectorVisible = true;
            viewModel.MapEditor.SelectLookSettings();
        }
    }

    private async void OnAddEffect(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || ViewModel?.MapEditor is not { } map)
        {
            return;
        }
        try
        {
            var reading = map.FindGameplayMarkersAsync();
            // Following the script takes a moment, and an empty effect does not need it.
            MenuFlyout? waiting = null;
            if (!reading.IsCompleted)
            {
                waiting = CreateEffectMenu(map, [new MenuItem { Header = "Reading the script…", IsEnabled = false }]);
                waiting.ShowAt(button);
            }
            var gameplay = await reading;
            if (waiting is { IsOpen: false })
            {
                return;
            }
            // A menu does not show items that it gets while it is open, so there is another one.
            waiting?.Hide();
            CreateEffectMenu(map, CreateModeItems(map, gameplay)).ShowAt(button);
        }
        catch (Exception exception)
        {
            MessageDialog.Error("Add Effect Error", exception.Message);
        }
    }

    private static MenuFlyout CreateEffectMenu(MapEditorViewModel map, IEnumerable<Control> items)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        menu.Items.Add(CreateEffectItem("Empty effect", map.AddEffect));
        foreach (var item in items)
        {
            menu.Items.Add(item);
        }
        return menu;
    }

    private static IEnumerable<Control> CreateModeItems(MapEditorViewModel map, IReadOnlyList<GameplayMarkers> gameplay)
    {
        if (gameplay.Count > 0)
        {
            yield return new Separator();
        }
        foreach (var mode in map.GameModes.Where(option => option.Mode != null))
        {
            var rooms = gameplay.Where(markers => markers.Mode == mode.Mode).ToLookup(markers => markers.IsSmallRoom);
            var items = CreateItems(rooms[false]);
            if (rooms[true].Any())
            {
                items.Add(new Separator());
                items.Add(new MenuItem { Header = "In small rooms", ItemsSource = CreateItems(rooms[true]) });
            }
            if (items.Count > 0)
            {
                yield return new MenuItem { Header = mode.Name, ItemsSource = items };
            }
        }

        List<Control> CreateItems(IEnumerable<GameplayMarkers> room)
        {
            var spawns = room.ToLookup(markers => markers.AreSpawns);
            var items = spawns[true].Select(CreateItem).ToList<Control>();
            if (items.Count > 0 && spawns[false].Any())
            {
                items.Add(new Separator());
            }
            items.AddRange(spawns[false].Select(CreateItem));
            return items;
        }

        MenuItem CreateItem(GameplayMarkers markers)
        {
            var count = markers.Names.Count;
            var item = CreateEffectItem(
                markers.AreSpawns ? $"{markers.Title} ({count})"
                : count > 1 ? $"{markers.Title} with {count - 1} spawns"
                : markers.Title,
                () => map.PlaceGameplayMarkers(markers, map.SpawnPosition));
            var action = markers.Missing == 0 ? "Moves what is on the map already."
                : markers.Missing == count ? "Not on the map yet."
                : $"Moves what is on the map already, and adds the {markers.Missing} that are missing.";
            ToolTip.SetTip(item, markers.OtherModes.Count == 0
                ? action
                : $"{action}\nAlso used by {string.Join(", ", markers.OtherModes)}.");
            return item;
        }
    }

    private static MenuItem CreateEffectItem(string title, Action action)
    {
        // Names have underscores, which would become access keys.
        var item = new MenuItem { Header = new TextBlock { Text = title } };
        item.Click += (_, _) =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                MessageDialog.Error("Add Effect Error", exception.Message);
            }
        };
        return item;
    }

    private async void OnGenerate(object? sender, RoutedEventArgs e)
    {
        GenerateButton.Flyout?.Hide();
        if (ViewModel is not { } viewModel)
        {
            return;
        }
        try
        {
            await viewModel.MapEditor.NavigationEditor.GenerateNavigationAsync();
        }
        catch (Exception exception)
        {
            MessageDialog.Error("Navigation Generate", exception.Message);
        }
    }

    private async void OnImportPositions(object? sender, RoutedEventArgs e) =>
        await RunOnGeomAsync((operations, geom) => operations.ImportGeomGltfPositionsAsync(geom));

    private async void OnImportMesh(object? sender, RoutedEventArgs e) =>
        await RunOnGeomAsync((operations, geom) => operations.ImportGeomGltfTopologyAsync(geom));

    private async void OnBuildFromGltf(object? sender, RoutedEventArgs e) =>
        await RunOnGeomAsync((operations, geom) => operations.BuildGeomFromGltfAsync(geom));

    private async void OnReimport(object? sender, RoutedEventArgs e) => await ReimportCollisionAsync();

    /// <summary>Imports the glTF file of the last import again.</summary>
    public Task ReimportCollisionAsync() => _operations?.ReimportGeomGltfAsync() ?? Task.CompletedTask;

    private async void OnTransportEffects(object? sender, RoutedEventArgs e) =>
        await RunOnGeomAsync((operations, geom) => operations.TransportGeomEffectsAsync(geom));

    private async void OnExportGltf(object? sender, RoutedEventArgs e) =>
        await RunOnGeomAsync((operations, geom) => operations.ExportGeomGltfAsync(geom));

    private async void OnNewGeom(object? sender, RoutedEventArgs e)
    {
        if (_operations is { } operations)
        {
            await operations.CreateGeomFromGltfAsync();
        }
    }

    /// <summary>Runs a file list operation on the GEOM that is open in the editor.</summary>
    private async Task RunOnGeomAsync(Func<FileExplorerOperations, FileNode, Task> run)
    {
        if (_operations is { } operations && ViewModel?.CollisionEditor.GeomWorkspacePath is { } path)
        {
            await run(operations, new FileNode(path.FileName, path, [], isDirectory: false));
        }
    }

    private async void OnChoosePatterns(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the list of OctoCamo patterns",
            FileTypeFilter =
            [
                new FilePickerFileType("OctoCamo patterns") { Patterns = ["*.slot"] }
            ]
        });
        if (files is [var file] && file.TryGetLocalPath() is { } path)
        {
            await viewModel.MapEditor.LoadCamoPatternsAsync(path);
            await viewModel.MapEditor.ShowCamoPatternsAsync(true);
        }
    }

    private void OnHideCollision(object? sender, RoutedEventArgs e) => ViewModel?.CollisionEditor.HideSelected();

    private void OnIsolateCollision(object? sender, RoutedEventArgs e) => ViewModel?.CollisionEditor.IsolateSelected();

    private void OnShowAllCollision(object? sender, RoutedEventArgs e) => ViewModel?.CollisionEditor.ShowAll();

    private void OnToggleKind(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CollisionLegendEntry entry })
        {
            entry.IsShown = !entry.IsShown;
        }
    }

    private void OnShowOnlyKind(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Right && sender is Control { DataContext: CollisionLegendEntry entry })
        {
            ViewModel?.CollisionEditor.ShowOnly(entry);
        }
    }

    private void OnAddObject(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.TogglePrefabs();
}
