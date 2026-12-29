using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using HavenStudio.Editors;
using HavenStudio.Editors.Collision;
using HavenStudio.Editors.Lighting;
using HavenStudio.Mcp;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio;

public sealed record RecentStage(string Name, string Folder);

public sealed partial class MainWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger _log = Log.ForContext<MainWindowViewModel>();

    public SceneHost SceneHost { get; } = new();
    public Avalonia3DControl.OpenGL3DControl ViewportControl => SceneHost.ViewportControl;
    /// <summary>The files of the stage that pass <see cref="FileFilter"/>.</summary>
    public ObservableCollection<FileNode> RootItems { get; } = new();
    public GcxEditorViewModel GcxEditor { get; }
    public CollisionEditorViewModel CollisionEditor { get; }
    public CollisionReimport Reimport { get; }
    public MapEditorViewModel MapEditor { get; }
    public MinimapViewModel Minimap { get; } = new();
    public SceneTreeViewModel SceneTree { get; }
    public CommandPaletteViewModel Palette { get; }
    /// <summary>The AI agents that work in this window.</summary>
    public AgentStatus Agents { get; } = new();
    /// <summary>What the map needs of the memory of the PS3.</summary>
    public StageMemoryViewModel Memory { get; } = new();

    public GameLibrary Library { get; }
    public PrefabTrayViewModel Prefabs { get; }
    public GameBrowserViewModel GameBrowser { get; }
    public StageSelectorViewModel StageSelector { get; }

    /// <summary>Takes the light settings of another stage.</summary>
    public LookImportViewModel LookImport { get; }
    public string FileFilter
    {
        get => _fileFilter;
        set
        {
            value ??= string.Empty;
            if (_fileFilter == value)
            {
                return;
            }
            _fileFilter = value;
            OnPropertyChanged();
            ShowFiles();
        }
    }

    public bool HasNoFileMatches => _fileNodes.Count > 0 && RootItems.Count == 0;

    public IWorkspaceCatalog? Workspace => _workspaceSession.Catalog;
    public WorkspaceSnapshot? WorkspaceSnapshot => Workspace?.Snapshot ?? _workspaceSession.Snapshot;

    private const int UnsavedCheckInterval = 4;

    private EditorMode _mode = EditorMode.Scene;
    private EditorMode _lastMapMode = EditorMode.Scene;
    private bool _isInspectorVisible = !SettingsStore.Current.IsInspectorMinimized;
    private bool _isScenePanelVisible = !SettingsStore.Current.IsScenePanelMinimized;
    private bool _isOverhead;
    private bool _isPrefabTrayOpen;
    private bool _isFullscreen;
    private MinimapPlane? _minimapPlane;
    private int _statusTicks;
    private IReadOnlyList<string> _unsavedDocuments = [];
    private string _rootFolderName = string.Empty;
    private string? _rootFolderPath;
    private string _fileFilter = string.Empty;
    private IReadOnlyList<FileNode> _fileNodes = [];
    private readonly WorkspaceSession _workspaceSession = new();
    private long _workspaceLoadGeneration;
    private bool _isWorkspaceScanning;
    private int _runningLoads;
    private WorkspaceScanProgress? _workspaceScanProgress;
    private WorkspaceFile[] _minimapTextures = [];
    private DispatcherTimer? _statusTimer;
    private readonly bool _ownsLibrary;
    private bool _disposed;

    public EditorMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value)
            {
                return;
            }

            _mode = value;
            if (value == EditorMode.Scripting)
            {
                IsFullscreen = false;
            }
            else
            {
                _lastMapMode = value;
                if (MapEditor.Mode != value)
                {
                    MapEditor.Mode = value;
                    SceneTree.ShowMode(value);
                }
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedModeIndex));
            OnPropertyChanged(nameof(IsMapSelected));
            OnPropertyChanged(nameof(IsScriptingSelected));
            OnPropertyChanged(nameof(IsInspectorShown));
            OnPropertyChanged(nameof(IsInspectorMinimized));
            OnPropertyChanged(nameof(IsPrefabTrayShown));
        }
    }

    public int SelectedModeIndex
    {
        get => (int)_mode;
        set
        {
            if (Enum.IsDefined((EditorMode)value))
            {
                Mode = (EditorMode)value;
            }
        }
    }

    public bool IsMapSelected => _mode != EditorMode.Scripting;
    public bool IsScriptingSelected => _mode == EditorMode.Scripting;

    /// <summary>The strip of models belongs to the Scene mode, so opening it goes there.</summary>
    public bool IsPrefabTrayShown
    {
        get => _isPrefabTrayOpen && _mode == EditorMode.Scene && !_isFullscreen;
        set
        {
            _isPrefabTrayOpen = value;
            if (value)
            {
                IsFullscreen = false;
                Mode = EditorMode.Scene;
                RefreshPlacementTargets();
            }
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Shows only the 3D view, as large as the screen. Whatever opens a panel ends it, and nothing can be edited with
    /// the pointer, because the handles and the outline of the selection are hidden, too.
    /// </summary>
    public bool IsFullscreen
    {
        get => _isFullscreen;
        set
        {
            if (_isFullscreen == value)
            {
                return;
            }
            _isFullscreen = value;
            if (value)
            {
                ShowMap();
                MapEditor.CancelManipulation();
            }
            SceneHost.SetEditingAidsVisible(!value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsScenePanelVisible));
            OnPropertyChanged(nameof(IsScenePanelMinimized));
            OnPropertyChanged(nameof(IsInspectorVisible));
            OnPropertyChanged(nameof(IsInspectorShown));
            OnPropertyChanged(nameof(IsInspectorMinimized));
            OnPropertyChanged(nameof(IsPrefabTrayShown));
        }
    }

    public bool IsScenePanelVisible
    {
        get => _isScenePanelVisible && !_isFullscreen;
        set
        {
            _isScenePanelVisible = value;
            if (value)
            {
                IsFullscreen = false;
            }
            SettingsStore.Current.IsScenePanelMinimized = !value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsScenePanelMinimized));
        }
    }

    /// <summary>A narrow strip stays in its place to open it again.</summary>
    public bool IsScenePanelMinimized => !_isScenePanelVisible && !_isFullscreen;

    public bool IsInspectorVisible
    {
        get => _isInspectorVisible && !_isFullscreen;
        set
        {
            _isInspectorVisible = value;
            if (value)
            {
                IsFullscreen = false;
            }
            SettingsStore.Current.IsInspectorMinimized = !value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsInspectorShown));
            OnPropertyChanged(nameof(IsInspectorMinimized));
        }
    }

    public bool IsInspectorShown => IsInspectorVisible && IsMapSelected;

    /// <summary>A narrow strip stays in its place to open it again.</summary>
    public bool IsInspectorMinimized => !_isInspectorVisible && IsMapSelected && !_isFullscreen;

    public bool IsOverhead
    {
        get => _isOverhead;
        set
        {
            MapEditor.CloseCameraView();
            SceneHost.SetOverhead(value);
            RefreshOverhead();
        }
    }

    public bool IsPerspective
    {
        get => !_isOverhead;
        set => IsOverhead = !value;
    }

    public int UnsavedCount => _unsavedDocuments.Count;
    public bool HasUnsavedChanges => _unsavedDocuments.Count > 0;
    public Services.Updates.AppUpdate Update => Services.Updates.AppUpdate.Current;
    public string SaveToolTip => HasUnsavedChanges
        ? $"Save {string.Join(", ", _unsavedDocuments)} (Ctrl+S)"
        : "No unsaved changes";

    public string CameraText => BuildCameraText();
    public string RootFolderName => _rootFolderName;
    public bool HasStage => !string.IsNullOrEmpty(_rootFolderPath);
    public string StageName => string.IsNullOrEmpty(_rootFolderName) ? "Open a stage" : _rootFolderName;
    public string? RootFolderPath => _rootFolderPath;
    public bool IsWorkspaceScanning => _isWorkspaceScanning;
    /// <summary>A stage is being opened, and its files are not all there yet.</summary>
    public bool IsLoadingStage => _runningLoads > 0;
    public WorkspaceScanProgress? WorkspaceScanProgress => _workspaceScanProgress;
    /// <param name="library">A game that others use, too. The default is one of its own.</param>
    public MainWindowViewModel(GameLibrary? library = null)
    {
        // Loads the saved game choice. Until it is read, files are parsed with the wrong byte order.
        _ = SettingsStore.Current;
        _ownsLibrary = library == null;
        Library = library ?? new GameLibrary();
        GcxEditor = new GcxEditorViewModel(SceneHost);
        CollisionEditor = new CollisionEditorViewModel(SceneHost);
        Reimport = new CollisionReimport(CollisionEditor);
        MapEditor = new MapEditorViewModel(SceneHost, CollisionEditor, GcxEditor);
        SceneTree = new SceneTreeViewModel(MapEditor);
        Palette = new CommandPaletteViewModel(SceneTree, OpenMatch);
        Prefabs = new PrefabTrayViewModel(Library, new ModelThumbnails(() => Library.Index?.SharedStage, () => Workspace));
        GcxEditor.PropertyChanged += OnGcxEditorChanged;
        GameBrowser = new GameBrowserViewModel(Library);
        StageSelector = CreateStageSelector();
        LookImport = new LookImportViewModel(MapEditor, CreateStageSelector(), ReadLooksAsync);
        GcxEditor.OpenShared = token => Library.OpenSharedAsync(Extensions.EndianBinaryReader.DefaultEndianness, token);
        Library.PropertyChanged += OnLibraryChanged;
        MapEditor.FilesChanged += RefreshFileLists;
        MapEditor.FilesChanged += RefreshMinimap;
        MapEditor.FindPatternFile = () => OctocamoPatterns.FindFile(Library.Index);
        ShowLibrary();
        SettingsStore.Current.PropertyChanged += OnSettingsChanged;
        Minimap.PropertyChanged += OnMinimapChanged;
        ViewportControl.ViewChanged += ShowCameraOnMinimap;
        ConnectCamera();
        StartStatusTimer();
    }

    public IReadOnlyList<RecentStage> RecentStages => SettingsStore.Current.RecentStages
        .Where(Directory.Exists)
        .Select(folder => new RecentStage(Path.GetFileName(folder), folder))
        .ToArray();
    public bool HasRecentStages => RecentStages.Count > 0;

    private StageSelectorViewModel CreateStageSelector() => new(
        Library,
        () => SettingsStore.Current.SelectedGame,
        () => IsLoadingStage ? null : _rootFolderPath,
        GetRecentStagesOfGame);

    private async Task<LookSource> ReadLooksAsync(string folder, CancellationToken cancellationToken)
    {
        var stage = await Library.OpenAsync(
            GetStage(folder), Extensions.EndianBinaryReader.DefaultEndianness, cancellationToken);
        return await Task.Run(() => LookSource.Read(stage, cancellationToken), cancellationToken);
    }

    /// <summary>A stage of the game, or one in any other folder.</summary>
    private GameStage GetStage(string folder) =>
        Library.FindStage(folder) ?? new GameStage(Path.GetFileName(folder), folder, string.Empty);

    private static IEnumerable<string> GetRecentStagesOfGame()
    {
        var settings = SettingsStore.Current;
        return StageSelectorViewModel.WithoutOtherGames(
            settings.RecentStages,
            settings.GameDirectory,
            Enum.GetValues<GameType>().Where(game => game != settings.SelectedGame).Select(settings.GetGameDirectory));
    }

    private void OnMinimapChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MinimapViewModel.CurrentLevel))
        {
            _minimapPlane = Minimap.CurrentLevel is { } level
                ? MinimapSpawns.GetPlane(CollisionEditor.GeomFile?.GeoEffects ?? [], level.Projection)
                : null;
            ShowCameraOnMinimap();
        }
    }

    private void ShowCameraOnMinimap() => Minimap.Camera = _minimapPlane is { } plane
        ? MinimapCamera.Create(SceneHost.Scene.Camera, plane, Minimap.AspectRatio)
        : null;

    /// <summary>Lists the selected game in the background.</summary>
    public Task LoadGameAsync() =>
        Library.LoadAsync(SettingsStore.Current.GameDirectory, Extensions.EndianBinaryReader.DefaultEndianness);

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e) => ShowLibrary();

    private void ShowLibrary()
    {
        if (!Library.IsLoading)
        {
            GcxEditor.SetSharedModels(Library.Prefabs
                .Where(prefab => prefab.IsShared)
                .ToDictionary(prefab => prefab.Hash, prefab => prefab.Title));
            MapEditor.SetCollisionMeshNames(GameMesh.GetNames(Library.Prefabs));
            MapEditor.SetGameShapes(Library.Prefabs
                .Where(prefab => prefab.Shape != null)
                .ToDictionary(prefab => prefab.Hash, prefab => prefab.Shape!));
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsStore.GameDirectory))
        {
            _ = LoadGameAsync();
        }
        else if (e.PropertyName == nameof(SettingsStore.RecentStages))
        {
            OnPropertyChanged(nameof(RecentStages));
            OnPropertyChanged(nameof(HasRecentStages));
        }
    }

    /// <summary>Shows files that were added to the open stage.</summary>
    public void RefreshWorkspaceFiles()
    {
        if (Workspace is { Snapshot: { } snapshot } workspace)
        {
            GcxEditor.SetWorkspace(workspace, snapshot);
            RefreshFileLists();
        }
    }

    private void RefreshFileLists()
    {
        if (Workspace is { Snapshot: { } snapshot } workspace)
        {
            RefreshWorkspaceTree();
            ShowStagePrefabs(workspace.RootPath, snapshot);
        }
    }

    private void ShowStagePrefabs(string folder, WorkspaceSnapshot snapshot) => Prefabs.SetStage(
        GetStage(folder),
        GcxEditor.GetProjectModelPaths(),
        snapshot);

    private void OnGcxEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GcxEditorViewModel.ProcedureNames))
        {
            RefreshPlacementTargets();
        }
    }

    private void RefreshPlacementTargets()
    {
        // Finding the default script reads all scripts, so it waits until the list is visible.
        if (_isPrefabTrayOpen)
        {
            Prefabs.SetProcedures(GcxEditor.ProcedureNames, GcxEditor.DefaultPlacementProcedureName);
        }
    }

    /// <summary>Returns from Scripting to the map mode used last.</summary>
    public void ShowMap() => Mode = _lastMapMode;

    private void OpenMatch(SceneTreeMatch match)
    {
        ShowMap();
        MapEditor.SelectedOutlineItem = match.Item;
        MapEditor.FocusSelected();
    }

    public void RefreshUnsaved()
    {
        var documents = MapEditor.UnsavedDocuments;
        if (documents.SequenceEqual(_unsavedDocuments))
        {
            return;
        }
        _unsavedDocuments = documents;
        OnPropertyChanged(nameof(UnsavedCount));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(SaveToolTip));
    }

    private void RefreshOverhead()
    {
        // Turning the camera leaves the overhead view, so the switch follows the camera.
        _isOverhead = SceneHost.IsOverhead;
        OnPropertyChanged(nameof(IsOverhead));
        OnPropertyChanged(nameof(IsPerspective));
    }

    private void StartStatusTimer()
    {
        _statusTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };

        _statusTimer.Tick += OnStatusTimerTick;
        _statusTimer.Start();
    }

    private void OnStatusTimerTick(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CameraText));
        if (_isOverhead != SceneHost.IsOverhead)
        {
            RefreshOverhead();
        }
        if (++_statusTicks % UnsavedCheckInterval == 0)
        {
            RefreshUnsaved();
            ShowMemory();
        }
    }

    /// <summary>Follows the files of the stage, which also change in memory with every edit.</summary>
    private void ShowMemory()
    {
        // The limits are those of MGO2, which the native PC version plays together with.
        if (Workspace is not { } stage ||
            SettingsStore.Current.SelectedGame is not (GameType.MetalGearOnline2 or GameType.MetalGearArcade))
        {
            if (Memory.HasBars || Memory.HasProblem)
            {
                Memory.Clear();
            }
        }
        else if (!IsLoadingStage)
        {
            _ = Memory.ShowAsync(stage);
        }
    }

    private string BuildCameraText()
    {
        if (!IsMapSelected)
        {
            return string.Empty;
        }

        var pos = SceneHost.Scene.Camera.Position;
        return $"{pos.X:0.00}, {pos.Y:0.00}, {pos.Z:0.00}";
    }

    public void AddModel(string modelType)
    {
        SceneHost.AddModel(modelType);
    }

    public void ClearModels()
    {
        SceneHost.ClearModels();
    }

    public void RefreshWorkspaceTree()
    {
        var snapshot = Workspace?.Snapshot;
        if (snapshot == null)
        {
            return;
        }

        _fileNodes = BuildNodes(snapshot);
        ShowFiles();
        OnPropertyChanged(nameof(WorkspaceSnapshot));
    }

    private void ShowFiles()
    {
        RootItems.Clear();
        foreach (var node in FileNode.Filter(_fileNodes, _fileFilter))
        {
            RootItems.Add(node);
        }
        OnPropertyChanged(nameof(HasNoFileMatches));
    }

    /// <summary>
    /// Gives up what is not saved, after the user agreed. Everything else goes when the next stage is opened, but the
    /// navigation does not let another stage in while it has changes.
    /// </summary>
    public void DiscardUnsavedChanges() => MapEditor.NavigationEditor.Discard();

    public async Task LoadFromFolderAsync(string folderPath)
    {
        _runningLoads++;
        try
        {
            await LoadStageAsync(folderPath);
        }
        finally
        {
            _runningLoads--;
        }
    }

    private async Task LoadStageAsync(string folderPath)
    {
        MapEditor.BeginNavigationWorkspaceChange();
        var loadGeneration = Interlocked.Increment(ref _workspaceLoadGeneration);
        _isWorkspaceScanning = true;
        _workspaceScanProgress = null;
        OnPropertyChanged(nameof(IsWorkspaceScanning));
        OnPropertyChanged(nameof(WorkspaceScanProgress));

        var catalog = new WorkspaceCatalog(
            folderPath,
            Extensions.EndianBinaryReader.DefaultEndianness,
            () => Library.Originals);
        folderPath = catalog.RootPath;
        var progress = new Progress<WorkspaceScanProgress>(value =>
        {
            if (loadGeneration != Volatile.Read(ref _workspaceLoadGeneration))
            {
                return;
            }

            _workspaceScanProgress = value;
            OnPropertyChanged(nameof(WorkspaceScanProgress));
        });

        bool published;
        try
        {
            published = await _workspaceSession.OpenAsync(catalog, progress: progress);
        }
        finally
        {
            if (loadGeneration == Volatile.Read(ref _workspaceLoadGeneration))
            {
                _isWorkspaceScanning = false;
                OnPropertyChanged(nameof(IsWorkspaceScanning));
            }
        }

        if (!published || loadGeneration != Volatile.Read(ref _workspaceLoadGeneration))
        {
            return;
        }

        LeaveView();
        await OfferRecoveryAsync(catalog, IsCurrent);
        if (!IsCurrent())
        {
            return;
        }
        var snapshot = catalog.Snapshot!;
        _fileNodes = BuildNodes(snapshot);
        ShowFiles();

        _rootFolderName = Path.GetFileName(folderPath);
        _rootFolderPath = folderPath;
        OnPropertyChanged(nameof(RootFolderName));
        OnPropertyChanged(nameof(StageName));
        OnPropertyChanged(nameof(HasStage));

        SettingsStore.Current.AddRecentStage(folderPath);

        GcxEditor.SetWorkspace(catalog, snapshot);
        CollisionEditor.SetWorkspace(catalog);
        MapEditor.Files = catalog;
        ShowStagePrefabs(catalog.RootPath, snapshot);
        Memory.Clear();
        OnPropertyChanged(nameof(Workspace));
        OnPropertyChanged(nameof(WorkspaceSnapshot));

        // Load geom first so placed objects can resolve positions from effects
        var geomPath = snapshot.WithExtension(".geom").FirstOrDefault()?.Path;
        _log.Debug("Loading GEOM from: {GeomPath}", geomPath?.ToString() ?? "(not found)");
        await CollisionEditor.LoadFromWorkspacePathAsync(geomPath);
        _log.Debug("GEOM loaded: {HasGeom}", CollisionEditor.GeomFile != null);

        if (loadGeneration != Volatile.Read(ref _workspaceLoadGeneration))
        {
            return;
        }

        // A new GEOM moves the camera to show all of it.
        RestoreView(folderPath);
        GcxEditor.SetGeomFile(CollisionEditor.GeomFile);

        var gcxPath = _restoredScript?.Path ?? snapshot.WithExtension(".gcx").FirstOrDefault()?.Path;
        await GcxEditor.LoadFromWorkspacePathAsync(gcxPath);

        if (loadGeneration != Volatile.Read(ref _workspaceLoadGeneration))
        {
            return;
        }
        if (_restoredScript is { } script)
        {
            await RestoreScriptAsync(script, IsCurrent);
        }

        var stageStem = Path.GetFileNameWithoutExtension(geomPath?.FileName ?? gcxPath?.FileName);
        await MapEditor.DiscoverLightsAsync(catalog, stageStem);
        if (loadGeneration != Volatile.Read(ref _workspaceLoadGeneration)) return;
        await MapEditor.DiscoverNavigationAsync(catalog, stageStem, anchor: geomPath ?? gcxPath);
        if (loadGeneration != Volatile.Read(ref _workspaceLoadGeneration)) return;

        Minimap.SetLoading();
        _ = LoadMinimapAsync(catalog);

        bool IsCurrent() => !_disposed && loadGeneration == Volatile.Read(ref _workspaceLoadGeneration);
    }

    /// <summary>Reads the minimap again after an edit or undo, if the textures of the stage changed.</summary>
    private void RefreshMinimap()
    {
        if (Workspace is { } stage && !FindTextures(stage).SequenceEqual(_minimapTextures))
        {
            _ = LoadMinimapAsync(stage);
        }
    }

    private static WorkspaceFile[] FindTextures(IWorkspaceCatalog stage) => stage.Snapshot is { } snapshot
        ? [.. snapshot.Files.Where(file => TextureContainer.IsContainer(file.Extension))]
        : [];

    private async Task LoadMinimapAsync(IWorkspaceCatalog catalog)
    {
        var files = _minimapTextures = FindTextures(catalog);
        try
        {
            var textures = await Task.Run(() => MinimapService.Load(catalog));
            if (files != _minimapTextures || catalog != Workspace)
            {
                return;
            }

            if (textures.Count == 0)
            {
                Minimap.SetEmpty(isMissing: MinimapSet.IsMap(MinimapService.GetStageName(catalog)));
                return;
            }

            var levels = new List<MinimapViewModel.MinimapLevel>(textures.Count);
            foreach (var texture in textures)
            {
                levels.Add(new MinimapViewModel.MinimapLevel(
                    texture.Label,
                    CreateBitmap(texture),
                    texture.Projection));
            }

            Minimap.SetLevels(levels);
        }
        catch (Exception exception)
        {
            _log.Warning(exception, "Failed to load minimap");
            Minimap.SetEmpty();
        }
    }

    private static WriteableBitmap CreateBitmap(MinimapService.MinimapTexture texture)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(texture.Width, texture.Height),
            new Vector(96, 96),
            PixelFormat.Rgba8888,
            AlphaFormat.Unpremul);

        using (var framebuffer = bitmap.Lock())
        {
            Marshal.Copy(texture.Rgba, 0, framebuffer.Address, texture.Rgba.Length);
        }

        return bitmap;
    }

    public async Task LoadGcxFromFilePathAsync(string gcxPath)
    {
        // Ensure geom is up to date before loading GCX
        GcxEditor.SetGeomFile(CollisionEditor.GeomFile);
        await GcxEditor.LoadFromFilePathAsync(gcxPath);
    }

    public async Task LoadGcxFromWorkspacePathAsync(WorkspacePath gcxPath)
    {
        GcxEditor.SetGeomFile(CollisionEditor.GeomFile);
        await GcxEditor.LoadFromWorkspacePathAsync(gcxPath);
    }

    public async Task LoadGeomFromFilePathAsync(string geomPath)
    {
        MapEditor.BeginNavigationWorkspaceChange();
        long generation = Interlocked.Increment(ref _workspaceLoadGeneration);
        await CollisionEditor.LoadFromFilePathAsync(geomPath);
        if (generation != Volatile.Read(ref _workspaceLoadGeneration)) return;
        GcxEditor.SetGeomFile(CollisionEditor.GeomFile);
        var path = WorkspacePath.Physical(geomPath);
        var catalog = new WorkspaceCatalog(Path.GetDirectoryName(path.PhysicalPath)!, Extensions.EndianBinaryReader.DefaultEndianness);
        await catalog.ScanAsync();
        if (generation != Volatile.Read(ref _workspaceLoadGeneration)) return;
        await MapEditor.DiscoverNavigationAsync(catalog, Path.GetFileNameWithoutExtension(path.FileName), anchor: path);
    }

    public async Task LoadGeomFromWorkspacePathAsync(WorkspacePath geomPath)
    {
        MapEditor.BeginNavigationWorkspaceChange();
        long generation = Interlocked.Increment(ref _workspaceLoadGeneration);
        var workspace = Workspace;
        await CollisionEditor.LoadFromWorkspacePathAsync(geomPath);
        if (generation != Volatile.Read(ref _workspaceLoadGeneration)) return;
        GcxEditor.SetGeomFile(CollisionEditor.GeomFile);
        if (workspace != null)
            await MapEditor.DiscoverNavigationAsync(workspace, Path.GetFileNameWithoutExtension(geomPath.FileName), anchor: geomPath);
    }

    public Task LoadLightsFromWorkspacePathAsync(
        WorkspacePath path,
        IWorkspaceCatalog workspace,
        CancellationToken cancellationToken = default)
    {
        return MapEditor.LoadLightsFromWorkspacePathAsync(path, workspace, cancellationToken);
    }

    public Task LoadNavigationFromWorkspacePathAsync(
        WorkspacePath path,
        IWorkspaceCatalog workspace,
        CancellationToken cancellationToken = default)
    {
        return MapEditor.LoadNavigationFileAsync(path, workspace, cancellationToken);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static ObservableCollection<FileNode> BuildNodes(WorkspaceSnapshot snapshot)
    {
        return BuildDirectoryNodes(snapshot, string.Empty);
    }

    private static ObservableCollection<FileNode> BuildDirectoryNodes(
        WorkspaceSnapshot snapshot,
        string relativeDirectory)
    {
        var children = new ObservableCollection<FileNode>();

        var subDirectories = snapshot.Directories
            .Where(directory => RelativeParent(directory).Equals(relativeDirectory, StringComparison.OrdinalIgnoreCase))
            .OrderBy(directory => Path.GetFileName(directory), StringComparer.OrdinalIgnoreCase);
        foreach (var subDirectory in subDirectories)
        {
            var physicalPath = Path.Combine(snapshot.RootPath, subDirectory);
            children.Add(new FileNode(
                Path.GetFileName(subDirectory),
                WorkspacePath.Physical(physicalPath),
                BuildDirectoryNodes(snapshot, subDirectory),
                true));
        }

        var physicalFiles = snapshot.Files
            .Where(file => !file.IsArchiveEntry &&
                RelativeParent(file.RelativePath).Equals(relativeDirectory, StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var file in physicalFiles)
        {
            if (file.IsArchiveContainer)
            {
                var archiveChildren = new ObservableCollection<FileNode>(
                    snapshot.InArchive(file.Path.PhysicalPath)
                        .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(entry => new FileNode(
                            entry.Name,
                            entry.Path,
                            new ObservableCollection<FileNode>(),
                            false)));
                children.Add(new FileNode(file.Name, file.Path, archiveChildren, true));
                continue;
            }

            children.Add(new FileNode(
                file.Name,
                file.Path,
                new ObservableCollection<FileNode>(),
                false));
        }

        return children;
    }

    private static string RelativeParent(string relativePath)
    {
        return Path.GetDirectoryName(relativePath) ?? string.Empty;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_statusTimer != null)
        {
            _statusTimer.Stop();
            _statusTimer.Tick -= OnStatusTimerTick;
            _statusTimer = null;
        }

        StopRecovery();
        ViewportControl.ViewChanged -= ShowCameraOnMinimap;
        DisconnectCamera();
        SettingsStore.Current.PropertyChanged -= OnSettingsChanged;
        GcxEditor.PropertyChanged -= OnGcxEditorChanged;
        Library.PropertyChanged -= OnLibraryChanged;
        MapEditor.FilesChanged -= RefreshFileLists;
        MapEditor.FilesChanged -= RefreshMinimap;
        Prefabs.Dispose();
        GameBrowser.Dispose();
        StageSelector.Dispose();
        LookImport.Dispose();
        Memory.Dispose();
        if (_ownsLibrary)
        {
            Library.Dispose();
        }
        SceneTree.Dispose();
        Reimport.Dispose();
        GcxEditor.Dispose();
        MapEditor.Dispose();
        Minimap.Dispose();
        _workspaceSession.Dispose();
    }
}
