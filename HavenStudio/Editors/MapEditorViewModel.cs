using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia3DControl;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Editors.Lighting;
using HavenStudio.Editors.Navigation;
using Avalonia.Threading;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

public abstract record MapEntity(string DisplayName);
public sealed record NavigationEntity(NavigationPrimitive Primitive, Guid DocumentId) : MapEntity("Navigation");

public sealed record NavigationZoneOption(int ZoneIndex, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ProjectModelOption(uint Hash, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record GeoReferenceOption(uint Hash, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record PlacementEntity : MapEntity, INotifyPropertyChanged
{
    private readonly Func<PlacedModelReference, Vector3, string?> _updatePosition;
    private readonly Func<PlacedModelReference, uint, string?> _updateModelHash;
    private readonly Func<PlacedModelReference, uint?, string?> _updateCollisionReference;
    private string? _modelEditStatus;
    private string? _positionEditStatus;
    private string? _collisionReferenceEditStatus;

    public PlacementEntity(
        PlacedModelReference placement,
        IReadOnlyList<Model3D> models,
        int index,
        string modelName,
        IReadOnlyList<ProjectModelOption> projectModels,
        IReadOnlyList<GeoReferenceOption> geoReferences,
        Func<PlacedModelReference, Vector3, string?> updatePosition,
        Func<PlacedModelReference, uint, string?> updateModelHash,
        Func<PlacedModelReference, uint?, string?> updateCollisionReference)
        : base($"Placement {index} — {modelName}")
    {
        Index = index;
        ModelName = modelName;
        Placement = placement;
        Models = models;
        ProjectModels = projectModels;
        GeoReferences = geoReferences;
        _updatePosition = updatePosition;
        _updateModelHash = updateModelHash;
        _updateCollisionReference = updateCollisionReference;
    }

    public int Index { get; }
    public string ModelName { get; }
    public PlacedModelReference Placement { get; }
    public IReadOnlyList<Model3D> Models { get; }
    public IReadOnlyList<ProjectModelOption> ProjectModels { get; }
    public IReadOnlyList<GeoReferenceOption> GeoReferences { get; }
    public bool CanDuplicate => Placement.Binding is { } binding &&
        (!binding.Site.IsNested ||
         binding.Site.Foreach != null && binding.ForeachRowIndex != null) &&
        (Placement.SourceEffect == null || binding.TransformSourceSite != null);
    public string DuplicateToolTip => CanDuplicate
        ? "Insert an identical placement immediately after this one in the GCX."
        : Placement.SourceEffect != null && Placement.Binding?.TransformSourceSite == null
            ? "This effect-bound placement does not have a writable GCX effect or property hash."
            : "This placement does not have a safely writable GCX command or foreach row.";
    public string ModelHashText => $"0x{Placement.ModelHash:X8}";
    public bool CanEditModelHash => Placement.Binding?.ModelSite != null;
    public string ModelEditMessage => _modelEditStatus ??
        (CanEditModelHash
            ? string.Empty
            : "This placement does not contain a direct writable model hash.");
    public bool HasModelEditMessage => !string.IsNullOrWhiteSpace(ModelEditMessage);
    public ProjectModelOption? SelectedProjectModel
    {
        get => ProjectModels.FirstOrDefault(option => option.Hash == Placement.ModelHash);
        set
        {
            if (value == null || !CanEditModelHash || value.Hash == Placement.ModelHash)
            {
                return;
            }

            _modelEditStatus = _updateModelHash(Placement, value.Hash);
            OnPropertyChanged(nameof(SelectedProjectModel));
            OnPropertyChanged(nameof(ModelHashText));
            OnPropertyChanged(nameof(ModelEditMessage));
            OnPropertyChanged(nameof(HasModelEditMessage));
        }
    }
    public string PositionText => Placement.Position is { } value
        ? $"{value.X:0.###}, {value.Y:0.###}, {value.Z:0.###}"
        : "Not specified";
    public string RotationText => Placement.Rotation is { } value
        ? $"{RadiansToDegrees(value.X):0.###}, {RadiansToDegrees(value.Y):0.###}, {RadiansToDegrees(value.Z):0.###}°"
        : "Not specified";
    public string EffectText => Placement.EffectHash is { } hash ? $"0x{hash:X8}" : "None";
    public bool CanEditPosition => Placement.Binding?.Site.Editable == true || Placement.SourceEffect != null;
    public string PositionEditMessage => _positionEditStatus ??
        (Placement.Binding?.Site.Editable == true
            ? string.Empty
            : Placement.SourceEffect != null
                ? $"Writes to GEOM effect 0x{unchecked((uint)Placement.SourceEffect.Name):X8}."
                : Placement.Binding?.Site.ReadOnlyReason ??
                    "No direct writable position or GEOM effect was found.");
    public bool HasPositionEditMessage => !string.IsNullOrWhiteSpace(PositionEditMessage);
    public bool CanEditCollisionReference => Placement.Binding?.CollisionReferenceSite != null ||
        Placement.Binding?.Site.CollisionReferenceEditable == true;
    public string CollisionReferenceText => Placement.CollisionReferenceHash is { } hash
        ? $"0x{hash:X6}"
        : "None";
    public string CollisionReferenceEditMessage => _collisionReferenceEditStatus ??
        (CanEditCollisionReference
            ? string.Empty
            : Placement.Binding == null
                ? "No GCX source command was found for this placement."
                : Placement.Binding.Site.IsNested
                    ? "This nested collision reference has no writable foreach data cell."
                    : "This placement command cannot safely update a collision reference.");
    public bool HasCollisionReferenceEditMessage =>
        !string.IsNullOrWhiteSpace(CollisionReferenceEditMessage);
    public GeoReferenceOption? SelectedGeoReference
    {
        get
        {
            var hash = Placement.CollisionReferenceHash.GetValueOrDefault();
            return GeoReferences.FirstOrDefault(option => option.Hash == hash);
        }
        set
        {
            if (value == null || !CanEditCollisionReference)
            {
                return;
            }

            var hash = value.Hash == 0 ? null : (uint?)value.Hash;
            if (Placement.CollisionReferenceHash == hash)
            {
                return;
            }

            _collisionReferenceEditStatus = _updateCollisionReference(Placement, hash);
            NotifyCollisionReferenceChanged();
        }
    }
    public float PositionX
    {
        get => Placement.Position?.X ?? 0f;
        set => SetPosition(value, PositionY, PositionZ);
    }
    public float PositionY
    {
        get => Placement.Position?.Y ?? 0f;
        set => SetPosition(PositionX, value, PositionZ);
    }
    public float PositionZ
    {
        get => Placement.Position?.Z ?? 0f;
        set => SetPosition(PositionX, PositionY, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetPosition(float x, float y, float z)
    {
        TryUpdatePosition(new Vector3(x, y, z));
    }

    public bool TryUpdatePosition(Vector3 position)
    {
        if (!CanEditPosition)
        {
            return false;
        }
        if (Placement.Position == position)
        {
            return true;
        }

        _positionEditStatus = _updatePosition(Placement, position);
        if (_positionEditStatus == null)
        {
            RefreshPositionFromSource();
            return true;
        }

        NotifyPositionChanged();
        return false;
    }

    public void RefreshPositionFromSource()
    {
        if (Placement.Position is { } position)
        {
            foreach (var model in Models)
            {
                model.Position = position;
            }
        }
        NotifyPositionChanged();
    }

    private void NotifyPositionChanged()
    {
        OnPropertyChanged(nameof(PositionX));
        OnPropertyChanged(nameof(PositionY));
        OnPropertyChanged(nameof(PositionZ));
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(PositionEditMessage));
        OnPropertyChanged(nameof(HasPositionEditMessage));
    }

    private void NotifyCollisionReferenceChanged()
    {
        OnPropertyChanged(nameof(SelectedGeoReference));
        OnPropertyChanged(nameof(CollisionReferenceText));
        OnPropertyChanged(nameof(CollisionReferenceEditMessage));
        OnPropertyChanged(nameof(HasCollisionReferenceEditMessage));
    }

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static float RadiansToDegrees(float value) => value * 180f / MathF.PI;
}

public sealed record BlockEntity(CollisionBlockViewModel Block)
    : MapEntity(Block.DisplayName);

public sealed record PrimEntity(
    CollisionPrimViewModel Prim,
    CollisionGeoPrimViewModel? GeoPrim)
    : MapEntity(GeoPrim?.DisplayName ?? Prim.DisplayName)
{
    public bool HasGeoPrim => GeoPrim != null;
}

public sealed record EffectEntity(CollisionEffectViewModel Effect)
    : MapEntity(Effect.DisplayName);

public sealed partial class MapEditorViewModel : INotifyPropertyChanged, IDisposable
{
    private sealed record ModeView(
        bool Models = false,
        bool Placements = false,
        bool Collision = false,
        bool Effects = false,
        bool Lights = false,
        bool Navigation = false,
        ViewportShading Shading = ViewportShading.Shaded);

    private readonly SceneHost _sceneHost;
    private readonly CollisionEditorViewModel _collisionEditor;
    private readonly GcxEditorViewModel _gcxEditor;
    private readonly MapOutlineGroup _placementsGroup;
    private readonly MapOutlineGroup _collisionGroup;
    private readonly MapOutlineGroup _effectsGroup;
    private readonly MapOutlineGroup _lightsGroup;
    private readonly MapOutlineGroup _navigationGroup;
    private readonly Dictionary<PlacedModelReference, PlacementEntity> _placements =
        new(ReferenceEqualityComparer.Instance);
    private readonly List<LitDocumentSession> _lightDocuments = [];
    private readonly List<LightEntity> _lightEntities = [];
    private readonly Dictionary<Model3D, LightEntity> _lightByModel = [];
    private readonly EditHistory _history = new();
    private readonly MapManipulationController _manipulationController;
    private MapEntity? _selectedEntity;
    private object? _selectedOutlineItem;
    private bool _syncingSelection;
    private Vector3? _spawnPosition;
    private string _addObjectStatus = string.Empty;
    private string _manipulationStatus = string.Empty;
    private bool _gameLightingEnabled;
    private bool _wireframeModels;
    private EditorMode _mode = EditorMode.Scene;
    private readonly Dictionary<EditorMode, ModeView> _modeViews = new()
    {
        [EditorMode.Scene] = new(Models: true, Placements: true, Effects: true),
        [EditorMode.Collision] = new(Models: true, Collision: true),
        [EditorMode.Lighting] = new(
            Models: true,
            Placements: true,
            Lights: true,
            Shading: ViewportShading.GameLighting),
        [EditorMode.Navigation] = new(Models: true, Placements: true, Navigation: true)
    };
    private MapTool _activeTool = MapTool.Select;
    private IReadOnlyList<NavigationOutlineItem> _navigationOutline = [];
    private CancellationTokenSource? _lightingBakeCancellation;
    private Task _lightingUpdateTask = Task.CompletedTask;
    private int _lightingBakeVersion;
    private bool _disposed;

    private readonly NavigationSceneController _navigation = new();
    private readonly NavigationSceneCache _navigationSceneCache = new();
    private ZonFile? _zonFile => _navigation.Zon?.Document;
    private Nv2File? _nv2File => _navigation.Nv2?.Document;
    private string? _zonFileName => _navigation.Zon?.Path.FileName;
    private string? _nv2FileName => _navigation.Nv2?.Path.FileName;
    private long _navigationBuildGeneration;
    private bool _navigationNeedsFocus;
    private Guid? _navigationZonId, _navigationNv2Id;
    private readonly Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>> _navigationPicking = [];
    private IReadOnlyList<Model3D> _navigationSelectionModels = [];
    private bool _navigationShowZon = true;
    private bool _navigationShowGroups;
    private bool _navigationShowExtents;
    public bool NavigationShowExtents { get => _navigationShowExtents; set { _navigationShowExtents = value; RebuildNavigationLayer(); OnPropertyChanged(); } }
    public bool NavigationShowZon { get => _navigationShowZon; set { _navigationShowZon = value; RebuildNavigationLayer(); OnPropertyChanged(); } }
    public bool NavigationShowGroups { get => _navigationShowGroups; set { _navigationShowGroups = value; RebuildNavigationLayer(); OnPropertyChanged(); } }
    public NavigationEditorViewModel NavigationEditor { get; }
    public bool HasUnsavedNavigation => _navigation.IsDirty;
    private readonly List<Model3D> _navigationModels = [];
    private readonly List<NavigationZoneOption> _navigationZoneOptions = [];
    private NavigationZoneOption? _selectedNavigationZone;
    private bool _navigationShowNv2 = true;

    public MapEditorViewModel(
        SceneHost sceneHost,
        CollisionEditorViewModel collisionEditor,
        GcxEditorViewModel gcxEditor)
    {
        _sceneHost = sceneHost ?? throw new ArgumentNullException(nameof(sceneHost));
        _collisionEditor = collisionEditor ?? throw new ArgumentNullException(nameof(collisionEditor));
        _gcxEditor = gcxEditor ?? throw new ArgumentNullException(nameof(gcxEditor));
        _manipulationController = new MapManipulationController(_sceneHost);
        NavigationEditor = new NavigationEditorViewModel(_navigation, _history);
        NavigationEditor.SourceFactory = () =>
            _collisionEditor.GeomFile is { } geometry && _collisionEditor.GeomWorkspace is { } workspace ?
                new NavigationEditorViewModel.NavigationGenerationSource(
                    geometry, workspace, _collisionEditor.GeomWorkspacePath ?? WorkspacePath.Physical(_collisionEditor.GeomPath))
                : null;
        _navigation.Changed += OnNavigationChanged;
        NavigationEditor.FocusRequested += FocusNavigationSelection;
        NavigationEditor.SelectionChanged += OnNavigationSelectionChanged;
        NavigationEditor.FilterChanged += RebuildNavigationLayer;
        NavigationEditor.RouteChanged += RefreshRouteOverlay;
        NavigationEditor.PropertyChanged += OnNavigationEditorPropertyChanged;
        _placementsGroup = new(OutlineLayer.Placements, "Placements",
            () => PlacementsVisible, value => PlacementsVisible = value);
        _collisionGroup = new(OutlineLayer.Collision, "Collision",
            () => CollisionVisible, value => CollisionVisible = value);
        _effectsGroup = new(OutlineLayer.Effects, "Effects",
            () => EffectsVisible, value => EffectsVisible = value);
        _lightsGroup = new(OutlineLayer.Lights, "Lights",
            () => LightsVisible, value => LightsVisible = value);
        _navigationGroup = new(OutlineLayer.Navigation, "Navigation",
            () => NavigationVisible, value => NavigationVisible = value);
        Outline =
        [
            new(OutlineLayer.StageModels, "Stage models",
                () => VisualModelsVisible, value => VisualModelsVisible = value),
            _placementsGroup,
            _collisionGroup,
            _effectsGroup,
            _lightsGroup,
            _navigationGroup
        ];
        _history.Changed += OnHistoryChanged;
        _sceneHost.LayerChanged += OnLayerChanged;
        _collisionEditor.SelectionChanged += OnCollisionSelectionChanged;
        _collisionEditor.PropertyChanged += OnCollisionEditorPropertyChanged;
        _gcxEditor.PropertyChanged += OnGcxEditorPropertyChanged;
        RefreshOutline();
    }

    public ObservableCollection<MapOutlineGroup> Outline { get; }
    public MapEntity? SelectedEntity => _selectedEntity;
    public bool HasSelection => _selectedEntity != null;

    /// <summary>What the inspector shows: the selected map object, or the navigation editor for a navigation record.</summary>
    public object? InspectorItem => _selectedEntity ??
        (NavigationEditor.Selected != null ? NavigationEditor : (object?)null);
    public bool HasInspectorItem => InspectorItem != null;

    /// <summary>Whether the selection has a place in the scene. Records that are never drawn have none.</summary>
    public bool CanFrameSelection => _selectedEntity switch
    {
        PlacementEntity placement => placement.Models.Count > 0,
        BlockEntity block => _collisionEditor.HasBlockMesh(block.Block),
        PrimEntity prim => prim.Prim.ParentBlock is { } parent && _collisionEditor.HasBlockMesh(parent),
        EffectEntity => true,
        LightEntity light => light.Models.Count > 0,
        _ => NavigationEditor.CanFocus
    };

    /// <summary>The selected block's or primitive's attribute mask as named flags.</summary>
    public CollisionAttributeFlags? SelectedAttributes { get; private set; }

    /// <summary>
    /// The mode being edited. Each mode keeps its own layer visibility and shading, so switching
    /// away and back returns to the same view.
    /// </summary>
    public EditorMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value || !_modeViews.ContainsKey(value))
            {
                return;
            }
            _modeViews[_mode] = CaptureModeView();
            _mode = value;
            ActiveTool = MapTool.Select;
            ApplyModeView(_modeViews[value]);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSceneMode));
            OnPropertyChanged(nameof(IsCollisionMode));
            OnPropertyChanged(nameof(IsLightingMode));
            OnPropertyChanged(nameof(IsNavigationMode));
            OnPropertyChanged(nameof(SceneSummary));
            OnPropertyChanged(nameof(HintText));
        }
    }
    public bool IsSceneMode => _mode == EditorMode.Scene;
    public bool IsCollisionMode => _mode == EditorMode.Collision;
    public bool IsLightingMode => _mode == EditorMode.Lighting;
    public bool IsNavigationMode => _mode == EditorMode.Navigation;

    public MapTool ActiveTool
    {
        get => _activeTool;
        set
        {
            if (_activeTool == value)
            {
                return;
            }
            _activeTool = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSelectTool));
            OnPropertyChanged(nameof(IsConnectTool));
            OnPropertyChanged(nameof(IsRouteTool));
            OnPropertyChanged(nameof(HintText));
        }
    }

    public bool IsSelectTool => _activeTool == MapTool.Select;
    public bool IsConnectTool => _activeTool == MapTool.ConnectNode;
    public bool IsRouteTool => _activeTool == MapTool.RouteTo;

    public string HintText => (_activeTool, _mode) switch
    {
        (MapTool.ConnectNode, _) =>
            $"Click a node to connect it to node {NavigationEditor.SelectedSlotText} with distance {NavigationEditor.Distance}. Esc to cancel",
        (MapTool.RouteTo, _) => $"Click a node to preview the route from node {NavigationEditor.SelectedSlotText}. Esc to cancel",
        (_, EditorMode.Collision) => "Click to select collision. Double-click to frame it",
        (_, EditorMode.Navigation) => "Click to select. Drag a movement node to move it; hold Shift for height only, or X, Y or Z to lock an axis",
        _ => "Click to select. Drag to move; hold Shift for height only, or X, Y or Z to lock an axis"
    };

    public ViewportShading Shading
    {
        get => _gameLightingEnabled ? ViewportShading.GameLighting
            : _wireframeModels ? ViewportShading.Wireframe
            : ViewportShading.Shaded;
        set
        {
            if (Shading == value)
            {
                return;
            }
            var wasWireframe = _wireframeModels;
            _wireframeModels = value == ViewportShading.Wireframe;
            if (wasWireframe != _wireframeModels)
            {
                _sceneHost.SetLayerRenderMode(
                    SceneLayer.VisualModels,
                    _wireframeModels ? Avalonia3DControl.Materials.RenderMode.Line : null);
                _collisionEditor.WireframeMode = _wireframeModels;
            }
            GameLightingEnabled = value == ViewportShading.GameLighting;
            NotifyShadingChanged();
        }
    }
    public bool IsShaded { get => Shading == ViewportShading.Shaded; set => SetShading(ViewportShading.Shaded, value); }
    public bool IsWireframe { get => Shading == ViewportShading.Wireframe; set => SetShading(ViewportShading.Wireframe, value); }
    public bool IsGameLit { get => Shading == ViewportShading.GameLighting; set => SetShading(ViewportShading.GameLighting, value); }

    public string SceneSummary => _mode == EditorMode.Navigation && HasNavigation
        ? NavigationSummary
        : $"{_collisionEditor.Blocks.Count:N0} blocks    {_effectsGroup.Count ?? 0:N0} effects    {_lightsGroup.Count ?? 0:N0} lights";

    /// <summary>The latest message worth interrupting for, shown over the viewport until dismissed.</summary>
    public string Notice => new[] { _manipulationStatus, _addObjectStatus, NavigationEditor.Status }
        .FirstOrDefault(message => !string.IsNullOrWhiteSpace(message)) ?? string.Empty;
    public bool HasNotice => Notice.Length > 0;

    public IReadOnlyList<string> UnsavedDocuments
    {
        get
        {
            var names = new List<string>();
            if (_navigation.Zon is { IsDirty: true } zon) names.Add(zon.Path.FileName);
            if (_navigation.Nv2 is { IsDirty: true } nv2) names.Add(nv2.Path.FileName);
            if (_gcxEditor is { HasDocument: true, IsDirty: true }) names.Add(_gcxEditor.GcxFileName);
            if (_collisionEditor is { HasGeomLoaded: true, IsDirty: true }) names.Add(_collisionEditor.GeomFileName);
            names.AddRange(_lightDocuments.Where(session => session.IsDirty).Select(session => session.DisplayName));
            return names;
        }
    }
    public Vector3 SpawnPosition => _spawnPosition ?? _sceneHost.Scene.Camera.Target;
    public string SpawnPositionText =>
        $"Spawn: {SpawnPosition.X:0.##}, {SpawnPosition.Y:0.##}, {SpawnPosition.Z:0.##}";
    public string AddObjectStatus => _addObjectStatus;
    public bool HasAddObjectStatus => !string.IsNullOrWhiteSpace(_addObjectStatus);
    public string ManipulationStatus => _manipulationStatus;
    public bool HasManipulationStatus => !string.IsNullOrWhiteSpace(_manipulationStatus);
    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public string UndoToolTip => _history.UndoDescription is { } description
        ? $"Undo {description} (Ctrl+Z)"
        : "Undo (Ctrl+Z)";
    public string RedoToolTip => _history.RedoDescription is { } description
        ? $"Redo {description} (Ctrl+Y)"
        : "Redo (Ctrl+Y)";
    public bool GameLightingEnabled
    {
        get => _gameLightingEnabled;
        set
        {
            if (_gameLightingEnabled == value)
            {
                return;
            }
            _gameLightingEnabled = value;
            ApplyGameLighting();
            OnPropertyChanged();
            NotifyShadingChanged();
        }
    }
    public Task LightingUpdateTask => _lightingUpdateTask;

    public object? SelectedOutlineItem
    {
        get => _selectedOutlineItem;
        set
        {
            if (ReferenceEquals(_selectedOutlineItem, value))
            {
                return;
            }
            _selectedOutlineItem = value;
            OnPropertyChanged();
            if (!_syncingSelection)
            {
                SelectOutlineItem(value);
            }
        }
    }

    public bool VisualModelsVisible
    {
        get => _sceneHost.StageModelsVisible;
        set
        {
            _sceneHost.SetStageModelsVisible(value);
            NotifyLayerVisibility(SceneLayer.VisualModels);
        }
    }

    public bool PlacementsVisible
    {
        get => _sceneHost.PlacementsVisible;
        set
        {
            _sceneHost.SetPlacementsVisible(value);
            NotifyLayerVisibility(SceneLayer.VisualModels);
        }
    }

    public bool CollisionVisible
    {
        get => _sceneHost.IsLayerVisible(SceneLayer.Collision);
        set => SetLayerVisible(SceneLayer.Collision, value);
    }

    public bool EffectsVisible
    {
        get => _sceneHost.IsLayerVisible(SceneLayer.Effects);
        set => SetLayerVisible(SceneLayer.Effects, value);
    }

    public bool GridVisible
    {
        get => _sceneHost.IsLayerVisible(SceneLayer.Grid);
        set => SetLayerVisible(SceneLayer.Grid, value);
    }

    public bool OverlayVisible
    {
        get => _sceneHost.IsLayerVisible(SceneLayer.Overlay);
        set => SetLayerVisible(SceneLayer.Overlay, value);
    }

    public bool LightsVisible
    {
        get => _sceneHost.IsLayerVisible(SceneLayer.Lights);
        set => SetLayerVisible(SceneLayer.Lights, value);
    }

    public bool NavigationVisible
    {
        get => _sceneHost.IsLayerVisible(SceneLayer.Navigation);
        set
        {
            if (value == NavigationVisible)
            {
                return;
            }

            SetNavigationVisible(value);
            if (value)
            {
                FocusNavigation();
            }
        }
    }

    public bool NavigationShowNv2
    {
        get => _navigationShowNv2;
        set
        {
            if (value == _navigationShowNv2)
            {
                return;
            }

            _navigationShowNv2 = value;
            RebuildNavigationLayer();
            OnPropertyChanged();
            OnPropertyChanged(nameof(NavigationSummary));
        }
    }

    public IReadOnlyList<NavigationZoneOption> NavigationZoneOptions => _navigationZoneOptions;

    public NavigationZoneOption? SelectedNavigationZone
    {
        get => _selectedNavigationZone;
        set
        {
            if (ReferenceEquals(value, _selectedNavigationZone))
            {
                return;
            }

            _selectedNavigationZone = value;
            RebuildNavigationLayer();
            FocusNavigation();
            OnPropertyChanged();
        }
    }

    public bool HasNavigation => _zonFile != null || _nv2File != null;

    public string NavigationSummary => BuildNavigationSummary();

    public IReadOnlyList<LitDocumentSession> LightDocuments => _lightDocuments;
    public LitDocumentSession? PrimaryLightDocument { get; private set; }
    public bool HasLights => _lightDocuments.Count > 0;
    public string LightSummary => _lightDocuments.Count == 0
        ? "No stage lights loaded"
        : $"{_lightDocuments.Count} light file(s), {_lightEntities.Count(entity => !entity.IsGlobal)} light record(s)";
    public bool CanAddLightGroup => PrimaryLightDocument != null;
    public bool CanEditSelectedLightStructure => _selectedEntity is LightEntity { IsGlobal: false };
    public string LightBoundsWarning => _selectedEntity is LightEntity { IsOutsideGroupBounds: true }
        ? "This light is outside its group AABB and will be culled by the game."
        : string.Empty;
    public bool HasLightBoundsWarning => !string.IsNullOrEmpty(LightBoundsWarning);

    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task DiscoverLightsAsync(
        IWorkspaceCatalog workspace,
        string? preferredStageStem = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var snapshot = workspace.Snapshot;
        if (snapshot == null)
        {
            ReplaceLightDocuments([]);
            return;
        }

        var normalizedStage = NormalizeStageStem(preferredStageStem);
        var paths = snapshot.WithExtension(".lt2")
            .Concat(snapshot.WithExtension(".lt3"))
            .OrderBy(file => LightDiscoveryRank(file.Name, normalizedStage))
            .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.Path)
            .ToList();

        var loaded = new List<LitDocumentSession>();
        var errors = new List<string>();
        await Task.Run(() =>
        {
            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    loaded.Add(LitDocumentSession.Load(workspace, path));
                }
                catch (Exception exception) when (exception is InvalidDataException or IOException)
                {
                    errors.Add($"{path.FileName}: {exception.Message}");
                }
            }
        }, cancellationToken);

        ReplaceLightDocuments(loaded);
        SetManipulationStatus(errors.Count == 0
            ? string.Empty
            : $"Some light files could not be loaded: {string.Join("; ", errors)}");
    }

    public async Task LoadLightsFromWorkspacePathAsync(
        WorkspacePath path,
        IWorkspaceCatalog workspace,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(workspace);
        var session = await Task.Run(() => LitDocumentSession.Load(workspace, path), cancellationToken);
        var documents = _lightDocuments
            .Where(candidate => candidate.Path != path)
            .ToList();
        documents.Insert(0, session);
        ReplaceLightDocuments(documents);
        SelectLight(_lightEntities.First(entity => ReferenceEquals(entity.Session, session)));
    }

    public Task DiscoverNavigationAsync(IWorkspaceCatalog workspace, string? preferredStageStem = null,
        CancellationToken cancellationToken = default, WorkspacePath? anchor = null) =>
        _navigation.DiscoverAsync(workspace, anchor, NormalizeStageStem(preferredStageStem), cancellationToken);

    public async Task LoadNavigationFileAsync(WorkspacePath path, IWorkspaceCatalog workspace,
        CancellationToken cancellationToken = default)
    {
        _navigationNeedsFocus = true;
        await _navigation.LoadAsync(workspace, path, cancellationToken);
        if (!_disposed) NavigationVisible = true;
    }

    public void BeginNavigationWorkspaceChange()
    {
        _navigation.Reset();
        CancelManipulation();
        _history.Clear();
    }

    private void OnNavigationChanged()
    {
        if (_disposed) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnNavigationChanged); return; }
        if (_navigationZonId != _navigation.Zon?.Id || _navigationNv2Id != _navigation.Nv2?.Id)
        {
            _navigationZonId = _navigation.Zon?.Id; _navigationNv2Id = _navigation.Nv2?.Id;
            _navigationPicking.Clear();
            _navigationModels.Clear();
            _sceneHost.ClearLayer(SceneLayer.Navigation);
        }
        RefreshNavigationZoneOptions();
        RebuildNavigationLayer();
        OnPropertyChanged(nameof(HasNavigation));
        OnPropertyChanged(nameof(HasUnsavedNavigation));
        // Many stages have no navigation files, which only matters while editing navigation.
        if (IsNavigationMode || _navigation.Candidates.Count > 0)
        {
            SetManipulationStatus(_navigation.Status);
        }
    }

    private void RefreshNavigationZoneOptions()
    {
        int? previous = _selectedNavigationZone?.ZoneIndex;
        _navigationZoneOptions.Clear();
        if (_zonFile != null)
        {
            int totalNodes = 0;
            foreach (var zone in _zonFile.Zones)
            {
                totalNodes += zone.Nodes.Count;
            }

            _navigationZoneOptions.Add(new NavigationZoneOption(-1, $"All zones ({totalNodes} nodes)"));
            for (int i = 0; i < _zonFile.Zones.Count; i++)
            {
                var zone = _zonFile.Zones[i];
                _navigationZoneOptions.Add(new NavigationZoneOption(
                    i,
                    $"0x{zone.NameHash:X8} ({zone.Nodes.Count} nodes)"));
            }
        }

        _selectedNavigationZone = _navigationZoneOptions.FirstOrDefault(o => o.ZoneIndex == previous) ?? _navigationZoneOptions.FirstOrDefault();
        OnPropertyChanged(nameof(NavigationZoneOptions));
        OnPropertyChanged(nameof(SelectedNavigationZone));
    }

    private async void RebuildNavigationLayer()
    {
        long generation = Interlocked.Increment(ref _navigationBuildGeneration);
        var zon = _zonFile;
        int? zoneIndex = _selectedNavigationZone is { ZoneIndex: >= 0 } option ? option.ZoneIndex : null;
        bool showNv2 = _navigationShowNv2;
        bool showZon = _navigationShowZon;
        bool showGroups = _navigationShowGroups;
        bool showExtents = _navigationShowExtents;
        var nv2Models = _navigation.Nv2Models;
        var nv2Picking = _navigation.Nv2Picking;
        var nv2 = _nv2File;
        var filter = NavigationEditor.Filter;
        try
        {
            var built = await Task.Run(() =>
            {
                var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
                var models = zon == null || !showZon ? new List<Model3D>() : NavigationSceneBuilder.BuildZonModels(zon, zoneIndex, picks);
                var zonDisplay = (filter with { PortalOffsets = null }).Apply(models, picks, zon, null);
                var display = new List<Model3D>(zonDisplay.Models);
                var displayPicking = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>(zonDisplay.Picking);
                if (showNv2)
                {
                    var nv2Display = _navigationSceneCache.GetNv2(nv2, nv2Models, nv2Picking, filter);
                    display.AddRange(nv2Display.Models.Where(m => (showGroups || m.Name != "Nv2GroupBoxes") &&
                        (showExtents || m.Name != "Nv2PortalExtents")));
                    foreach (var pair in nv2Display.Picking) displayPicking[pair.Key] = pair.Value;
                }
                return (Models: display, Picking: displayPicking);
            });
            if (_disposed || generation != Volatile.Read(ref _navigationBuildGeneration)) return;
            _navigationModels.Clear();
            _navigationModels.AddRange(built.Models);
            _navigationPicking.Clear();
            foreach (var pair in built.Picking) _navigationPicking[pair.Key] = pair.Value;
            _sceneHost.ReplaceLayer(SceneLayer.Navigation, _navigationModels);
            RefreshNavigationSelection();
            OnPropertyChanged(nameof(NavigationSummary));
            if (_navigationNeedsFocus && NavigationVisible)
            {
                _navigationNeedsFocus = false;
                FocusNavigation();
            }
        }
        catch (Exception e) when (e is InvalidDataException or OverflowException)
        {
            if (generation == _navigationBuildGeneration) SetManipulationStatus($"Navigation scene: {e.Message}");
        }
    }

    private void RefreshNavigationSelection()
    {
        if (_disposed) return;
        _navigationSelectionModels = NavigationEditor.Selected?.Entity switch
        {
            ZonNode node when _navigationShowZon && float.IsFinite(node.Position.X) && float.IsFinite(node.Position.Y) && float.IsFinite(node.Position.Z) =>
                [NavigationSceneBuilder.BuildSelectedNode(node)],
            Nv2Portal portal when _navigationShowNv2 && _nv2File?.SupportsPortalGeometry == true &&
                _nv2File.Bsps.Any(b => b.ChunkOffset == portal.BspChunkOffset && b.ChildType == 2) => [NavigationSceneBuilder.BuildSelectedPortals([portal])],
            Nv2Cell cell when _navigationShowNv2 && _nv2File?.SupportsPortalGeometry == true &&
                _nv2File.Bsps.Any(b => b.ChildType == 2 && b.Cells.Any(c => c.SourceOffset == cell.SourceOffset)) => [NavigationSceneBuilder.BuildSelectedPortals(cell.Portals)],
            _ => []
        };
        _sceneHost.ReplaceLayer(SceneLayer.NavigationSelection, _navigationSelectionModels);
    }

    private void FocusNavigationSelection(IReadOnlyList<Model3D> models)
    {
        FocusNavigationModels(models);
        if (NavigationEditor.Selected?.Entity is not Nv2Portal portal ||
            NavigationSceneBuilder.BoundsForModels(models) is not { } bounds ||
            _sceneHost.ViewportControl.EditorCamera is not { } camera) return;
        var normal = new Vector3(portal.Direction.X, 0, portal.Direction.Z);
        if (normal.LengthSquared < 1e-12f) return;
        normal.Normalize();
        var min = new Vector3(bounds.Min.X, bounds.Min.Y, bounds.Min.Z);
        var max = new Vector3(bounds.Max.X, bounds.Max.Y, bounds.Max.Z);
        var center = (min + max) * 0.5f;
        float radius = MathF.Max(1, (max - min).Length * 0.5f);
        var side = new Vector3(-normal.Z, 0, normal.X);
        camera.SetPosition(center + (normal + side * 0.25f + Vector3.UnitY * 0.2f) * radius * 3);
        camera.LookAt(center);
    }

    private void FocusNavigationModels(IReadOnlyList<Model3D> models)
    {
        if (NavigationSceneBuilder.BoundsForModels(models) is not { } bounds) return;
        var min = new Vector3(bounds.Min.X, bounds.Min.Y, bounds.Min.Z);
        var max = new Vector3(bounds.Max.X, bounds.Max.Y, bounds.Max.Z);
        var size = max - min;
        float radius = MathF.Max(size.X, MathF.Max(size.Y, size.Z)) * 0.5f;
        _sceneHost.ViewportControl.FocusOnBounds((min + max) * 0.5f, MathF.Max(1, radius), 1.5f);
    }

    public void FocusNavigation()
    {
        if (!_sceneHost.IsLayerVisible(SceneLayer.Navigation)) return;
        if (_zonFile != null && _selectedNavigationZone is { ZoneIndex: >= 0 } option)
        {
            FocusNavigationModels(NavigationEditorViewModel.NodeBoundsModels(_zonFile.Zones[option.ZoneIndex].Nodes));
            return;
        }
        FocusNavigationModels(_navigationModels);
    }

    private string BuildNavigationSummary()
    {
        var parts = new List<string>(2);
        if (_zonFile != null)
        {
            int nodeCount = 0;
            int linkCount = 0;
            foreach (var zone in _zonFile.Zones)
            {
                nodeCount += zone.Nodes.Count;
                foreach (var node in zone.Nodes)
                {
                    linkCount += node.LinkCount;
                }
            }

            parts.Add($"{_zonFileName}: {_zonFile.Zones.Count} zones, {nodeCount} nodes, {linkCount} links");
        }

        if (_nv2File != null)
        {
            parts.Add($"{_nv2FileName}: {_nv2File.Portals.Count()} portal records, {_nv2File.Groups.Count} groups");
        }

        return parts.Count == 0 ? "No navigation data loaded" : string.Join(" — ", parts);
    }

    public void DismissNotice()
    {
        _manipulationStatus = string.Empty;
        _addObjectStatus = string.Empty;
        NavigationEditor.ClearStatus();
        OnPropertyChanged(nameof(ManipulationStatus));
        OnPropertyChanged(nameof(HasManipulationStatus));
        OnPropertyChanged(nameof(AddObjectStatus));
        OnPropertyChanged(nameof(HasAddObjectStatus));
        NotifyNoticeChanged();
    }

    /// <summary>Changes a collision attribute mask as one undoable edit.</summary>
    public void SetCollisionAttribute(object target, ulong value)
    {
        var before = target switch
        {
            CollisionBlockViewModel block => block.Block.Attribute,
            CollisionPrimViewModel prim => prim.Prim.Attribute,
            _ => throw new ArgumentException("Collision attributes belong to a block or a primitive.", nameof(target))
        };
        if (before == value)
        {
            return;
        }
        _history.Execute("change collision attributes", () => Apply(value), () => Apply(before));

        void Apply(ulong attribute)
        {
            var text = $"0x{attribute:X}";
            if (target is CollisionBlockViewModel block)
            {
                block.AttributeText = text;
            }
            else if (target is CollisionPrimViewModel prim)
            {
                prim.AttributeText = text;
            }
        }
    }

    private ModeView CaptureModeView() => new(
        VisualModelsVisible,
        PlacementsVisible,
        CollisionVisible,
        EffectsVisible,
        LightsVisible,
        NavigationVisible,
        Shading);

    private void ApplyModeView(ModeView view)
    {
        VisualModelsVisible = view.Models;
        PlacementsVisible = view.Placements;
        CollisionVisible = view.Collision;
        EffectsVisible = view.Effects;
        LightsVisible = view.Lights;
        // Not the property: changing mode must leave the camera where it is.
        SetNavigationVisible(view.Navigation);
        Shading = view.Shading;
    }

    private void SetNavigationVisible(bool visible)
    {
        SetLayerVisible(SceneLayer.Navigation, visible);
        _sceneHost.SetLayerVisible(SceneLayer.NavigationSelection, visible);
        _sceneHost.SetLayerVisible(SceneLayer.Overlay, visible);
    }

    private void SetShading(ViewportShading shading, bool selected)
    {
        if (selected)
        {
            Shading = shading;
        }
        else
        {
            NotifyShadingChanged();
        }
    }

    private void NotifyShadingChanged()
    {
        OnPropertyChanged(nameof(Shading));
        OnPropertyChanged(nameof(IsShaded));
        OnPropertyChanged(nameof(IsWireframe));
        OnPropertyChanged(nameof(IsGameLit));
    }

    private void NotifyNoticeChanged()
    {
        OnPropertyChanged(nameof(Notice));
        OnPropertyChanged(nameof(HasNotice));
    }

    private void OnNavigationSelectionChanged()
    {
        if (_disposed)
        {
            return;
        }
        RefreshNavigationSelection();
        var selected = NavigationEditor.Selected;
        if (selected != null || _selectedOutlineItem is NavigationOutlineItem)
        {
            if (selected != null && _selectedEntity != null)
            {
                SetSelectedEntity(null, selected);
            }
            else if (!ReferenceEquals(_selectedOutlineItem, selected))
            {
                SetSelectedOutlineItem(selected);
            }
        }
        if (selected is not { NodeIndex: >= 0 })
        {
            ActiveTool = MapTool.Select;
        }
        NotifyInspectorChanged();
        OnPropertyChanged(nameof(HintText));
    }

    private void OnNavigationEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(_navigationOutline, NavigationEditor.Outline))
        {
            _navigationOutline = NavigationEditor.Outline;
            _navigationGroup.Count = _zonFile?.Zones.Sum(zone => zone.Nodes.Count);
            ReplaceChildren(_navigationGroup, _navigationOutline);
            if (NavigationEditor.Selected is { } selected)
            {
                SetSelectedOutlineItem(selected);
            }
            OnPropertyChanged(nameof(SceneSummary));
        }
        NotifyNoticeChanged();
    }

    private void RefreshRouteOverlay()
    {
        if (_disposed)
        {
            return;
        }
        var route = NavigationEditor.RouteNodes;
        _sceneHost.ReplaceLayer(
            SceneLayer.Overlay,
            route.Count > 1 ? [NavigationSceneBuilder.BuildRoute(route)] : Array.Empty<Model3D>());
    }

    /// <summary>Applies the connect or route tool to a clicked movement node.</summary>
    private bool TryApplyNodeTool(MapEntity? entity)
    {
        if (_activeTool == MapTool.Select)
        {
            return false;
        }
        if (entity is NavigationEntity { Primitive: { IsNv2: false } primitive } &&
            NavigationEditor.Selected is { NodeIndex: >= 0 } from &&
            primitive.ZoneIndex == from.ZoneIndex &&
            primitive.NodeIndex != from.NodeIndex)
        {
            if (_activeTool == MapTool.ConnectNode)
            {
                NavigationEditor.ConnectTo(primitive.NodeIndex);
            }
            else
            {
                NavigationEditor.RouteTo(primitive.NodeIndex);
            }
            ActiveTool = MapTool.Select;
        }
        return true;
    }

    public void AddLightGroup()
    {
        var session = PrimaryLightDocument;
        if (session == null)
        {
            return;
        }
        var center = SpawnPosition;
        var group = new HavenStudio.Formats.Lit.LitGroup
        {
            Type = 1,
            BoundsMin = new Vector4(center - new Vector3(500), 0),
            BoundsMax = new Vector4(center + new Vector3(500), 0)
        };
        group.Lights.Add(CreateDefaultLight(group.Type, session, center));
        var index = session.Document.Groups.Count;
        SetSelectedEntity(null, null);
        _history.Execute(
            "add light group",
            () => ApplyLightStructureChange(session, () => session.Document.Groups.Insert(index, group)),
            () => ApplyLightStructureChange(session, () => session.Document.Groups.Remove(group)));
    }

    public void AddLightToSelectedGroup()
    {
        if (_selectedEntity is not LightEntity { Group: { } group } entity || group.Type == 64)
        {
            return;
        }
        var light = CreateDefaultLight(group.Type, entity.Session, entity.GetPosition() ?? SpawnPosition);
        var index = group.Lights.Count;
        SetSelectedEntity(null, null);
        _history.Execute(
            "add light",
            () => ApplyLightStructureChange(entity.Session, () => group.Lights.Insert(index, light)),
            () => ApplyLightStructureChange(entity.Session, () => group.Lights.Remove(light)));
    }

    public void DeleteSelectedLight()
    {
        if (_selectedEntity is not LightEntity { Group: { } group, Light: { } light } entity)
        {
            return;
        }
        var index = entity.RecordIndex!.Value;
        SetSelectedEntity(null, null);
        _history.Execute(
            "delete light",
            () => ApplyLightStructureChange(entity.Session, () => group.Lights.RemoveAt(index)),
            () => ApplyLightStructureChange(entity.Session, () => group.Lights.Insert(index, light)));
    }

    public void DeleteSelectedLightGroup()
    {
        if (_selectedEntity is not LightEntity { Group: { } group } entity)
        {
            return;
        }
        var index = entity.GroupIndex!.Value;
        SetSelectedEntity(null, null);
        _history.Execute(
            "delete light group",
            () => ApplyLightStructureChange(entity.Session, () => entity.Session.Document.Groups.RemoveAt(index)),
            () => ApplyLightStructureChange(entity.Session, () => entity.Session.Document.Groups.Insert(index, group)));
    }

    public void GrowSelectedLightBounds()
    {
        if (_selectedEntity is not LightEntity { Group: { } group } entity || entity.GetPosition() is not { } position)
        {
            return;
        }
        var margin = MathF.Max(100f, entity.Light switch
        {
            HavenStudio.Formats.Lit.LitPointLight point => point.ExtendedRange,
            HavenStudio.Formats.Lit.LitLineLight line => line.Range,
            HavenStudio.Formats.Lit.LitBlackPoint blackPoint => blackPoint.Range,
            _ => 100f
        });
        var beforeMin = group.BoundsMin;
        var beforeMax = group.BoundsMax;
        var afterMin = new Vector4(Vector3.ComponentMin(group.BoundsMin.Xyz, position - new Vector3(margin)), group.BoundsMin.W);
        var afterMax = new Vector4(Vector3.ComponentMax(group.BoundsMax.Xyz, position + new Vector3(margin)), group.BoundsMax.W);
        _history.Execute(
            "grow light group bounds",
            () => ApplyLightBounds(entity, afterMin, afterMax),
            () => ApplyLightBounds(entity, beforeMin, beforeMax));
    }

    public void SelectAt(Point point, OpenGL3DControl control)
    {
        var entity = PickEntityAt(point, control);
        if (entity == null)
        {
            return;
        }

        SelectEntity(entity);
    }

    public void PointerPressed(Point point, OpenGL3DControl control)
    {
        // The connect and route tools read clicks as targets, so nothing may start moving.
        if (_activeTool != MapTool.Select)
        {
            _manipulationController.PointerPressed(point, null);
        }
        else if (GetGizmo(control)?.HitTest(point) is { } handle and not MapDragAxis.None)
        {
            _manipulationController.PointerPressed(point, CreateManipulationTarget(GetMovableSelection()), handle);
        }
        else
        {
            _manipulationController.PointerPressed(point, CreateManipulationTarget(PickEntityAt(point, control)));
        }
        GizmoChanged?.Invoke();
    }

    public void PointerMoved(Point point, OpenGL3DControl control, bool heightOnly)
    {
        if (!_manipulationController.IsPointerPressed)
        {
            HoverGizmo(GetGizmo(control)?.HitTest(point) ?? MapDragAxis.None);
        }
        if (_manipulationController.TryUpdate(point, control, heightOnly, out var update))
        {
            ProcessDragUpdate(update);
            if (update.Target.Entity is not (LightEntity or NavigationEntity))
            {
                ApplyPreviewLighting(update.Target.Models);
            }
        }
    }

    public void PointerReleased(Point point, OpenGL3DControl control, bool heightOnly)
    {
        if (_manipulationController.TryUpdate(point, control, heightOnly, out var update))
        {
            ProcessDragUpdate(update);
        }

        var handle = _manipulationController.Handle;
        var completion = _manipulationController.PointerReleased();
        HoverGizmo(GetGizmo(control)?.HitTest(point) ?? MapDragAxis.None);
        if (completion.IsClick)
        {
            if (handle != MapDragAxis.None)
            {
                return;
            }
            if (_activeTool != MapTool.Select && TryApplyNodeTool(PickEntityAt(point, control)))
            {
                return;
            }
            SelectAt(point, control);
            SetSpawnPoint(point, control);
            return;
        }
        if (!completion.IsDrag || completion.Target == null)
        {
            return;
        }

        var entity = (MapEntity)completion.Target.Entity;
        if (entity is NavigationEntity navigation)
        {
            try
            {
                if (_navigation.Zon is not { } session || session.Id != navigation.DocumentId)
                    throw new InvalidOperationException("The dragged navigation document is no longer loaded.");
                var primitive = navigation.Primitive;
                var node = session.Document.Zones[primitive.ZoneIndex].Nodes[primitive.NodeIndex];
                var end = completion.EndPosition;
                session.EditNode(primitive.ZoneIndex, primitive.NodeIndex, new(end.X, end.Y, end.Z), node.Size, _history);
                RefreshNavigationSelection();
                SetManipulationStatus(string.Empty);
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
            {
                _manipulationController.PreviewPosition(completion.Target, completion.StartPosition);
                SetManipulationStatus(e.Message);
            }
            return;
        }
        if (!TryApplyEntityPosition(entity, completion.EndPosition, out var error))
        {
            _manipulationController.PreviewPosition(completion.Target, completion.StartPosition);
            _history.CancelCoalesced();
            SetManipulationStatus(error ?? "The selected entity could not be moved.");
            return;
        }

        var storedPosition = GetEntityPosition(entity) ?? completion.EndPosition;
        _manipulationController.PreviewPosition(completion.Target, storedPosition);
        if ((storedPosition - completion.StartPosition).LengthSquared < 0.000001f)
        {
            _history.CancelCoalesced();
            return;
        }

        _history.UpdateCoalesced(() => ApplyHistoryPosition(entity, storedPosition));
        _history.CommitCoalesced();
        SetManipulationStatus(string.Empty);
    }

    public void CancelManipulation()
    {
        _manipulationController.Cancel();
        _history.CancelCoalesced();
        HoverGizmo(MapDragAxis.None);
    }

    /// <summary>Leaves the connect or route tool without applying it.</summary>
    public void CancelTool() => ActiveTool = MapTool.Select;

    public void SetAxisConstraint(MapDragAxis axis, bool enabled)
    {
        _manipulationController.SetAxisConstraint(axis, enabled);
    }

    public void Undo()
    {
        RunHistoryOperation(_history.Undo);
    }

    public void Redo()
    {
        RunHistoryOperation(_history.Redo);
    }

    public void AddEffectAtCamera()
    {
        if (_collisionEditor.AddEffectAtCamera() is not { } change)
        {
            return;
        }

        _history.RecordApplied(
            "add effect",
            () => _collisionEditor.RemoveEffect(change, change.PreviousSelection),
            () => _collisionEditor.RestoreEffect(change, change.Effect));
    }

    public void DeleteSelectedEffect()
    {
        if (_collisionEditor.DeleteSelectedEffect() is not { } change)
        {
            return;
        }

        _history.RecordApplied(
            "delete effect",
            () => _collisionEditor.RestoreEffect(change, change.Effect),
            () => _collisionEditor.RemoveEffect(change, null));
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await NavigationEditor.SaveAsync(cancellationToken);
        if (_gcxEditor.HasDocument && _gcxEditor.IsDirty)
        {
            await _gcxEditor.SaveAsync(cancellationToken);
        }
        if (_collisionEditor.HasGeomLoaded && _collisionEditor.IsDirty)
        {
            await _collisionEditor.SaveAsync(cancellationToken);
        }
        foreach (var session in _lightDocuments.Where(session => session.IsDirty))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(session.Save, cancellationToken);
        }
    }

    private MapEntity? PickEntityAt(Point point, OpenGL3DControl control)
    {
        var pickModels = _sceneHost.GetLayerModels(SceneLayer.VisualModels)
            .Where(model => model.Visible && _sceneHost.TryGetPlacement(model, out _))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Collision).Where(model => model.Visible))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Effects).Where(model => model.Visible))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Lights).Where(model => model.Visible))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Navigation).Where(model => model.Visible && _navigationPicking.ContainsKey(model)))
            .ToList();

        if (!SelectionRaycaster.TryPickTriangle(point, control, pickModels, out var hit))
        {
            return null;
        }

        if (_navigationPicking.TryGetValue(hit.Model, out var primitives) && hit.TriangleIndex >= 0 && hit.TriangleIndex < primitives.Count)
            return new NavigationEntity(primitives[hit.TriangleIndex],
                primitives[hit.TriangleIndex].IsNv2 ? _navigation.Nv2!.Id : _navigation.Zon!.Id);

        if (_sceneHost.TryGetPlacement(hit.Model, out var placement) &&
            _placements.TryGetValue(placement, out var placementEntity))
        {
            return placementEntity;
        }

        if (_lightByModel.TryGetValue(hit.Model, out var lightEntity))
        {
            return lightEntity;
        }

        if (_collisionEditor.TryResolveHit(hit, out var collisionSelection))
        {
            if (collisionSelection.Effect != null)
            {
                return new EffectEntity(collisionSelection.Effect);
            }
            if (collisionSelection.Prim != null)
            {
                return new PrimEntity(collisionSelection.Prim, collisionSelection.GeoPrim);
            }
            if (collisionSelection.Block != null)
            {
                return new BlockEntity(collisionSelection.Block);
            }
        }

        return null;
    }

    public void SetSpawnPoint(Point point, OpenGL3DControl control)
    {
        var surfaces = _sceneHost.GetLayerModels(SceneLayer.Collision)
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Grid));
        if (SelectionRaycaster.TryPickPoint(point, control, surfaces, out var hitPoint))
        {
            _spawnPosition = hitPoint;
        }
        else if (SelectionRaycaster.TryGetPickRay(point, control, out var origin, out var direction) &&
            MathF.Abs(direction.Y) > 0.0001f &&
            -origin.Y / direction.Y >= 0)
        {
            _spawnPosition = origin + direction * (-origin.Y / direction.Y);
        }
        else
        {
            _spawnPosition = _sceneHost.Scene.Camera.Target;
        }
        OnPropertyChanged(nameof(SpawnPosition));
        OnPropertyChanged(nameof(SpawnPositionText));
    }

    public async Task AddObjectAsync(
        byte[] commandBytes,
        string targetProcedure,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var placement = await _gcxEditor.AddObjectAsync(commandBytes, targetProcedure, cancellationToken);
            if (placement == null)
            {
                _addObjectStatus = "The object command was inserted, but no model placement could be resolved.";
            }
            else if (_placements.TryGetValue(placement, out var entity))
            {
                _addObjectStatus = string.Empty;
                SelectPlacement(entity);
            }
            else
            {
                _addObjectStatus = "The model was inserted but its MDN could not be loaded from the workspace.";
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            _addObjectStatus = exception.Message;
        }
        OnPropertyChanged(nameof(AddObjectStatus));
        OnPropertyChanged(nameof(HasAddObjectStatus));
        NotifyNoticeChanged();
    }

    public async Task DuplicatePlacementAsync(
        PlacementEntity placement,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        CollisionEffectDuplicate? effectDuplicate = null;
        try
        {
            if (!placement.CanDuplicate)
            {
                _addObjectStatus = placement.DuplicateToolTip;
            }
            else
            {
                if (placement.Placement.SourceEffect is { } sourceEffect)
                {
                    effectDuplicate = _collisionEditor.DuplicateEffectForPlacement(sourceEffect);
                }

                var duplicate = await _gcxEditor.DuplicatePlacementAsync(
                    placement.Placement,
                    effectDuplicate?.Hash,
                    cancellationToken);
                if (duplicate == null)
                {
                    _addObjectStatus = "The placement was duplicated, but the copy could not be resolved.";
                }
                else if (_placements.TryGetValue(duplicate, out var duplicateEntity))
                {
                    _addObjectStatus = string.Empty;
                    SelectPlacement(duplicateEntity);
                }
                else
                {
                    _addObjectStatus = "The placement was duplicated, but its MDN could not be loaded from the workspace.";
                }
            }
        }
        catch (Exception exception) when (
            exception is InvalidDataException or InvalidOperationException or OverflowException)
        {
            if (effectDuplicate != null)
            {
                _collisionEditor.RemoveEffect(
                    effectDuplicate.Change,
                    effectDuplicate.Change.PreviousSelection);
            }
            _addObjectStatus = exception.Message;
        }
        OnPropertyChanged(nameof(AddObjectStatus));
        OnPropertyChanged(nameof(HasAddObjectStatus));
        NotifyNoticeChanged();
    }

    public void ReportAddObjectStatus(string message)
    {
        _addObjectStatus = message ?? string.Empty;
        OnPropertyChanged(nameof(AddObjectStatus));
        OnPropertyChanged(nameof(HasAddObjectStatus));
        NotifyNoticeChanged();
    }

    public void FocusSelected()
    {
        switch (_selectedEntity)
        {
            case PlacementEntity placement:
                FocusOnModels(placement.Models);
                break;
            case BlockEntity block:
                _collisionEditor.FocusOnBlock(block.Block);
                break;
            case PrimEntity prim:
                _collisionEditor.FocusOnPrim(prim.Prim);
                break;
            case EffectEntity effect:
                _collisionEditor.FocusOnEffect(effect.Effect);
                break;
            case LightEntity light:
                FocusOnModels(light.Models);
                break;
            case null when NavigationEditor.Selected != null:
                NavigationEditor.Focus();
                break;
        }
    }

    public void ClearSelection()
    {
        _collisionEditor.ClearSelection();
        SetSelectedEntity(null, null);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _navigation.Changed -= OnNavigationChanged;
        NavigationEditor.FocusRequested -= FocusNavigationSelection;
        NavigationEditor.SelectionChanged -= OnNavigationSelectionChanged;
        NavigationEditor.RouteChanged -= RefreshRouteOverlay;
        NavigationEditor.PropertyChanged -= OnNavigationEditorPropertyChanged;
        NavigationEditor.FilterChanged -= RebuildNavigationLayer;
        NavigationEditor.Dispose();
        _navigation.Dispose();
        _sceneHost.LayerChanged -= OnLayerChanged;
        _collisionEditor.SelectionChanged -= OnCollisionSelectionChanged;
        _collisionEditor.PropertyChanged -= OnCollisionEditorPropertyChanged;
        _gcxEditor.PropertyChanged -= OnGcxEditorPropertyChanged;
        _history.Changed -= OnHistoryChanged;
        foreach (var session in _lightDocuments)
        {
            session.Changed -= OnLightDocumentChanged;
        }
        CancelLightingBake();
        CancelManipulation();
    }

    private void ProcessDragUpdate(MapDragUpdate update)
    {
        var entity = (MapEntity)update.Target.Entity;
        if (entity is NavigationEntity) return; // Ghost preview only; one atomic session edit on release.
        if (update.Started)
        {
            SelectEntity(entity);
            var startPosition = update.Target.Position;
            _history.BeginCoalesced(
                $"move {entity.DisplayName}",
                () => ApplyHistoryPosition(entity, startPosition));
        }

        var position = update.Position;
        _history.UpdateCoalesced(() => ApplyHistoryPosition(entity, position));
    }

    private MapManipulationTarget? CreateManipulationTarget(MapEntity? entity)
    {
        switch (entity)
        {
            case NavigationEntity navigation when !navigation.Primitive.IsNv2 && _navigation.Zon is { } session && session.Id == navigation.DocumentId:
            {
                SelectEntity(navigation);
                var node = session.Document.Zones[navigation.Primitive.ZoneIndex].Nodes[navigation.Primitive.NodeIndex];
                return _navigationSelectionModels.Count == 0 ? null : new MapManipulationTarget(navigation,
                    new Vector3(node.Position.X, node.Position.Y, node.Position.Z), _navigationSelectionModels);
            }
            case PlacementEntity placement when
                placement.CanEditPosition && placement.Placement.Position is { } position:
            {
                var models = placement.Models.ToList();
                if (UsesEffectPosition(placement.Placement) &&
                    FindEffectViewModel(placement.Placement.SourceEffect!) is { } effect &&
                    _collisionEditor.TryGetEffectModel(effect, out var effectModel))
                {
                    models.Add(effectModel);
                }
                return new MapManipulationTarget(placement, position, models);
            }
            case EffectEntity effect:
            {
                var models = new List<Model3D>();
                if (_collisionEditor.TryGetEffectModel(effect.Effect, out var effectModel))
                {
                    models.Add(effectModel);
                }
                foreach (var (placement, placementEntity) in _placements)
                {
                    if (UsesEffectPosition(placement) &&
                        ReferenceEquals(placement.SourceEffect, effect.Effect.Effect))
                    {
                        models.AddRange(placementEntity.Models);
                    }
                }
                return models.Count == 0
                    ? null
                    : new MapManipulationTarget(
                        effect,
                        new Vector3(effect.Effect.X, effect.Effect.Y, effect.Effect.Z),
                        models);
            }
            case LightEntity light when light.CanEditPosition && light.GetPosition() is { } position:
                return new MapManipulationTarget(light, position, light.Models);
            default:
                return null;
        }
    }

    private bool TryApplyEntityPosition(MapEntity entity, Vector3 position, out string? error)
    {
        switch (entity)
        {
            case PlacementEntity placement:
                error = UpdatePlacementPositionCore(placement.Placement, position);
                placement.RefreshPositionFromSource();
                return error == null;
            case EffectEntity effect:
                if (!_collisionEditor.TrySetEffectPosition(effect.Effect.Effect, position))
                {
                    error = "The selected GEOM effect is no longer loaded.";
                    return false;
                }
                SynchronizePlacementsFromEffect(effect.Effect.Effect, position);
                error = null;
                return true;
            case LightEntity light:
                if (!light.SetPositionDirect(position))
                {
                    error = "The selected light does not have an editable position.";
                    return false;
                }
                light.Session.MarkDirty();
                error = null;
                return true;
            default:
                error = "Collision geometry cannot be translated in this phase.";
                return false;
        }
    }

    private void ApplyHistoryPosition(MapEntity entity, Vector3 position)
    {
        if (!TryApplyEntityPosition(entity, position, out var error))
        {
            throw new InvalidOperationException(error ?? "The map edit could not be applied.");
        }
    }

    private static Vector3? GetEntityPosition(MapEntity entity)
    {
        return entity switch
        {
            PlacementEntity placement => placement.Placement.Position,
            EffectEntity effect => new Vector3(effect.Effect.X, effect.Effect.Y, effect.Effect.Z),
            LightEntity light => light.GetPosition(),
            _ => null
        };
    }

    private void SelectEntity(MapEntity entity)
    {
        switch (entity)
        {
            case NavigationEntity navigation:
                _collisionEditor.ClearSelection();
                SetSelectedEntity(null, null);
                NavigationEditor.SelectPrimitive(navigation.Primitive);
                break;
            case PlacementEntity placement:
                SelectPlacement(placement);
                break;
            case EffectEntity effect:
                _collisionEditor.SelectedEffect = effect.Effect;
                break;
            case LightEntity light:
                SelectLight(light);
                break;
            case PrimEntity prim:
                _collisionEditor.Select(new CollisionSceneSelection(
                    prim.Prim.ParentBlock,
                    prim.Prim,
                    prim.GeoPrim,
                    null));
                break;
            case BlockEntity block:
                _collisionEditor.SelectedBlock = block.Block;
                break;
        }
    }

    private CollisionEffectViewModel? FindEffectViewModel(GeoEffect effect)
    {
        return TreeTraversal.Flatten(_collisionEditor.Effects, effect => effect.Children)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.Effect, effect));
    }

    private static bool UsesEffectPosition(PlacedModelReference placement)
    {
        return placement.Binding?.Site.Editable != true && placement.SourceEffect != null;
    }

    private void SynchronizePlacementsFromEffect(GeoEffect effect, Vector3 position)
    {
        foreach (var (candidate, entity) in _placements)
        {
            if (!UsesEffectPosition(candidate) || !ReferenceEquals(candidate.SourceEffect, effect))
            {
                continue;
            }

            candidate.Position = position;
            entity.RefreshPositionFromSource();
        }
    }

    private void RunHistoryOperation(Func<bool> operation)
    {
        try
        {
            if (operation())
            {
                SetManipulationStatus(string.Empty);
            }
        }
        catch (InvalidOperationException exception)
        {
            SetManipulationStatus(exception.Message);
        }
    }

    private void SetManipulationStatus(string message)
    {
        _manipulationStatus = message ?? string.Empty;
        OnPropertyChanged(nameof(ManipulationStatus));
        OnPropertyChanged(nameof(HasManipulationStatus));
        NotifyNoticeChanged();
    }

    private void OnHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoToolTip));
        OnPropertyChanged(nameof(RedoToolTip));
    }

    private void SelectOutlineItem(object? item)
    {
        switch (item)
        {
            case PlacementEntity placement:
                SelectPlacement(placement);
                break;
            case CollisionBlockViewModel block:
                _collisionEditor.SelectedBlock = block;
                break;
            case CollisionPrimViewModel prim:
                _collisionEditor.SelectedPrim = prim;
                break;
            case CollisionGeoPrimViewModel geoPrim:
                _collisionEditor.SelectedGeoPrim = geoPrim;
                break;
            case CollisionEffectViewModel effect:
                _collisionEditor.SelectedEffect = effect;
                break;
            case LightEntity light:
                SelectLight(light);
                break;
            case NavigationOutlineItem navigation:
                _collisionEditor.ClearSelection();
                NavigationEditor.Selected = navigation;
                break;
            case LightFileOutline or LightGroupOutline:
                _collisionEditor.ClearSelection();
                SetSelectedEntity(null, item);
                break;
            case MapOutlineGroup group:
                _collisionEditor.ClearSelection();
                SetSelectedEntity(null, group);
                break;
            case null:
                ClearSelection();
                break;
        }
    }

    private void SelectPlacement(PlacementEntity placement)
    {
        _collisionEditor.ClearSelection();
        SetSelectedEntity(placement, placement);
    }

    private void SelectLight(LightEntity light)
    {
        _collisionEditor.ClearSelection();
        SetSelectedEntity(light, light);
    }

    private void OnCollisionSelectionChanged()
    {
        if (_collisionEditor.SelectedEffect is { } effect)
        {
            SetSelectedEntity(new EffectEntity(effect), effect);
            return;
        }
        if (_collisionEditor.SelectedPrim is { } prim)
        {
            var geoPrim = _collisionEditor.SelectedGeoPrim;
            SetSelectedEntity(new PrimEntity(prim, geoPrim), (object?)geoPrim ?? prim);
            return;
        }
        if (_collisionEditor.SelectedBlock is { } block)
        {
            SetSelectedEntity(new BlockEntity(block), block);
            return;
        }

        if (_selectedEntity is not PlacementEntity and not LightEntity)
        {
            SetSelectedEntity(null, null);
        }
    }

    private void SetSelectedEntity(MapEntity? entity, object? outlineItem)
    {
        var previousLight = _selectedEntity as LightEntity;
        _selectedEntity = entity;
        SelectedAttributes?.Dispose();
        SelectedAttributes = entity switch
        {
            BlockEntity { Block: var block } => new CollisionAttributeFlags(
                block, () => block.Block.Attribute, value => SetCollisionAttribute(block, value)),
            PrimEntity { Prim: var prim } => new CollisionAttributeFlags(
                prim, () => prim.Prim.Attribute, value => SetCollisionAttribute(prim, value)),
            _ => null
        };
        OnPropertyChanged(nameof(SelectedAttributes));
        SetSelectedOutlineItem(outlineItem);
        if (outlineItem is not NavigationOutlineItem && NavigationEditor.Selected != null)
        {
            NavigationEditor.Selected = null;
        }
        OnPropertyChanged(nameof(SelectedEntity));
        OnPropertyChanged(nameof(HasSelection));
        NotifyInspectorChanged();
        OnPropertyChanged(nameof(CanEditSelectedLightStructure));
        OnPropertyChanged(nameof(LightBoundsWarning));
        OnPropertyChanged(nameof(HasLightBoundsWarning));
        if (!ReferenceEquals(previousLight, entity as LightEntity))
        {
            RebuildLightScene(entity as LightEntity);
        }
    }

    private void SetSelectedOutlineItem(object? item)
    {
        _syncingSelection = true;
        try
        {
            _selectedOutlineItem = item;
            OnPropertyChanged(nameof(SelectedOutlineItem));
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private void NotifyInspectorChanged()
    {
        OnPropertyChanged(nameof(InspectorItem));
        OnPropertyChanged(nameof(HasInspectorItem));
        OnPropertyChanged(nameof(CanFrameSelection));
    }

    private void RefreshOutline()
    {
        RefreshPlacements();
        RefreshCollisionOutline();
        RefreshLightOutline();
    }

    private void RefreshCollisionOutline()
    {
        _collisionGroup.Count = _collisionEditor.Blocks.Count;
        _effectsGroup.Count = TreeTraversal.Flatten(_collisionEditor.Effects, effect => effect.Children).Count();
        ReplaceChildren(_collisionGroup, _collisionEditor.Blocks);
        ReplaceChildren(_effectsGroup, _collisionEditor.Effects);
        OnPropertyChanged(nameof(SceneSummary));
    }

    private void RefreshPlacements()
    {
        var previousSelection = _selectedEntity as PlacementEntity;
        var previousBinding = previousSelection?.Placement.Binding;
        var previousCommandOffset = previousBinding?.Site.CommandOffset;
        var previousModelValueOffset = previousBinding?.ModelSite?.ValueOffset;
        var previousForeachRow = previousBinding?.ForeachRowIndex;
        _placements.Clear();
        var modelsByPlacement = new Dictionary<PlacedModelReference, List<Model3D>>(ReferenceEqualityComparer.Instance);
        foreach (var model in _sceneHost.GetLayerModels(SceneLayer.VisualModels))
        {
            if (!_sceneHost.TryGetPlacement(model, out var placement))
            {
                continue;
            }
            if (!modelsByPlacement.TryGetValue(placement, out var models))
            {
                models = [];
                modelsByPlacement[placement] = models;
            }
            models.Add(model);
        }

        var projectModels = BuildProjectModelOptions(modelsByPlacement.Keys);
        var geoReferences = BuildGeoReferenceOptions(modelsByPlacement.Keys);
        var modelPaths = _gcxEditor.GetProjectModelPaths();

        var index = 1;
        foreach (var (placement, models) in modelsByPlacement)
        {
            var name = modelPaths.TryGetValue(placement.ModelHash, out var modelPath)
                ? Path.GetFileNameWithoutExtension(modelPath.FileName)
                : HavenStudio.Utils.DictionaryFile.TryGetLookupName(placement.ModelHash, out var knownName)
                    ? knownName
                    : $"0x{placement.ModelHash:X6}";
            _placements[placement] = new PlacementEntity(
                placement,
                models,
                index,
                name,
                projectModels,
                geoReferences,
                UpdatePlacementPositionFromInspector,
                _gcxEditor.UpdatePlacementModelHash,
                _gcxEditor.UpdatePlacementCollisionReference);
            index++;
        }

        _placementsGroup.Count = _placements.Count;
        ReplaceChildren(_placementsGroup, _placements.Values);
        if (previousSelection != null && _placements.TryGetValue(previousSelection.Placement, out var replacement))
        {
            SetSelectedEntity(replacement, replacement);
        }
        else if (previousSelection != null)
        {
            var reboundSelection = _placements.Values.FirstOrDefault(candidate =>
                previousBinding != null &&
                ReferenceEquals(candidate.Placement.Binding?.Script, previousBinding.Script) &&
                candidate.Placement.Binding?.Site.CommandOffset == previousCommandOffset &&
                candidate.Placement.Binding?.ModelSite?.ValueOffset == previousModelValueOffset &&
                candidate.Placement.Binding?.ForeachRowIndex == previousForeachRow);
            SetSelectedEntity(reboundSelection, reboundSelection);
        }
    }

    private IReadOnlyList<ProjectModelOption> BuildProjectModelOptions(
        IEnumerable<PlacedModelReference> placements)
    {
        var options = _gcxEditor.GetProjectModelPaths()
            .Select(pair => new ProjectModelOption(
                pair.Key,
                $"{Path.GetFileNameWithoutExtension(pair.Value.FileName)}  (0x{pair.Key:X6})"))
            .ToList();
        var knownHashes = options.Select(option => option.Hash).ToHashSet();
        foreach (var hash in placements.Select(placement => placement.ModelHash).Distinct())
        {
            if (hash != 0 && knownHashes.Add(hash))
            {
                options.Add(new ProjectModelOption(hash, $"Missing MDN  (0x{hash:X6})"));
            }
        }
        return options
            .OrderBy(option => option.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(option => option.Hash)
            .ToArray();
    }

    private IReadOnlyList<GeoReferenceOption> BuildGeoReferenceOptions(
        IEnumerable<PlacedModelReference> placements)
    {
        var hashes = (_collisionEditor.GeomFile?.GeomRefs ?? [])
            .Select(reference => reference.Hash)
            .Concat(placements.Select(placement => placement.CollisionReferenceHash.GetValueOrDefault()))
            .Where(hash => hash != 0)
            .Distinct()
            .OrderBy(hash => ResolveGeoReferenceName(hash), StringComparer.OrdinalIgnoreCase)
            .ThenBy(hash => hash)
            .ToList();
        var options = new List<GeoReferenceOption>(hashes.Count + 1)
        {
            new(0, "None")
        };
        options.AddRange(hashes.Select(hash =>
            new GeoReferenceOption(hash, $"{ResolveGeoReferenceName(hash)}  (0x{hash:X6})")));
        return options;
    }

    private string? UpdatePlacementPositionFromInspector(
        PlacedModelReference placement,
        Vector3 position)
    {
        var before = placement.Position;
        var error = UpdatePlacementPositionCore(placement, position);
        if (error != null || before == null || placement.Position == null || before == placement.Position)
        {
            return error;
        }

        var after = placement.Position.Value;
        _history.RecordApplied(
            "move placement",
            () => ApplyPlacementHistoryPosition(placement, before.Value),
            () => ApplyPlacementHistoryPosition(placement, after));
        return null;
    }

    private string? UpdatePlacementPositionCore(PlacedModelReference placement, Vector3 position)
    {
        if (placement.Binding?.Site.Editable == true)
        {
            return _gcxEditor.UpdatePlacementPosition(placement, position);
        }

        if (placement.SourceEffect == null)
        {
            return "No direct writable position or GEOM effect was found.";
        }
        if (!_collisionEditor.TrySetEffectPosition(placement.SourceEffect, position))
        {
            return "The placement's GEOM effect is not loaded in the collision editor.";
        }

        SynchronizePlacementsFromEffect(placement.SourceEffect, position);
        return null;
    }

    private void ApplyPlacementHistoryPosition(PlacedModelReference placement, Vector3 position)
    {
        var error = UpdatePlacementPositionCore(placement, position);
        if (error != null)
        {
            throw new InvalidOperationException(error);
        }
        if (_placements.TryGetValue(placement, out var entity))
        {
            entity.RefreshPositionFromSource();
        }
    }

    private static string ResolveGeoReferenceName(uint hash)
    {
        var resolved = HavenStudio.Utils.DictionaryFile.GetHashString(hash);
        return string.IsNullOrWhiteSpace(resolved) ||
            string.Equals(resolved, hash.ToString("X4"), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(resolved, hash.ToString("X6"), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(resolved, hash.ToString("X8"), StringComparison.OrdinalIgnoreCase)
                ? "Unnamed collision mesh"
                : resolved;
    }

    private void ReplaceLightDocuments(IEnumerable<LitDocumentSession> documents)
    {
        if (_selectedEntity is LightEntity)
        {
            SetSelectedEntity(null, null);
        }
        foreach (var session in _lightDocuments)
        {
            session.Changed -= OnLightDocumentChanged;
        }

        _lightDocuments.Clear();
        _lightDocuments.AddRange(documents);
        foreach (var session in _lightDocuments)
        {
            session.Changed += OnLightDocumentChanged;
        }

        PrimaryLightDocument = _lightDocuments.FirstOrDefault(session => !session.IsSkyPass)
            ?? _lightDocuments.FirstOrDefault();
        CancelManipulation();
        _history.Clear();
        RefreshLightOutline();
        OnPropertyChanged(nameof(LightDocuments));
        OnPropertyChanged(nameof(PrimaryLightDocument));
        OnPropertyChanged(nameof(HasLights));
        OnPropertyChanged(nameof(LightSummary));
        OnPropertyChanged(nameof(CanAddLightGroup));
        ApplyGameLighting();
    }

    private void RefreshLightOutline()
    {
        _lightEntities.Clear();
        var files = new List<object>(_lightDocuments.Count);
        foreach (var session in _lightDocuments)
        {
            var fileNode = new LightFileOutline(session);
            var global = new LightEntity(session, null, null, "Global light", ApplyLightEdit);
            fileNode.Children.Add(global);
            _lightEntities.Add(global);

            for (var groupIndex = 0; groupIndex < session.Document.Groups.Count; groupIndex++)
            {
                var group = session.Document.Groups[groupIndex];
                var groupNode = new LightGroupOutline(groupIndex, group);
                for (var recordIndex = 0; recordIndex < group.Lights.Count; recordIndex++)
                {
                    var entity = new LightEntity(
                        session,
                        groupIndex,
                        recordIndex,
                        $"Light {recordIndex} — {LightTypeName(group.Type)}",
                        ApplyLightEdit);
                    groupNode.Children.Add(entity);
                    _lightEntities.Add(entity);
                }
                fileNode.Children.Add(groupNode);
            }
            files.Add(fileNode);
        }

        _lightsGroup.Count = _lightEntities.Count(entity => !entity.IsGlobal);
        ReplaceChildren(_lightsGroup, files);
        OnPropertyChanged(nameof(SceneSummary));
        RebuildLightScene(_selectedEntity as LightEntity);
        OnPropertyChanged(nameof(LightSummary));
    }

    private void RebuildLightScene(LightEntity? selected)
    {
        _lightByModel.Clear();
        var models = new List<Model3D>();
        foreach (var entity in _lightEntities)
        {
            var entityModels = LightSceneBuilder.BuildEntity(entity, ReferenceEquals(entity, selected));
            entity.Models = entityModels;
            foreach (var model in entityModels)
            {
                models.Add(model);
                _lightByModel[model] = entity;
            }
        }
        _sceneHost.ReplaceLayer(SceneLayer.Lights, models);
        OnPropertyChanged(nameof(CanFrameSelection));
    }

    private void OnLightDocumentChanged()
    {
        RebuildLightScene(_selectedEntity as LightEntity);
        ApplyGameLighting();
        OnPropertyChanged(nameof(SelectedEntity));
        OnPropertyChanged(nameof(LightSummary));
        OnPropertyChanged(nameof(LightBoundsWarning));
        OnPropertyChanged(nameof(HasLightBoundsWarning));
    }

    private void ApplyLightEdit(LightEntity entity, string description, Action redo, Action undo)
    {
        _history.Execute(description, redo, undo);
        OnPropertyChanged(nameof(LightBoundsWarning));
        OnPropertyChanged(nameof(HasLightBoundsWarning));
    }

    private void ApplyLightStructureChange(LitDocumentSession session, Action mutation)
    {
        mutation();
        RefreshLightOutline();
        session.MarkDirty();
    }

    private void ApplyLightBounds(LightEntity entity, Vector4 min, Vector4 max)
    {
        if (entity.Group is not { } group)
        {
            return;
        }
        group.BoundsMin = min;
        group.BoundsMax = max;
        entity.Session.MarkDirty();
        entity.NotifyAllChanged();
    }

    private static HavenStudio.Formats.Lit.LitLight CreateDefaultLight(
        uint type,
        LitDocumentSession session,
        Vector3 position)
    {
        var document = session.Document;
        HavenStudio.Formats.Lit.LitLight light = type switch
        {
            1 => new HavenStudio.Formats.Lit.LitPointLight
            {
                Point = new Vector4(position, 0),
                Color = document.Color,
                Range = 500,
                ExtendedRange = 1000
            },
            2 => new HavenStudio.Formats.Lit.LitSpotLight
            {
                BoundsMin = new Vector4(position - new Vector3(500), 0),
                BoundsMax = new Vector4(position + new Vector3(500), 0),
                Point = new Vector4(position, 0),
                Direction = new Vector4(0, -1, 0, 0),
                Color = document.Color,
                Umbra = 0.9f,
                Penumbra = 0.7f
            },
            4 => new HavenStudio.Formats.Lit.LitLineLight
            {
                BoundsMin = new Vector4(position - new Vector3(500), 0),
                BoundsMax = new Vector4(position + new Vector3(500), 0),
                Point = new Vector4(position, 0),
                Direction = new Vector4(position + Vector3.UnitY * 500, 0),
                Color = document.Color,
                Range = 500
            },
            8 or 16 => new HavenStudio.Formats.Lit.LitBlackPoint
            {
                BoundsMin = new Vector4(position - new Vector3(500), 0),
                BoundsMax = new Vector4(position + new Vector3(500), 0),
                Point = new Vector4(position, 0),
                Range = 500
            },
            32 => new HavenStudio.Formats.Lit.LitParallelLight
            {
                BoundsMin = new Vector4(position - new Vector3(500), 0),
                BoundsMax = new Vector4(position + new Vector3(500), 0),
                Direction = document.Direction,
                Color = document.Color,
                Ambient = document.Ambient,
                Force = 1
            },
            _ => throw new InvalidOperationException($"Cannot create an editable light for group type {type}.")
        };
        if (document.Variant == HavenStudio.Formats.Lit.LitVariant.Prefixed)
        {
            light.VariantExtra = new byte[16];
        }
        return light;
    }

    private static string LightTypeName(uint type) => type switch
    {
        1 => "point",
        2 => "spot",
        4 => "line",
        8 or 16 => "black point",
        32 => "parallel",
        64 => "projection/raw",
        _ => $"unknown {type}"
    };

    private static int LightDiscoveryRank(string fileName, string normalizedStage)
    {
        var stem = NormalizeStageStem(Path.GetFileNameWithoutExtension(fileName));
        var matchesStage = normalizedStage.Length > 0 &&
            (stem.StartsWith(normalizedStage, StringComparison.OrdinalIgnoreCase) ||
             normalizedStage.StartsWith(stem, StringComparison.OrdinalIgnoreCase));
        var sky = fileName.Contains("sky", StringComparison.OrdinalIgnoreCase);
        return (matchesStage ? 0 : 2) + (sky ? 1 : 0);
    }

    private static string NormalizeStageStem(string? stem)
    {
        var normalized = (stem ?? string.Empty).Trim().ToLowerInvariant();
        string[] suffixes = ["_sky_d", "_sky", "_d"];
        foreach (var suffix in suffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.Ordinal))
            {
                return normalized[..^suffix.Length];
            }
        }
        return normalized;
    }

    private static void ReplaceChildren(MapOutlineGroup group, IEnumerable<object> children)
    {
        group.Children.Clear();
        foreach (var child in children)
        {
            group.Children.Add(child);
        }
    }

    private void OnLayerChanged(SceneLayer layer)
    {
        if (layer == SceneLayer.VisualModels)
        {
            var placements = _sceneHost.GetPlacements();
            var placementSetChanged = placements.Count != _placements.Count ||
                placements.Any(placement => !_placements.ContainsKey(placement));
            if (placementSetChanged)
            {
                CancelManipulation();
                _history.Clear();
            }
            RefreshPlacements();
            ApplyGameLighting();
        }
        NotifyLayerVisibility(layer);
    }

    private void OnCollisionEditorPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(CollisionEditorViewModel.BlockSummary))
        {
            RefreshCollisionOutline();
            RefreshPlacements();
        }
        else if (eventArgs.PropertyName == nameof(CollisionEditorViewModel.GeomFile))
        {
            CancelManipulation();
            _history.Clear();
            NavigationEditor.NotifySourceChanged();
        }
    }

    private void OnGcxEditorPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(GcxEditorViewModel.SystemLighting))
        {
            ApplyGameLighting();
            return;
        }
        if (eventArgs.PropertyName != nameof(GcxEditorViewModel.HasDocument))
        {
            return;
        }

        CancelManipulation();
        _history.Clear();
        ApplyGameLighting();
    }

    private void SetLayerVisible(SceneLayer layer, bool visible)
    {
        _sceneHost.SetLayerVisible(layer, visible);
        NotifyLayerVisibility(layer);
    }

    private void NotifyLayerVisibility(SceneLayer layer)
    {
        foreach (var group in Outline)
        {
            group.NotifyVisibilityChanged();
        }
        if (layer == SceneLayer.VisualModels)
        {
            OnPropertyChanged(nameof(VisualModelsVisible));
            OnPropertyChanged(nameof(PlacementsVisible));
            return;
        }

        OnPropertyChanged(layer switch
        {
            SceneLayer.Collision => nameof(CollisionVisible),
            SceneLayer.Effects => nameof(EffectsVisible),
            SceneLayer.Lights => nameof(LightsVisible),
            SceneLayer.Grid => nameof(GridVisible),
            SceneLayer.Navigation => nameof(NavigationVisible),
            SceneLayer.Overlay => nameof(OverlayVisible),
            _ => null
        });
    }

    private void ApplyGameLighting()
    {
        CancelLightingBake();
        var primary = PrimaryLightDocument;
        var sceneLighting = _gcxEditor.SystemLighting;
        var samples = new Dictionary<PlacedModelReference, SampledLighting>(ReferenceEqualityComparer.Instance);
        var stageModels = new List<(Model3D Model, LightVertexBaker.SpatialBakeInput Input)>();
        foreach (var model in _sceneHost.GetLayerModels(SceneLayer.VisualModels))
        {
            if (!_gameLightingEnabled || primary == null)
            {
                LightVertexBaker.Restore(model);
                continue;
            }

            if (_sceneHost.TryGetPlacement(model, out var placement))
            {
                if (!samples.TryGetValue(placement, out var lighting))
                {
                    lighting = LightSampler.Sample(
                        primary.Document,
                        placement.Position ?? model.Position,
                        sceneLighting);
                    samples[placement] = lighting;
                }
                LightVertexBaker.Apply(model, lighting);
                continue;
            }

            if (LightVertexBaker.CaptureSpatialBake(model) is { } input)
            {
                stageModels.Add((model, input));
            }
        }

        if (!_gameLightingEnabled || primary == null || stageModels.Count == 0)
        {
            _lightingUpdateTask = Task.CompletedTask;
            _sceneHost.ViewportControl.RequestNextFrameRendering();
            return;
        }

        using var stream = new MemoryStream(primary.Document.ToArray(), writable: false);
        var lightingSnapshot = HavenStudio.Formats.Lit.LitFile.Read(stream);
        var cancellation = new CancellationTokenSource();
        _lightingBakeCancellation = cancellation;
        var version = ++_lightingBakeVersion;
        _lightingUpdateTask = BakeStageLightingAsync(
            stageModels,
            lightingSnapshot,
            sceneLighting,
            version,
            cancellation);
        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    private async Task BakeStageLightingAsync(
        IReadOnlyList<(Model3D Model, LightVertexBaker.SpatialBakeInput Input)> stageModels,
        HavenStudio.Formats.Lit.LitFile lighting,
        SceneLightSettings? sceneLighting,
        int version,
        CancellationTokenSource cancellation)
    {
        try
        {
            var results = await Task.Run(() =>
            {
                var token = cancellation.Token;
                var samples = new Dictionary<Vector3, SampledLighting>();
                var baked = new List<(Model3D Model, float[] Colors)>(stageModels.Count);
                foreach (var (model, input) in stageModels)
                {
                    token.ThrowIfCancellationRequested();
                    var colors = LightVertexBaker.BakeSpatialColors(
                        input.Positions,
                        input.Normals,
                        input.BaseColors,
                        input.VertexCount,
                        input.ModelMatrix,
                        position =>
                        {
                            if (!samples.TryGetValue(position, out var sample))
                            {
                                sample = LightSampler.Sample(lighting, position, sceneLighting);
                                samples[position] = sample;
                            }
                            return sample;
                        },
                        modulateBaseColor: true,
                        token);
                    baked.Add((model, colors));
                }
                return baked;
            }, cancellation.Token);

            if (cancellation.IsCancellationRequested ||
                version != _lightingBakeVersion ||
                !_gameLightingEnabled ||
                _disposed)
            {
                return;
            }

            foreach (var (model, colors) in results)
            {
                LightVertexBaker.ApplyBakedColors(model, colors);
            }
            _sceneHost.ViewportControl.RequestNextFrameRendering();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!_disposed && version == _lightingBakeVersion)
            {
                SetManipulationStatus($"Lighting preview failed: {exception.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_lightingBakeCancellation, cancellation))
            {
                _lightingBakeCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private void CancelLightingBake()
    {
        _lightingBakeVersion++;
        _lightingBakeCancellation?.Cancel();
        _lightingBakeCancellation = null;
    }

    private void ApplyPreviewLighting(IEnumerable<Model3D> models)
    {
        if (!_gameLightingEnabled || PrimaryLightDocument == null)
        {
            return;
        }
        foreach (var model in models)
        {
            LightVertexBaker.Apply(
                model,
                LightSampler.Sample(
                    PrimaryLightDocument.Document,
                    model.Position,
                    _gcxEditor.SystemLighting));
        }
        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    private void FocusOnModels(IReadOnlyList<Model3D> models)
    {
        if (models.Count == 0)
        {
            return;
        }
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var model in models)
        {
            var bounds = model.GetBoundingBox();
            min = Vector3.ComponentMin(min, bounds.Min);
            max = Vector3.ComponentMax(max, bounds.Max);
        }
        var center = (min + max) * 0.5f;
        var size = max - min;
        var radius = MathF.Max(size.X, MathF.Max(size.Y, size.Z)) * 0.5f;
        _sceneHost.ViewportControl.FocusOnBounds(center, radius <= 0.001f ? 1.0f : radius, 1.5f);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        if (propertyName != null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
