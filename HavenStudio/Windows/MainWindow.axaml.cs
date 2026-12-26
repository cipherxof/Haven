using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Avalonia.Input;
using AvaloniaHex;
using AvaloniaHex.Rendering;
using Avalonia.Media;
using System.ComponentModel;
using Avalonia;
using Avalonia.Threading;
using AvaloniaHex.Editing;
using HavenStudio.Utils;
using HavenStudio.Editors;
using HavenStudio.Rendering;
using HavenStudio;
using HavenStudio.Navigation;
using HavenStudio.Services;
using HavenStudio.Services.FileExplorer;
using HavenStudio.Services.FileOpening;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;
using HavenStudio.Views;
using Serilog;
using Avalonia.Layout;
using System.Threading;

namespace HavenStudio.Windows;

public partial class MainWindow : Window
{
    /// <summary>A pointer that moves less than this has not been dragged.</summary>
    private const double ClickDistance = 4;

    private static readonly ILogger _log = Log.ForContext<MainWindow>();

    private readonly MainWindowViewModel _viewModel;
    private readonly FileOpenCoordinator _fileOpenCoordinator;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly FileExplorerView? _fileExplorerView;
    private readonly GcxEditorView? _gcxEditorView;
    private Point? _lastViewportPointerPosition;
    private bool _frameOnRelease;
    private readonly SelectionMenu _selectionMenu = new();
    /// <summary>Where the right button went down, until the pointer moves too far for a click.</summary>
    private (Point Point, OpenTK.Mathematics.Matrix4 View)? _rightPress;
    private readonly HashSet<DispatcherTimer> _transientTimers = [];
    private bool _isClosed;

    public MainWindow()
    {
        InitializeComponent();
        using var iconStream = AssetLoader.Open(new Uri("avares://HavenStudio/Assets/icon.png"));
        Icon = new WindowIcon(iconStream);
        _viewModel = new MainWindowViewModel();
        _viewModel.StartRecovery((work, changed) => MessageDialog.AskToRestoreAsync(this, work, changed));
        _fileOpenCoordinator = new FileOpenCoordinator(new MainWindowFileOpenActions(this, _viewModel));
        DataContext = _viewModel;
        _fileExplorerView = ScenePanelView.FileExplorer;
        _gcxEditorView = GcxEditorView;
        var operations = new FileExplorerOperations(
            this,
            _viewModel,
            _fileOpenCoordinator,
            _lifetimeCancellation.Token);
        _fileExplorerView?.InitializeOperations(operations);
        MapEditorView.InitializeOperations(operations);
        MapEditorView.MinimapCard.OpenRequested += OpenMinimapWindow;
        MapEditorView.MinimapCard.GenerateRequested += OpenMinimapGenerator;
        StageSelector.Owner = this;
        ConfigureWindowChrome();
        WindowPlacer.Restore(this, SettingsStore.Current.Window);
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        BuildBookmarkMenus();
        _viewModel.Palette.SetCommands(BuildPaletteCommands());
        _viewModel.Reimport.PropertyChanged += OnReimportChanged;
        _viewModel.SceneHost.ViewportControl.IsHitTestVisible = true;
        _viewModel.SceneHost.ViewportControl.Focusable = true;
        ConfigureHexEditor();
        UpdateViewportHotkeys();
        NameLists.Load(GclLanguageStore.Current, "./dictionary.txt", "./dictionary-aliases.txt", "./commands.txt");
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Library.PropertyChanged += OnLibraryChanged;
        HookViewportEvents();
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    private void ConfigureHexEditor()
    {
        var hexEditor = _gcxEditorView?.HexEditor;
        if (hexEditor?.HexView != null)
        {
            hexEditor.HexView.BytesPerLine = 16;
            hexEditor.IsHeaderVisible = true;
            hexEditor.HexView.IsHeaderVisible = true;
            hexEditor.FontFamily = new FontFamily("DejaVu Sans Mono, Consolas, monospace");
            hexEditor.FontSize = 16;
            hexEditor.HexView.FontFamily = hexEditor.FontFamily;
            hexEditor.HexView.FontSize = hexEditor.FontSize;
            hexEditor.ColumnPadding = 12;
            hexEditor.Caret.Mode = EditingMode.Overwrite;
        }
    }

    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsFullscreen))
        {
            UpdateFullscreen();
        }
        if (e.PropertyName != nameof(MainWindowViewModel.Mode))
        {
            return;
        }
        UpdateViewportHotkeys();
        if (_viewModel.IsMapSelected)
        {
            // The map shows script edits as soon as they compile. Otherwise the script stays marked as unsaved.
            await RunGcxOperationAsync(async token =>
            {
                await _viewModel.GcxEditor.CommitHexAsync(token);
                await _viewModel.GcxEditor.Text.ApplyAsync(token);
            });
        }
    }

    private void UpdateViewportHotkeys()
    {
        _viewModel.SceneHost.ViewportControl.AllowHotkeys = _viewModel.IsMapSelected;

        if (_viewModel.IsMapSelected)
        {
            _viewModel.SceneHost.ViewportControl.Focus();
        }
    }

    private async void OnOpenFolder(object? sender, RoutedEventArgs e) => await OpenFolderAsync();

    internal async Task OpenFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Stage Folder",
            AllowMultiple = false
        });

        var folder = folders.FirstOrDefault();
        if (folder is null)
        {
            return;
        }

        var path = folder.Path.LocalPath;
        if (!Directory.Exists(path))
        {
            return;
        }

        await OpenStageAsync(path);
    }

    private async void OnOpenFile(object? sender, RoutedEventArgs e) => await OpenFileAsync();

    private async Task OpenFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            AllowMultiple = false
        });

        var file = files.FirstOrDefault();
        if (file == null)
        {
            return;
        }

        var path = file.Path.LocalPath;
        if (!File.Exists(path))
        {
            return;
        }

        await OpenPathAsync(WorkspacePath.Physical(path));
    }

    private void OnOpenPreferences(object? sender, RoutedEventArgs e) =>
        PreferencesWindow.ShowSingleton(this, _viewModel.Library);

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_viewModel.Library.IsLoading)
        {
            _viewModel.Palette.SetStages(BuildPaletteStages());
        }
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        StartAgentAccess();
        _ = _viewModel.LoadGameAsync();
        // A stage folder given on the command line, as a file manager does.
        if ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Args is [var folder, ..] &&
            Directory.Exists(folder))
        {
            await OpenStageAsync(folder);
        }
    }

    private void OpenMinimapWindow()
    {
        var level = _viewModel.Minimap.CurrentLevel;
        var geom = _viewModel.CollisionEditor.GeomFile;
        if (level is null || geom is null)
        {
            return;
        }

        var image = level.Image;
        var title = string.IsNullOrWhiteSpace(_viewModel.RootFolderName)
            ? "Minimap"
            : $"Minimap — {_viewModel.RootFolderName}";
        var root = MinimapSpawns.Build(
            geom.GeoEffects,
            image.PixelSize.Width,
            image.PixelSize.Height,
            level.Projection);
        var viewModel = new MinimapWindowViewModel(image, title, root);
        var plane = MinimapSpawns.GetPlane(geom.GeoEffects, level.Projection);
        var viewport = _viewModel.ViewportControl;
        var window = new MinimapWindow { DataContext = viewModel };
        viewport.ViewChanged += ShowCamera;
        window.Closed += (_, _) => viewport.ViewChanged -= ShowCamera;
        ShowCamera();
        window.Show(this);

        void ShowCamera() =>
            viewModel.Camera = MinimapCamera.Create(viewport.Scene.Camera, plane, viewModel.AspectRatio);
    }

    private void OnGenerateMinimap(object? sender, RoutedEventArgs e) => OpenMinimapGenerator();

    private async void OpenMinimapGenerator()
    {
        if (_viewModel.Workspace is not { } stage || _viewModel.CollisionEditor.GeomFile is not { } geometry)
        {
            MessageDialog.Info("No collision open", "The minimap is drawn from the collision, so open a stage that has some first.");
            return;
        }

        using var generator = new MinimapGeneratorViewModel(
            stage, NavigationSource.Extract(geometry), geometry.GeoEffects, ApplyAsync);
        var window = new MinimapGeneratorWindow { DataContext = generator };
        _ = generator.LoadAsync();
        await window.ShowDialog(this);

        Task ApplyAsync(IReadOnlyList<WorkspaceChange> changes) => stage == _viewModel.Workspace
            ? _viewModel.MapEditor.EditFilesAsync("generate minimap", changes)
            : throw new InvalidOperationException("Another stage was opened in the meantime.");
    }

    private async void OnEncryptDecryptFile(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select File",
            AllowMultiple = false
        });

        var file = files.FirstOrDefault();
        if (file == null)
        {
            return;
        }

        var path = file.Path.LocalPath;
        if (!File.Exists(path))
        {
            return;
        }

        var defaultKey = CryptoWindow.BuildDefaultKey(path);
        CryptoWindow.ShowWindow(this, path, defaultKey);
    }

    private async void OnEncryptDecryptFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Folder",
            AllowMultiple = false
        });

        var folder = folders.FirstOrDefault();
        if (folder == null)
        {
            return;
        }

        var path = folder.Path.LocalPath;
        if (!Directory.Exists(path))
        {
            return;
        }

        var defaultKey = CryptoWindow.BuildDefaultKey(path);
        CryptoWindow.ShowWindow(this, path, defaultKey);
    }

    private async void OnStringHashing(object? sender, RoutedEventArgs e)
    {
        var dialog = new StringHashingDialog();
        await dialog.ShowDialog(this);
    }

    internal Task UpdateGcxProcedureSizeAsync()
    {
        return RunGcxOperationAsync(token => _viewModel.GcxEditor.UpdateSelectedProcSizeAsync(token));
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_viewModel.IsMapSelected)
        {
            return;
        }

        // Letters typed into a field are text, not viewport shortcuts.
        if (e.Source is TextBox || _viewModel.Palette.IsOpen)
        {
            return;
        }

        if (e.Key == Key.H && TryChangeView(e.KeyModifiers))
        {
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift))
        {
            return;
        }

        if (e.Key == Key.V)
        {
            _viewModel.IsOverhead = !_viewModel.IsOverhead;
            e.Handled = true;
            return;
        }
        if (e is { Key: >= Key.D1 and <= Key.D9, KeyModifiers: KeyModifiers.Shift })
        {
            _viewModel.GoToBookmark(e.Key - Key.D0);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F)
        {
            _viewModel.MapEditor.FocusSelected();
            e.Handled = true;
            return;
        }
        if (_viewModel.IsFullscreen)
        {
            return;
        }
        if (e is { Key: Key.N, KeyModifiers: KeyModifiers.None })
        {
            _viewModel.MapEditor.IsSnapping = !_viewModel.MapEditor.IsSnapping;
            e.Handled = true;
            return;
        }
        if (e is { Key: Key.L, KeyModifiers: KeyModifiers.None })
        {
            _viewModel.MapEditor.ToggleLock();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.End)
        {
            if (e.KeyModifiers == KeyModifiers.Shift)
            {
                _viewModel.MapEditor.AlignToGround();
            }
            else
            {
                _viewModel.MapEditor.DropToGround();
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete)
        {
            _viewModel.MapEditor.DeleteSelected();
            e.Handled = true;
            return;
        }

        var axis = ToDragAxis(e.Key);
        if (axis != MapDragAxis.None)
        {
            _viewModel.MapEditor.SetAxisConstraint(axis, true);
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.MapEditor.CloseCameraView();
            _viewModel.MapEditor.CancelManipulation();
            _viewModel.MapEditor.CancelTool();
            _viewModel.MapEditor.ClearMultiSelection();
            if (_viewModel.MapEditor.IsCollisionMode && !_viewModel.MapEditor.IsCamoView)
            {
                _viewModel.MapEditor.ClearSelection();
            }
        }
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_viewModel.IsMapSelected)
        {
            return;
        }

        var axis = ToDragAxis(e.Key);
        if (axis != MapDragAxis.None)
        {
            _viewModel.MapEditor.SetAxisConstraint(axis, false);
        }
    }

    private static MapDragAxis ToDragAxis(Key key) => key switch
    {
        Key.X => MapDragAxis.X,
        Key.Y => MapDragAxis.Y,
        Key.Z => MapDragAxis.Z,
        _ => MapDragAxis.None
    };

    private void HookViewportEvents()
    {
        var viewport = _viewModel.SceneHost.ViewportControl;
        viewport.AddHandler(InputElement.PointerMovedEvent, OnViewportPointerMoved, RoutingStrategies.Tunnel, true);
        viewport.AddHandler(InputElement.PointerPressedEvent, OnViewportPointerPressed, RoutingStrategies.Tunnel, true);
        viewport.AddHandler(InputElement.PointerReleasedEvent, OnViewportPointerReleased, RoutingStrategies.Tunnel, true);
        viewport.AddHandler(InputElement.PointerCaptureLostEvent, OnViewportPointerCaptureLost, RoutingStrategies.Tunnel, true);
        viewport.AddHandler(InputElement.PointerExitedEvent, OnViewportPointerExited, RoutingStrategies.Direct, true);
        viewport.AddHandler(InputElement.PointerWheelChangedEvent, OnViewportWheel, RoutingStrategies.Tunnel, true);
        viewport.AddHandler(InputElement.DoubleTappedEvent, OnViewportDoubleTapped, RoutingStrategies.Bubble, true);
    }

    private void UnhookViewportEvents()
    {
        var viewport = _viewModel.SceneHost.ViewportControl;
        viewport.RemoveHandler(InputElement.PointerMovedEvent, OnViewportPointerMoved);
        viewport.RemoveHandler(InputElement.PointerPressedEvent, OnViewportPointerPressed);
        viewport.RemoveHandler(InputElement.PointerReleasedEvent, OnViewportPointerReleased);
        viewport.RemoveHandler(InputElement.PointerCaptureLostEvent, OnViewportPointerCaptureLost);
        viewport.RemoveHandler(InputElement.PointerExitedEvent, OnViewportPointerExited);
        viewport.RemoveHandler(InputElement.PointerWheelChangedEvent, OnViewportWheel);
        viewport.RemoveHandler(InputElement.DoubleTappedEvent, OnViewportDoubleTapped);
    }

    /// <summary>What the pointer would select or move is not marked in full screen, so there it only moves the camera.</summary>
    private bool CanUsePointer => _viewModel is { IsMapSelected: true, IsFullscreen: false };

    private void OnViewportPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!CanUsePointer)
        {
            return;
        }

        var viewport = _viewModel.SceneHost.ViewportControl;
        var point = e.GetPosition(viewport);
        _lastViewportPointerPosition = point;
        if (_rightPress is { } press && !IsClick(press.Point, point))
        {
            _rightPress = null;
        }
        _viewModel.MapEditor.PointerMoved(
            point,
            viewport,
            e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            e.KeyModifiers.HasFlag(CommandKey));
        var buttons = e.GetCurrentPoint(viewport).Properties;
        _viewModel.MapEditor.HoverCollision(
            point,
            viewport,
            buttons.IsLeftButtonPressed || buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed,
            e.KeyModifiers.HasFlag(KeyModifiers.Alt));
    }

    internal bool TryChangeView(KeyModifiers modifiers) => _viewModel.MapEditor.IsCollisionMode
        ? TryChangeCollisionView(modifiers)
        : TryChangeObjectView(modifiers);

    /// <summary>H hides the selected collision, Shift+H shows only it and Alt+H shows everything.</summary>
    private bool TryChangeCollisionView(KeyModifiers modifiers)
    {
        switch (modifiers)
        {
            case KeyModifiers.None:
                _viewModel.CollisionEditor.HideSelected();
                return true;
            case KeyModifiers.Shift:
                _viewModel.CollisionEditor.IsolateSelected();
                return true;
            case KeyModifiers.Alt:
                _viewModel.CollisionEditor.ShowAll();
                return true;
            default:
                return false;
        }
    }

    /// <summary>The same keys for objects and effects.</summary>
    private bool TryChangeObjectView(KeyModifiers modifiers)
    {
        Action? change = modifiers switch
        {
            KeyModifiers.None => _viewModel.MapEditor.HideSelected,
            KeyModifiers.Shift => _viewModel.MapEditor.IsolateSelected,
            KeyModifiers.Alt => _viewModel.MapEditor.ShowAllObjects,
            _ => null
        };
        change?.Invoke();
        return change != null;
    }

    private void OnViewportPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!CanUsePointer)
        {
            return;
        }

        var viewport = _viewModel.SceneHost.ViewportControl;
        var buttons = e.GetCurrentPoint(viewport).Properties;
        _rightPress = buttons is { IsRightButtonPressed: true, IsLeftButtonPressed: false }
            ? (e.GetPosition(viewport), viewport.Scene.Camera.GetViewMatrix())
            : null;
        if (!buttons.IsLeftButtonPressed)
        {
            return;
        }

        _lastViewportPointerPosition = e.GetPosition(viewport);
        viewport.Focus();
        e.Pointer.Capture(viewport);
        _viewModel.MapEditor.PointerPressed(
            _lastViewportPointerPosition.Value,
            viewport,
            e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            e.KeyModifiers.HasFlag(CommandKey),
            e.KeyModifiers.HasFlag(KeyModifiers.Alt));
    }

    /// <summary>The wheel belongs to the camera, also while the right button is held.</summary>
    private void OnViewportWheel(object? sender, PointerWheelEventArgs e) => _rightPress = null;

    private static bool IsClick(Point start, Point end) => ((Vector)(end - start)).Length < ClickDistance;

    /// <summary>
    /// The right button turns the camera, and other keys fly while it is held. Only a click that did neither opens the
    /// menu.
    /// </summary>
    private void OnRightReleased(Point point)
    {
        var viewport = _viewModel.SceneHost.ViewportControl;
        if (_rightPress is { } press && IsClick(press.Point, point) &&
            press.View == viewport.Scene.Camera.GetViewMatrix())
        {
            OpenSelectionMenu(viewport, _viewModel.MapEditor.PointAt(point, viewport));
        }
        _rightPress = null;
    }

    internal void OpenSelectionMenu(Control target, bool isOnSelection) =>
        _selectionMenu.Open(this, _viewModel, target, isOnSelection);

    private void OnViewportPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (CanUsePointer && e.InitialPressMouseButton == MouseButton.Right)
        {
            OnRightReleased(e.GetPosition(_viewModel.SceneHost.ViewportControl));
        }
        if (!CanUsePointer || e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        var viewport = _viewModel.SceneHost.ViewportControl;
        var point = e.GetPosition(viewport);
        _lastViewportPointerPosition = point;
        _viewModel.MapEditor.PointerReleased(
            point,
            viewport,
            e.KeyModifiers.HasFlag(KeyModifiers.Shift),
            e.KeyModifiers.HasFlag(KeyModifiers.Alt),
            e.KeyModifiers.HasFlag(CommandKey));
        if (_frameOnRelease)
        {
            _frameOnRelease = false;
            _viewModel.MapEditor.FocusSelected();
        }
        e.Pointer.Capture(null);
    }

    private void OnViewportDoubleTapped(object? sender, TappedEventArgs e)
    {
        // This comes with the second press. Moving the camera now would put something else under the pointer before
        // the release selects it.
        _frameOnRelease = CanUsePointer;
    }

    private void OnViewportPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _lastViewportPointerPosition = null;
        _frameOnRelease = false;
        _viewModel.MapEditor.CancelManipulation();
    }

    private void OnViewportPointerExited(object? sender, PointerEventArgs e)
    {
        _lastViewportPointerPosition = null;
        _viewModel.CollisionEditor.ClearHover();
    }

    internal Task SaveGcxScriptAsync()
    {
        return RunGcxOperationAsync(token => _viewModel.GcxEditor.SaveAsync(token));
    }

    internal async Task RunGcxOperationAsync(Func<CancellationToken, Task> operation)
    {
        try
        {
            await operation(_lifetimeCancellation.Token);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _log.Error(exception, "GCX editor operation failed");
            MessageDialog.Error("GCX Editor", exception.Message);
        }
    }

    internal Task CheckGcxErrorsAsync()
    {
        var errors = _viewModel.GcxEditor.GetProcSizeErrors();
        if (errors.Count == 0)
        {
            MessageDialog.Info("Script Check", "No errors found.");
            return Task.CompletedTask;
        }

        var message = string.Join(Environment.NewLine, errors);
        MessageDialog.Warning("Script Check", message);
        return Task.CompletedTask;
    }

    internal void HandleHexEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not HexEditor hexEditor)
        {
            return;
        }

        var modifiers = e.KeyModifiers;
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            switch (e.Key)
            {
                case Key.C:
                    hexEditor.Copy();
                    e.Handled = true;
                    return;
                case Key.X:
                    hexEditor.Copy();
                    hexEditor.Delete();
                    e.Handled = true;
                    return;
                case Key.V:
                    if (modifiers.HasFlag(KeyModifiers.Shift))
                    {
                        PasteHexInsert();
                    }
                    else
                    {
                        hexEditor.Paste();
                    }
                    e.Handled = true;
                    return;
                case Key.A:
                    hexEditor.Selection?.SelectAll();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.Delete)
        {
            hexEditor.Delete();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back)
        {
            hexEditor.Backspace();
            e.Handled = true;
        }
    }

    internal void CopyHexSelection()
    {
        _gcxEditorView?.HexEditor?.Copy();
    }

    internal void PasteHexSelection(bool insert)
    {
        if (insert)
        {
            PasteHexInsert();
        }
        else
        {
            _gcxEditorView?.HexEditor?.Paste();
        }
    }

    private void PasteHexInsert()
    {
        var hexEditor = _gcxEditorView?.HexEditor;
        if (hexEditor == null)
        {
            return;
        }

        var caret = hexEditor.Caret;
        if (caret == null)
        {
            hexEditor.Paste();
            return;
        }

        var previousMode = caret.Mode;
        try
        {
            caret.Mode = EditingMode.Insert;
            hexEditor.Paste();
        }
        finally
        {
            caret.Mode = previousMode;
        }
    }

    internal void DeleteHexSelection()
    {
        _gcxEditorView?.HexEditor?.Delete();
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        CloseOpenContextMenus();
    }

    private void CloseOpenContextMenus()
    {
        _fileExplorerView?.CloseContextMenu();
        _gcxEditorView?.CloseContextMenu();
        _selectionMenu.Close();
    }

    private async Task OpenPathAsync(WorkspacePath path)
    {
        var result = await _fileOpenCoordinator.OpenAsync(
            path,
            _viewModel.Workspace,
            _lifetimeCancellation.Token);
        FileOpenResultPresenter.Present(result);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        _lifetimeCancellation.Cancel();
        StopAgentAccess();
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Library.PropertyChanged -= OnLibraryChanged;
        _viewModel.Reimport.PropertyChanged -= OnReimportChanged;
        UnhookViewportEvents();
        foreach (var timer in _transientTimers)
        {
            timer.Stop();
        }
        _transientTimers.Clear();
        _fileExplorerView?.ClearOperations();
        MapEditorView.ClearOperations();
        _lifetimeCancellation.Dispose();
        _viewModel.Dispose();
        DataContext = null;
    }

}
