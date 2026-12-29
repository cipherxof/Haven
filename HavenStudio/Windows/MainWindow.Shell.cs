using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HavenStudio.Editors;
using HavenStudio.Utils;

namespace HavenStudio.Windows;

/// <summary>Window frame, menus, shortcuts and command palette.</summary>
public partial class MainWindow
{
    private const double MinimumPanelWidth = 266;
    private const double MaximumPanelWidth = 534;
    private const double DefaultPrefabTrayHeight = 232;
    private const double MinimumPrefabTrayHeight = 160;
    /// <summary>What the strip of models leaves of the 3D view.</summary>
    private const double MinimumViewHeight = 260;
    private const double MacTrafficLightWidth = 78;
    private const double SearchLabelWidth = 1690;
    private const double ModeLabelWidth = 1420;
    /// <summary>On Linux, a window is reported as maximized for a moment while it goes to the full screen.</summary>
    private static readonly TimeSpan FullscreenSettleTime = TimeSpan.FromMilliseconds(500);

    /// <summary>The size to return to from a maximized window.</summary>
    private Size _restoredSize;
    /// <summary>What to return to from the full screen.</summary>
    private WindowState _windowedState;

    private void ConfigureWindowChrome()
    {
        if (OperatingSystem.IsLinux())
        {
            // Avalonia cannot extend into the title bar on X11, so the window has no system frame.
            SystemDecorations = SystemDecorations.None;
        }
        else
        {
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = TitleBar.Height;
            if (OperatingSystem.IsMacOS())
            {
                WindowButtons.IsVisible = false;
                TitleLeft.Margin = new Thickness(MacTrafficLightWidth, 0, 0, 0);
            }
            else
            {
                ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            }
        }
        UpdateWindowState();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == OffScreenMarginProperty)
        {
            UpdateWindowState();
        }
        else if (change.Property == ClientSizeProperty && SearchLabel != null)
        {
            if (WindowState == WindowState.Normal)
            {
                _restoredSize = ClientSize;
            }
            SearchLabel.IsVisible = SearchKeys.IsVisible = ClientSize.Width >= SearchLabelWidth;
            Classes.Set("narrow", ClientSize.Width < ModeLabelWidth);
        }
    }

    private void UpdateWindowState()
    {
        if (Shell == null)
        {
            return;
        }
        var restored = WindowState == WindowState.Normal;
        MaximizeIcon.IsVisible = restored;
        RestoreIcon.IsVisible = !restored;
        WindowEdgeLayer.IsVisible = restored && OperatingSystem.IsLinux();
        // Windows places the edges of a maximized window outside the screen.
        Shell.Margin = OffScreenMargin;
        if (_viewModel.IsFullscreen)
        {
            DispatcherTimer.RunOnce(EndLeftFullscreen, FullscreenSettleTime);
        }
    }

    /// <summary>The desktop can end the full screen as well.</summary>
    private void EndLeftFullscreen()
    {
        if (WindowState is WindowState.Normal or WindowState.Maximized)
        {
            _viewModel.IsFullscreen = false;
        }
    }

    private void UpdateFullscreen()
    {
        if (_viewModel.IsFullscreen)
        {
            if (WindowState != WindowState.FullScreen)
            {
                _windowedState = WindowState;
            }
            WindowState = WindowState.FullScreen;
            _viewModel.ViewportControl.Focus();
        }
        else if (WindowState == WindowState.FullScreen)
        {
            WindowState = _windowedState;
        }
    }

    /// <summary>The key of shortcuts, which also adds to a selection.</summary>
    internal static KeyModifiers CommandKey => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !IsOnTitleBar(TitleBar, e.Source))
        {
            return;
        }
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
        }
        else
        {
            BeginMoveDrag(e);
        }
    }

    /// <summary>
    /// What is pressed in the menus arrives at the title bar as well, because they open from it. Windows would take the
    /// mouse to drag the window, and the click would never reach the menu.
    /// </summary>
    internal static bool IsOnTitleBar(Visual titleBar, object? source) =>
        source is Visual visual && (visual == titleBar || titleBar.IsVisualAncestorOf(visual));

    private void OnResizeGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { Tag: WindowEdge edge } && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginResizeDrag(edge, e);
        }
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Normal ? WindowState.Maximized : WindowState.Normal;

    private void OnMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnToggleMaximize(object? sender, RoutedEventArgs e) => ToggleMaximize();
    private void OnToggleInspector(object? sender, RoutedEventArgs e) => ToggleInspector();
    private void OnToggleScenePanel(object? sender, RoutedEventArgs e) => ToggleScenePanel();
    private void OnQuit(object? sender, RoutedEventArgs e) => Close();

    private void OnScenePanelResize(object? sender, VectorEventArgs e) =>
        ScenePanel.Width = Math.Clamp(ScenePanel.Width + e.Vector.X, MinimumPanelWidth, MaximumPanelWidth);

    private void OnInspectorResize(object? sender, VectorEventArgs e) =>
        InspectorPanel.Width = Math.Clamp(InspectorPanel.Width - e.Vector.X, MinimumPanelWidth, MaximumPanelWidth);

    private void ToggleInspector() => _viewModel.IsInspectorVisible = !_viewModel.IsInspectorVisible;

    private void ToggleScenePanel() => _viewModel.IsScenePanelVisible = !_viewModel.IsScenePanelVisible;

    /// <summary>The strip gets the height that the user chose as long as the 3D view stays usable.</summary>
    private void SetPrefabTrayHeight(double height) => PrefabTrayPanel.Height = Math.Clamp(
        height,
        MinimumPrefabTrayHeight,
        Math.Max(MinimumPrefabTrayHeight, CenterArea.Bounds.Height - MinimumViewHeight));

    private void OnPrefabTrayResize(object? sender, VectorEventArgs e) =>
        SetPrefabTrayHeight(PrefabTrayPanel.Height - e.Vector.Y);

    private void OnPrefabTrayResized(object? sender, VectorEventArgs e) =>
        SettingsStore.Current.PrefabTrayHeight = PrefabTrayPanel.Height;

    private void OnCenterAreaSizeChanged(object? sender, SizeChangedEventArgs e) =>
        SetPrefabTrayHeight(SettingsStore.Current.PrefabTrayHeight ?? DefaultPrefabTrayHeight);

    private void OnUndo(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.Undo();
    private void OnRedo(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.Redo();
    private void OnHideSelection(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.HideSelected();

    private void OnIsolateSelection(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.IsolateSelected();

    private void OnShowAllObjects(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.ShowAllObjects();

    private void OnLockSelection(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.ToggleLock();

    private void OnDropToGround(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.DropToGround();

    private void OnAlignToGround(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.AlignToGround();

    private async void OnDuplicateSelection(object? sender, RoutedEventArgs e) => await _viewModel.MapEditor.DuplicateSelectedAsync();
    private void OnDeleteSelection(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.DeleteSelected();
    private async void OnShowInScript(object? sender, RoutedEventArgs e) => await ShowSelectionInScriptAsync();
    private void OnFrameSelection(object? sender, RoutedEventArgs e) => _viewModel.MapEditor.FocusSelected();
    private void OnOpenPalette(object? sender, RoutedEventArgs e) => _viewModel.Palette.Open();
    private void OnFilterScene(object? sender, RoutedEventArgs e) => FilterScene();
    private async void OnSaveMap(object? sender, RoutedEventArgs e) => await SaveMapAsync();

    private void FilterScene()
    {
        _viewModel.IsScenePanelVisible = true;
        ScenePanelView.FocusFilter();
    }

    internal void TogglePrefabs()
    {
        if (_viewModel.IsPrefabTrayShown)
        {
            _viewModel.IsPrefabTrayShown = false;
        }
        else
        {
            ShowPrefabs();
        }
    }

    private void ShowPrefabs()
    {
        _viewModel.IsPrefabTrayShown = true;
        PrefabTray.FocusFilter();
    }

    private async Task SaveMapAsync()
    {
        // Leaving the field first applies a value that is still being typed.
        if (FocusManager?.GetFocusedElement() is TextBox)
        {
            (_viewModel.IsMapSelected ? _viewModel.SceneHost.ViewportControl : (Control)this).Focus();
            FocusManager.ClearFocus();
        }

        // Other stages can only take new models from here when the list of the game knows them.
        var hasModels = _viewModel.Workspace?.UnsavedFiles
            .Any(file => file.Extension.Equals(ModelExtension, StringComparison.OrdinalIgnoreCase)) == true;
        try
        {
            await _viewModel.MapEditor.SaveAsync();
            if (hasModels)
            {
                RefreshGame();
            }
        }
        catch (Exception exception)
        {
            MessageDialog.Error("Map Save Error", exception.Message);
        }
        _viewModel.RefreshUnsaved();
    }

    /// <summary>Handles Ctrl shortcuts before the viewport, which reads bare letters as camera movement.</summary>
    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (_viewModel.Agents.IsEditing)
        {
            e.Handled = true;
            return;
        }
        // Some window managers leave the keyboard with the main window while a dialog waits for an answer.
        if (OwnedWindows.LastOrDefault(window => window is { IsVisible: true, IsDialog: true }) is { } dialog)
        {
            dialog.Activate();
            e.Handled = true;
            return;
        }

        if (e is { Key: Key.F11, KeyModifiers: KeyModifiers.None } ||
            (e.Key == Key.Escape && _viewModel is { IsFullscreen: true, Palette.IsOpen: false }))
        {
            _viewModel.IsFullscreen = !_viewModel.IsFullscreen;
            e.Handled = true;
            return;
        }

        var command = CommandKey;
        var shift = e.KeyModifiers == (command | KeyModifiers.Shift);
        if (e.KeyModifiers != command && !shift)
        {
            return;
        }

        Func<Task>? run = (e.Key, shift) switch
        {
            (Key.K, false) => () => Run(_viewModel.Palette.Open),
            (Key.O, false) => OpenFolderAsync,
            (Key.O, true) => OpenFileAsync,
            (Key.P, false) => () => Run(TogglePrefabs),
            (Key.B, false) => () => Run(ToggleScenePanel),
            (>= Key.D1 and <= Key.D5, false) => () => Run(() => _viewModel.SelectedModeIndex = e.Key - Key.D1),
            (>= Key.D1 and <= Key.D9, true) when _viewModel.IsMapSelected => () => Run(() => _viewModel.SetBookmark(e.Key - Key.D0)),
            (Key.S, false) when _viewModel.IsScriptingSelected && _viewModel.GcxEditor.HasDocument => SaveGcxScriptAsync,
            (Key.S, false) => SaveMapAsync,
            (Key.I, false) when _viewModel.IsMapSelected => () => Run(ToggleInspector),
            (Key.F, false) when _viewModel.IsMapSelected => () => Run(FilterScene),
            (Key.D, false) when CanUseHistory(e) => () => _viewModel.MapEditor.DuplicateSelectedAsync(),
            (Key.C, false) when CanUseHistory(e) => () => Run(CopySelection),
            (Key.V, false) when CanUseHistory(e) => PasteAtPointerAsync,
            (Key.V, true) when CanUseHistory(e) => PasteInPlaceAsync,
            (Key.R, false) when _viewModel is { IsMapSelected: true, Reimport.HasSource: true } => ReimportCollisionAsync,
            // A text field keeps its own undo.
            (Key.Z, false) when CanUseHistory(e) => () => Run(_viewModel.MapEditor.Undo),
            (Key.Z, true) or (Key.Y, false) when CanUseHistory(e) => () => Run(_viewModel.MapEditor.Redo),
            _ => null
        };
        if (run == null)
        {
            return;
        }
        e.Handled = true;
        if (_viewModel.Palette.IsOpen)
        {
            _viewModel.Palette.Close();
            if (e.Key == Key.K)
            {
                return;
            }
        }
        await run();

        static Task Run(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private bool CanUseHistory(KeyEventArgs e) => _viewModel.IsMapSelected && e.Source is not TextBox;

    private IReadOnlyList<PaletteEntry> BuildPaletteCommands()
    {
        var map = _viewModel.MapEditor;
        var commands = new List<PaletteEntry>();
        foreach (var mode in Enum.GetValues<EditorMode>())
        {
            commands.Add(new($"Go to {mode}", $"Ctrl+{(int)mode + 1}", () => _viewModel.Mode = mode));
        }
        commands.AddRange(
        [
            new("New map", string.Empty, () => _ = CreateMapAsync()),
            new("Choose a stage", string.Empty, ShowStageSelector),
            new("Open stage folder", "Ctrl+O", () => _ = OpenFolderAsync()),
            new("Open file", "Ctrl+Shift+O", () => _ = OpenFileAsync()),
            new("Browse the game", string.Empty, ScenePanelView.ShowGame),
            new("Add an object", "Ctrl+P", ShowPrefabs),
            new("Import a model file", string.Empty, () => _ = ImportModelFileAsync()),
            new("Choose the game folder", string.Empty, () => _ = ChooseGameFolderAsync()),
            new("Show changes", string.Empty, () => OnShowChanges(this, new RoutedEventArgs())),
            new("Restore original files", string.Empty, () => OnRestoreOriginals(this, new RoutedEventArgs())),
            new("Save map", "Ctrl+S", () => _ = SaveMapAsync()),
            new("Export to another game", string.Empty, () => _ = ExportStageAsync()),
            new("Check the map", string.Empty, () => OnCheckMap(this, new RoutedEventArgs())),
            new("Open the map with the signs of the game", "M", OpenMinimapWindow),
            new("Frame selection", "F", map.FocusSelected),
            new("Duplicate selection", "Ctrl+D", () => _ = map.DuplicateSelectedAsync()),
            new("Copy selection", "Ctrl+C", CopySelection),
            new("Paste", "Ctrl+V", () => _ = PasteHereAsync()),
            new("Paste at the original place", "Ctrl+Shift+V", () => _ = PasteInPlaceAsync()),
            new("Hide selection", "H", map.HideSelected),
            new("Show only the selection", "Shift+H", map.IsolateSelected),
            new("Show all objects and effects", "Alt+H", map.ShowAllObjects),
            new("Lock or unlock selection", "L", map.ToggleLock),
            new("Drop to ground", "End", map.DropToGround),
            new("Align to ground", "Shift+End", map.AlignToGround),
            new("Delete selection", "Del", map.DeleteSelected),
            new("Show selection in script", string.Empty, () => _ = ShowSelectionInScriptAsync()),
            new("Toggle overhead view", "V", () => _viewModel.IsOverhead = !_viewModel.IsOverhead),
            new("Toggle full screen", "F11", () => _viewModel.IsFullscreen = !_viewModel.IsFullscreen),
            new("Shaded view", string.Empty, () => map.Shading = ViewportShading.Shaded),
            new("Wireframe view", string.Empty, () => map.Shading = ViewportShading.Wireframe),
            new("Game lighting view", string.Empty, () =>
            {
                if (map.HasLights)
                {
                    map.Shading = ViewportShading.GameLighting;
                }
            }),
            new("Toggle grid", string.Empty, () => map.GridVisible = !map.GridVisible)
        ]);
        commands.AddRange(map.InspectionViews.Select(view => new PaletteEntry(
            $"{view.Name} view", string.Empty, () => map.InspectionView = view)));
        if (_viewModel.Reimport is { HasSource: true } reimport)
        {
            commands.Add(new(reimport.Title, "Ctrl+R", () => _ = ReimportCollisionAsync()));
        }
        commands.AddRange(map.Outline.Select(group => new PaletteEntry(
            $"Show or hide {group.DisplayName.ToLowerInvariant()}",
            string.Empty,
            () => group.IsVisible = !group.IsVisible)));
        commands.AddRange(
        [
            new("Preferences", string.Empty, () => OnOpenPreferences(this, new RoutedEventArgs())),
            new("Check for updates", string.Empty, () => _ = CheckForUpdatesAsync()),
            new("Encrypt or decrypt a file", string.Empty, () => OnEncryptDecryptFile(this, new RoutedEventArgs())),
            new("Encrypt or decrypt a folder", string.Empty, () => OnEncryptDecryptFolder(this, new RoutedEventArgs())),
            new("String hashing", string.Empty, () => OnStringHashing(this, new RoutedEventArgs())),
            new("Gear editor", string.Empty, () => OnOpenGearEditor(this, new RoutedEventArgs()))
        ]);
        commands.AddRange(BuildBookmarkCommands());
        return commands;
    }
}
