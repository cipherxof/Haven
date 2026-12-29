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
using Avalonia3DControl.Rendering;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Editors.Lighting;
using HavenStudio.Formats.Lit;
using HavenStudio.Editors.Navigation;
using Avalonia.Threading;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

public abstract record MapEntity(string DisplayName);
public sealed record NavigationEntity(NavigationPrimitive Primitive, Guid DocumentId) : MapEntity("Navigation");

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
    private readonly Func<PlacedModelReference, Vector3, string?> _updateRotation;
    private readonly Func<PlacedModelReference, uint, string?> _updateModelHash;
    private readonly Func<PlacedModelReference, uint?, string?> _updateCollisionReference;
    private readonly Action<PlacementEntity> _onTransformed;
    private string? _modelEditStatus;
    private string? _positionEditStatus;
    private string? _rotationEditStatus;
    private string? _collisionReferenceEditStatus;
    private bool _isVisible = true;
    private bool _isLocked;

    public PlacementEntity(
        PlacedModelReference placement,
        IReadOnlyList<Model3D> models,
        int index,
        string modelName,
        IReadOnlyList<ProjectModelOption> projectModels,
        IReadOnlyList<GeoReferenceOption> geoReferences,
        Func<PlacedModelReference, Vector3, string?> updatePosition,
        Func<PlacedModelReference, Vector3, string?> updateRotation,
        Func<PlacedModelReference, uint, string?> updateModelHash,
        Func<PlacedModelReference, uint?, string?> updateCollisionReference,
        Action<PlacementEntity> onTransformed)
        : base($"Placement {index} — {modelName}")
    {
        Index = index;
        ModelName = modelName;
        Placement = placement;
        Models = models;
        ProjectModels = projectModels;
        GeoReferences = geoReferences;
        _updatePosition = updatePosition;
        _updateRotation = updateRotation;
        _updateModelHash = updateModelHash;
        _updateCollisionReference = updateCollisionReference;
        _onTransformed = onTransformed;
    }

    public int Index { get; }
    public string ModelName { get; }
    public PlacedModelReference Placement { get; }
    public IReadOnlyList<Model3D> Models { get; }
    public IReadOnlyList<ProjectModelOption> ProjectModels { get; }
    public IReadOnlyList<GeoReferenceOption> GeoReferences { get; }

    /// <summary>Whether the map draws the object. Neither this nor the lock is saved.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set => SetView(ref _isVisible, value, nameof(IsVisible));
    }

    /// <summary>The pointer goes through a locked object, and it does not move.</summary>
    public bool IsLocked
    {
        get => _isLocked;
        set => SetView(ref _isLocked, value, nameof(IsLocked));
    }

    internal Action<PlacementEntity>? ViewChanged { get; init; }

    /// <summary>The part of the static collision that belongs to the object. Null outside a map.</summary>
    public ObjectShapeEntity? Shape { get; internal set; }

    private void SetView(ref bool field, bool value, string propertyName)
    {
        if (field != value)
        {
            field = value;
            OnPropertyChanged(propertyName);
            ViewChanged?.Invoke(this);
        }
    }

    public bool CanDuplicate => Placement.StandsOnPropertyChild ||
        Placement.Binding is { } binding &&
        (!binding.Site.IsNested ||
         binding.Site.Foreach != null && binding.ForeachRowIndex != null) &&
        (Placement.SourceEffect == null || binding.TransformSourceSite != null);
    public string DuplicateToolTip => Placement.StandsOnPropertyChild
        ? "Copy the marker of this object. The script places an object at every marker of its group."
        : CanDuplicate
        ? "Put a copy beside this object (Ctrl+D). Hold Alt while you drag to choose its place."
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

    /// <summary>In a command with a position, a missing direction is added.</summary>
    public bool CanEditRotation => Placement.Binding?.Site is { Editable: true } site
        ? site.Direction?.HasThreeLiteralComponents != false
        : Placement.SourceEffect is { } marker && GeoEffectLayout.CanRotate(marker);
    public string RotationEditMessage => _rotationEditStatus ??
        (CanEditRotation
            ? string.Empty
            : Placement.Binding?.Site.Editable == true
                ? "The rotation is calculated by the script. Edit it in Scripting."
                : "This object has no position of its own that it could turn around.");
    public bool HasRotationEditMessage => !string.IsNullOrWhiteSpace(RotationEditMessage);

    /// <summary>In degrees. The game stores steps of about 0.005°.</summary>
    public float RotationX
    {
        get => Angle.ToDegrees(Rotation.X);
        set => TryUpdateRotation(Rotation with { X = Angle.ToRadians(value) });
    }
    public float RotationY
    {
        get => Angle.ToDegrees(Rotation.Y);
        set => TryUpdateRotation(Rotation with { Y = Angle.ToRadians(value) });
    }
    public float RotationZ
    {
        get => Angle.ToDegrees(Rotation.Z);
        set => TryUpdateRotation(Rotation with { Z = Angle.ToRadians(value) });
    }
    private Vector3 Rotation => Placement.Rotation ?? Vector3.Zero;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <param name="rotation">In radians.</param>
    public bool TryUpdateRotation(Vector3 rotation)
    {
        // Leaving a field writes its rounded text back, which must not change anything.
        if (!CanEditRotation ||
            (Angle.ToDegrees(rotation.X), Angle.ToDegrees(rotation.Y), Angle.ToDegrees(rotation.Z)) ==
            (RotationX, RotationY, RotationZ))
        {
            return CanEditRotation;
        }
        _rotationEditStatus = _updateRotation(Placement, rotation);
        RefreshTransformFromSource();
        return _rotationEditStatus == null;
    }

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
            RefreshTransformFromSource();
            return true;
        }

        NotifyPositionChanged();
        return false;
    }

    /// <summary>Shows the object where the map data has it now.</summary>
    public void RefreshTransformFromSource()
    {
        foreach (var model in Models)
        {
            model.Position = Placement.Position ?? model.Position;
            model.Rotation = Rotation;
        }
        _onTransformed(this);
        NotifyPositionChanged();
        foreach (var name in (string[])
                 [
                     nameof(RotationX), nameof(RotationY), nameof(RotationZ), nameof(CanEditRotation),
                     nameof(RotationEditMessage), nameof(HasRotationEditMessage)
                 ])
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>Shows everything that undoing an edit can change.</summary>
    public void RefreshFromSource()
    {
        RefreshTransformFromSource();
        NotifyCollisionReferenceChanged();
        OnPropertyChanged(nameof(SelectedProjectModel));
        OnPropertyChanged(nameof(ModelHashText));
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
        bool Cameras = false,
        bool Lights = false,
        bool Navigation = false,
        ViewportShading Shading = ViewportShading.GameLighting);

    private readonly SceneHost _sceneHost;
    private readonly CollisionEditorViewModel _collisionEditor;
    private readonly GcxEditorViewModel _gcxEditor;
    private readonly MapOutlineGroup _stageModelsGroup;
    private readonly MapOutlineGroup _placementsGroup;
    private readonly MapOutlineGroup _collisionGroup;
    private readonly MapOutlineGroup _effectsGroup;
    private readonly MapOutlineGroup _camerasGroup;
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
    private string _addObjectStatus = string.Empty;
    private string _missingModelsStatus = string.Empty;
    private string _manipulationStatus = string.Empty;
    private bool _gameLightingEnabled;
    private bool _wireframeModels;
    private EditorMode _mode = EditorMode.Scene;
    private readonly Dictionary<EditorMode, ModeView> _modeViews = new()
    {
        [EditorMode.Scene] = new(Models: true, Placements: true),
        [EditorMode.Collision] = new(Models: true, Collision: true),
        [EditorMode.Lighting] = new(
            Models: true,
            Placements: true,
            Lights: true),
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
        NavigationEditor.RouteChanged += OnNavigationRouteChanged;
        NavigationEditor.PropertyChanged += OnNavigationEditorPropertyChanged;
        _stageModelsGroup = new(OutlineLayer.StageModels, "Stage models",
            () => VisualModelsVisible, value => VisualModelsVisible = value);
        _placementsGroup = new(OutlineLayer.Placements, "Placements",
            () => PlacementsVisible, value => PlacementsVisible = value);
        _collisionGroup = new(OutlineLayer.Collision, "Collision",
            () => CollisionVisible, value => CollisionVisible = value);
        _effectsGroup = new(OutlineLayer.Effects, "Effects",
            () => EffectsVisible, value => EffectsVisible = value);
        _camerasGroup = new(OutlineLayer.Cameras, "Cameras",
            () => CamerasVisible, value => CamerasVisible = value);
        _lightsGroup = new(OutlineLayer.Lights, "Lights",
            () => LightsVisible, value => LightsVisible = value);
        LookSettings = new StageLookEntity(this);
        _navigationGroup = new(OutlineLayer.Navigation, "Navigation",
            () => NavigationVisible, value => NavigationVisible = value);
        Outline =
        [
            _stageModelsGroup,
            _placementsGroup,
            _collisionGroup,
            _effectsGroup,
            _camerasGroup,
            _lightsGroup,
            _navigationGroup
        ];
        _history.Changed += OnHistoryChanged;
        _history.Follow = FollowObjects;
        _sceneHost.LayerChanged += OnLayerChanged;
        _collisionEditor.SelectionChanged += OnCollisionSelectionChanged;
        _collisionEditor.PropertyChanged += OnCollisionEditorPropertyChanged;
        _collisionEditor.EffectChanged += SynchronizePlacementsFromEffect;
        _gcxEditor.PropertyChanged += OnGcxEditorPropertyChanged;
        _gcxEditor.PlacementsReplaced += OnPlacementsReplaced;
        Shading = _modeViews[_mode].Shading;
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
        MultiSelectionEntity => true,
        CamoFacesEntity => false,
        LightEntity light => light.Models.Count > 0,
        CameraEntity => true,
        StageLookEntity => false,
        null when _selectedOutlineItem is StageModelEntity => true,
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
            // Before the view is remembered, so that the models that the camo view hides come back.
            LeaveCamoView();
            CloseCameraView();
            _collisionEditor.ClearHover();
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
            OnPropertyChanged(nameof(ToolPrompt));
        }
    }

    public bool IsSelectTool => _activeTool == MapTool.Select;
    public bool IsConnectTool => _activeTool == MapTool.ConnectNode;
    public bool IsRouteTool => _activeTool == MapTool.RouteTo;

    /// <summary>What a tool waits for. Null while no tool is active.</summary>
    public string? ToolPrompt => _activeTool switch
    {
        MapTool.ConnectNode =>
            $"Click a node to connect it to node {NavigationEditor.SelectedSlotText} with distance {NavigationEditor.Distance}. Esc to cancel",
        MapTool.RouteTo => $"Click a node to preview the route from node {NavigationEditor.SelectedSlotText}. Esc to cancel",
        _ => null
    };

    public ViewportShading Shading
    {
        get => _stageView switch
        {
            StageView.Textures => ViewportShading.Textures,
            StageView.Normals => ViewportShading.Normals,
            StageView.VertexColors => ViewportShading.VertexColors,
            StageView.Light => ViewportShading.Light,
            _ when _gameLightingEnabled => ViewportShading.GameLighting,
            _ when _wireframeModels => ViewportShading.Wireframe,
            _ => ViewportShading.Shaded
        };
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
            var isNewView = SetStageView(GetStageView(value));
            var isLit = value is ViewportShading.GameLighting or ViewportShading.Light;
            if (_gameLightingEnabled != isLit)
            {
                GameLightingEnabled = isLit;
            }
            else if (isNewView)
            {
                ApplyGameLighting();
            }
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
    public string Notice => new[] { _manipulationStatus, _addObjectStatus, NavigationEditor.Status, _missingModelsStatus }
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
            names.AddRange(Files?.UnsavedFiles.Select(path => path.FileName) ?? []);
            return names.Distinct().ToArray();
        }
    }
    public string AddObjectStatus => _addObjectStatus;
    public bool HasAddObjectStatus => !string.IsNullOrWhiteSpace(_addObjectStatus);
    public string ManipulationStatus => _manipulationStatus;
    public bool HasManipulationStatus => !string.IsNullOrWhiteSpace(_manipulationStatus);
    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public string? UndoDescription => _history.UndoDescription;
    public string? RedoDescription => _history.RedoDescription;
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
            if (value != (_stageView == StageView.Light))
            {
                SetStageView(StageView.Game);
            }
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

        var paths = FindLightFiles(snapshot, preferredStageStem);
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

    /// <summary>The files with the lights of a stage. The first one that is not for the sky has its sun.</summary>
    internal static IReadOnlyList<WorkspacePath> FindLightFiles(WorkspaceSnapshot snapshot, string? preferredStageStem)
    {
        var stage = NormalizeStageStem(preferredStageStem);
        return snapshot.WithExtension(".lt2")
            .Concat(snapshot.WithExtension(".lt3"))
            // Archives of updates have newer copies of the lights, and the game only uses the first one.
            .DistinctBy(file => (
                Path.GetDirectoryName(StageFolders.ToReleased(file.Path.PhysicalPath)), file.Name.ToLowerInvariant()))
            .OrderBy(file => LightDiscoveryRank(file.Name, stage))
            .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.Path)
            .ToList();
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
        // What was said about the last stage does not fit the next one.
        SetManipulationStatus(string.Empty);
        ReportAddObjectStatus(string.Empty);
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
        RefreshNavigationZones();
        RebuildNavigationLayer();
        OnPropertyChanged(nameof(HasNavigation));
        OnPropertyChanged(nameof(HasUnsavedNavigation));
        // Many stages have no navigation files, which only matters while editing navigation.
        if (IsNavigationMode || _navigation.Candidates.Count > 0)
        {
            SetManipulationStatus(_navigation.Status);
        }
    }

    private async void RebuildNavigationLayer()
    {
        RebuildNavigationGraph();
        long generation = Interlocked.Increment(ref _navigationBuildGeneration);
        bool showNv2 = _navigationShowNv2;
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
                var display = new List<Model3D>();
                var displayPicking = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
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
            Nv2Portal portal when _navigationShowNv2 && _nv2File?.SupportsPortalGeometry == true &&
                _nv2File.Bsps.Any(b => b.ChunkOffset == portal.BspChunkOffset && b.ChildType == 2) => [NavigationSceneBuilder.BuildSelectedPortals([portal])],
            Nv2Cell cell when _navigationShowNv2 && _nv2File?.SupportsPortalGeometry == true &&
                _nv2File.Bsps.Any(b => b.ChildType == 2 && b.Cells.Any(c => c.SourceOffset == cell.SourceOffset)) => [NavigationSceneBuilder.BuildSelectedPortals(cell.Portals)],
            _ => []
        };
        _sceneHost.ReplaceLayer(SceneLayer.NavigationSelection, _navigationSelectionModels);
        NavigationGraphChanged?.Invoke();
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
        if (_zonFile != null && _highlightedNavigationZone is { } zone)
        {
            FocusNavigationModels(NavigationEditorViewModel.NodeBoundsModels(_zonFile.Zones[zone.ZoneIndex].Nodes));
            return;
        }
        // The portals can reach much further than the movement graph, which would end up tiny.
        var nodes = _navigationGraph.Nodes
            .Where(node => node.IsShown)
            .Select(node => _zonFile!.Zones[node.ZoneIndex].Nodes[node.NodeIndex])
            .ToArray();
        FocusNavigationModels(nodes.Length > 0 ? NavigationEditorViewModel.NodeBoundsModels(nodes) : _navigationModels);
    }

    private string BuildNavigationSummary()
    {
        var parts = new List<string>(2);
        if (_zonFile != null)
        {
            parts.Add($"{_zonFileName}: {_zonFile.Zones.Count} zones, {NavigationCounts}");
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
        _missingModelsStatus = string.Empty;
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
        CamerasVisible,
        LightsVisible,
        NavigationVisible,
        Shading);

    private void ApplyModeView(ModeView view)
    {
        VisualModelsVisible = view.Models;
        PlacementsVisible = view.Placements;
        CollisionVisible = view.Collision;
        EffectsVisible = view.Effects;
        CamerasVisible = view.Cameras;
        LightsVisible = view.Lights;
        // Not the property: changing mode must leave the camera where it is.
        SetNavigationVisible(view.Navigation);
        Shading = view.Shading;
    }

    private void SetNavigationVisible(bool visible)
    {
        SetLayerVisible(SceneLayer.Navigation, visible);
        _sceneHost.SetLayerVisible(SceneLayer.NavigationSelection, visible);
        UpdateStageMute();
        NavigationGraphChanged?.Invoke();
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
        OnPropertyChanged(nameof(IsInspecting));
        OnPropertyChanged(nameof(InspectionView));
        OnPropertyChanged(nameof(HasFog));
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
        OnPropertyChanged(nameof(ToolPrompt));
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

    private void OnNavigationRouteChanged() => NavigationGraphChanged?.Invoke();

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

    public void AddLightGroup() => AddLightGroup(1, SpawnPosition);

    /// <param name="type">The kind of the group and its first light, see <see cref="HavenStudio.Formats.Lit.LitGroup"/>.</param>
    public void AddLightGroup(uint type, Vector3 center)
    {
        var session = PrimaryLightDocument;
        if (session == null || type == CharacterLightKind && !CanAddCharacterLight)
        {
            return;
        }
        var group = new HavenStudio.Formats.Lit.LitGroup
        {
            Type = type,
            BoundsMin = new Vector4(center - new Vector3(500), 0),
            BoundsMax = new Vector4(center + new Vector3(500), 0),
            Pad = type == CharacterLightKind ? GetNewLayer(session.Document, center) : 0
        };
        group.Lights.Add(CreateLight(group, session, center));
        group.FitCharacterLights();
        var index = session.Document.Groups.Count;
        SetSelectedEntity(null, null);
        _history.Execute(
            "add light group",
            () => ApplyLightStructureChange(session, () => session.Document.Groups.Insert(index, group)),
            () => ApplyLightStructureChange(session, () => session.Document.Groups.Remove(group)));
    }

    public void AddLightToSelectedGroup()
    {
        if (_selectedEntity is not LightEntity { Group: { } group, Light: not LitRawLight } entity)
        {
            return;
        }
        var light = CreateLight(group, entity.Session, entity.GetPosition() ?? SpawnPosition);
        var index = group.Lights.Count;
        var bounds = (group.BoundsMin, group.BoundsMax);
        SetSelectedEntity(null, null);
        _history.Execute(
            "add light",
            () => ApplyLightStructureChange(entity.Session, () =>
            {
                group.Lights.Insert(index, light);
                group.FitCharacterLights();
            }),
            () => ApplyLightStructureChange(entity.Session, () =>
            {
                group.Lights.Remove(light);
                (group.BoundsMin, group.BoundsMax) = bounds;
            }));
    }

    public void DeleteSelectedLight()
    {
        if (_selectedEntity is LightEntity entity)
        {
            DeleteLight(entity);
        }
    }

    private void DeleteLight(LightEntity entity)
    {
        if (entity is not { Group: { } group, Light: { } light })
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
        if (_selectedEntity is LightEntity { Group: not null } entity)
        {
            GrowLightBounds(entity);
        }
    }

    private void GrowLightBounds(LightEntity entity)
    {
        if (entity.GetPosition() is not { } position)
        {
            return;
        }
        var margin = MathF.Max(100f, entity.Light switch
        {
            HavenStudio.Formats.Lit.LitPointLight point => MathF.Max(point.Range, point.BoxRange),
            HavenStudio.Formats.Lit.LitLineLight line => line.Range,
            HavenStudio.Formats.Lit.LitBlackPoint blackPoint => blackPoint.Range,
            _ => 100f
        });
        GrowLightGroup(entity, position - new Vector3(margin), position + new Vector3(margin));
    }

    /// <summary>Makes the bounds of a light's group large enough for a box.</summary>
    public void GrowLightGroup(LightEntity entity, Vector3 min, Vector3 max)
    {
        if (entity.Group is not { } group || group.Contains(min) && group.Contains(max))
        {
            return;
        }
        var beforeMin = group.BoundsMin;
        var beforeMax = group.BoundsMax;
        var afterMin = new Vector4(Vector3.ComponentMin(group.BoundsMin.Xyz, min), group.BoundsMin.W);
        var afterMax = new Vector4(Vector3.ComponentMax(group.BoundsMax.Xyz, max), group.BoundsMax.W);
        _history.Execute(
            "grow light group bounds",
            () => ApplyLightBounds(entity, afterMin, afterMax),
            () => ApplyLightBounds(entity, beforeMin, beforeMax));
    }

    /// <param name="isBehind">Takes the collision face behind the front one.</param>
    public void SelectAt(Point point, OpenGL3DControl control, bool isBehind = false)
    {
        MapEntity? entity = isBehind && IsCollisionMode &&
            _collisionEditor.FindBehind(point, control) is { Prim: { } prim, GeoPrim: var face }
                ? new PrimEntity(prim, face)
                : PickEntityAt(point, control);
        if (entity == null)
        {
            // A click beside everything deselects collision. The camo view keeps its faces.
            if (IsCollisionMode && !IsCamoView)
            {
                ClearSelection();
            }
            return;
        }

        SelectEntity(entity);
    }

    /// <param name="isAddHeld">Adds to the selection, or takes out of it, instead of selecting anew.</param>
    /// <param name="isCopyHeld">A drag leaves everything where it is and moves a copy.</param>
    public void PointerPressed(
        Point point,
        OpenGL3DControl control,
        bool isShiftHeld = false,
        bool isAddHeld = false,
        bool isCopyHeld = false)
    {
        _isCopyDrag = isCopyHeld;
        if (TryStartSelectionBox(point, isShiftHeld, isAddHeld))
        {
            return;
        }
        // The connect and route tools read clicks as targets, so nothing may start moving.
        if (_activeTool != MapTool.Select)
        {
            _manipulationController.PointerPressed(point, null);
        }
        else if (GetGizmo(control) is { } gizmo && gizmo.HitTest(point) is var handle and not MapDragAxis.None)
        {
            _manipulationController.PointerPressed(
                point,
                CreateManipulationTarget(GetMovableSelection()),
                handle,
                gizmo.Rings.FirstOrDefault(ring => ring.Axis == handle));
        }
        else
        {
            _manipulationController.PointerPressed(
                point, CreateManipulationTarget(GetDragged(PickEntityAt(point, control))));
        }
        GizmoChanged?.Invoke();
    }

    /// <summary>Shows which collision face a click would select, while no button is held.</summary>
    public void HoverCollision(Point point, OpenGL3DControl control, bool isButtonHeld, bool isBehind = false)
    {
        if (IsCollisionMode && CollisionVisible && IsSelectTool && !isButtonHeld)
        {
            _collisionEditor.UpdateHover(point, control, isBehind);
        }
        else
        {
            _collisionEditor.ClearHover();
        }
    }

    /// <param name="isShiftHeld">Moves only up and down, or turns in large steps.</param>
    /// <param name="isSnapSwitched">Moves freely while moves go in steps, and in steps otherwise.</param>
    public void PointerMoved(Point point, OpenGL3DControl control, bool isShiftHeld, bool isSnapSwitched = false)
    {
        if (TryDragSelectionBox(point))
        {
            return;
        }
        if (!_manipulationController.IsPointerPressed)
        {
            HoverGizmo(GetGizmo(control)?.HitTest(point) ?? MapDragAxis.None);
        }
        if (_manipulationController.TryUpdate(point, control, isShiftHeld, out var update, GetDragStep(isSnapSwitched)))
        {
            ProcessDragUpdate(update);
            var lit = update.Target.Parts
                .Where(part => part.Entity is not (LightEntity or NavigationEntity or CameraEntity))
                .SelectMany(part => part.Models)
                .ToArray();
            if (lit.Length > 0)
            {
                RedrawMoved(lit);
            }
        }
    }

    public void PointerReleased(
        Point point, OpenGL3DControl control, bool isShiftHeld, bool isBehind = false, bool isSnapSwitched = false)
    {
        if (TryFinishSelectionBox(point, control))
        {
            return;
        }
        if (_manipulationController.TryUpdate(point, control, isShiftHeld, out var update, GetDragStep(isSnapSwitched)))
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
            SelectAt(point, control, isBehind);
            SetSpawnPoint(point, control);
            return;
        }
        if (!completion.IsDrag || completion.Target == null)
        {
            return;
        }

        var entity = (MapEntity)completion.Target.Entity;
        if (completion.Turn is { } turn)
        {
            FinishTurn(entity, completion.Target, turn);
            return;
        }
        if (_isCopyDrag && entity is not NavigationEntity)
        {
            _manipulationController.PreviewPosition(completion.Target, completion.StartPosition);
            DuplicateTask = DuplicateSelectedAsync(completion.EndPosition - completion.StartPosition);
            return;
        }
        if (entity is MultiSelectionEntity multi)
        {
            MoveTogether(multi, completion.Target, completion.EndPosition - completion.StartPosition);
            return;
        }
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
        if (entity is CameraEntity camera)
        {
            ChangeCamera(camera, $"move {camera.DisplayName.ToLowerInvariant()}", camera.Camera.MoveTo(completion.EndPosition));
            return;
        }
        if (entity is PlacementEntity { Placement: var placement } && !UsesEffectPosition(placement))
        {
            _history.CancelCoalesced();
            var problem = EditScript(
                $"move {entity.DisplayName}",
                placement,
                () => _gcxEditor.UpdatePlacementPosition(placement, completion.EndPosition));
            _manipulationController.PreviewPosition(completion.Target, placement.Position ?? completion.StartPosition);
            _placements.GetValueOrDefault(placement)?.RefreshTransformFromSource();
            SetManipulationStatus(problem ?? string.Empty);
            return;
        }
        if (entity is LightEntity { IsCharacterLight: true } characterLight)
        {
            // Undo has to bring back the bounds of the light and of its group too.
            _history.CancelCoalesced();
            WritePlaces("move light", [new(characterLight, completion.EndPosition)], []);
            SetManipulationStatus(string.Empty);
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
        _boxStart = null;
        SetSelectionBox(default);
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

    /// <summary>Makes one undo step of all edits until the group is completed.</summary>
    public EditHistory.Group GroupEdits(string description) => _history.BeginGroup(description);

    public void AddEffect() => AddEffect(SpawnPosition);

    /// <summary>Adds an effect and selects it. Nothing happens when the GEOM has no effects that can be changed.</summary>
    public void AddEffect(Vector3 position)
    {
        if (_collisionEditor.AddEffect(position) is not { } change)
        {
            return;
        }

        EffectsVisible = true;
        _history.RecordApplied(
            "add effect",
            () => _collisionEditor.RemoveEffect(change, change.PreviousSelection),
            () => _collisionEditor.RestoreEffect(change, change.Effect));
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (Files is { UnsavedFiles.Count: > 0 } files)
        {
            // Documents can be edited further after their file was replaced, so they are saved on top.
            await Task.Run(files.SaveEdits, cancellationToken);
            FilesChanged?.Invoke();
        }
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
            await session.SaveAsync(cancellationToken);
        }
        // A notice that asks for this save is answered now.
        ReportAddObjectStatus(string.Empty);
    }

    private MapEntity? PickEntityAt(Point point, OpenGL3DControl control)
    {
        // The movement graph is drawn over everything else.
        if (PickNavigationNode(point, control) is { } node)
        {
            return node;
        }
        if (PickSignAt(point, control) is { } sign)
        {
            return sign;
        }

        var pickModels = _sceneHost.GetLayerModels(SceneLayer.VisualModels)
            .Where(IsPickedObject)
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Collision).Where(model => model.Visible))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Effects).Where(model => model.Visible))
            // The box of a character light is large, and what is in it has to stay in reach.
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Lights).Where(model => model is { Visible: true, IsDecoration: false }))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Cameras).Where(model => model.Visible))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Navigation).Where(model => model.Visible && _navigationPicking.ContainsKey(model)))
            .ToList();

        return SelectionRaycaster.TryPickTriangle(point, control, pickModels, out var hit) ? EntityAt(hit) : null;
    }

    /// <summary>The signs of the map are seen through everything, so they can be clicked there, too.</summary>
    private MapEntity? PickSignAt(Point point, OpenGL3DControl control)
    {
        if (!SelectionRaycaster.TryGetPickRay(point, control, out var origin, out var direction))
        {
            return null;
        }
        var pin = _sceneHost.GetLayerModels(SceneLayer.Effects)
            .OfType<EffectMarker>()
            .Where(pin => pin.Visible)
            .Select(pin => (Pin: pin, Distance: pin.FindSign(origin, direction)))
            .OrderBy(hit => hit.Distance)
            .FirstOrDefault(hit => hit.Distance is { } distance && (!hit.Pin.IsReplacedByModel || IsCovered(distance)))
            .Pin;
        return pin == null ? null : EntityAt(new SelectionHit(pin, 0, 0));

        // From near, the sign is only there when something is in front of it.
        bool IsCovered(float distance) => SelectionRaycaster.TryPickPoint(
            point, control, _sceneHost.GetLayerModels(SceneLayer.VisualModels), out var surface) &&
            (surface - origin).Length < distance;
    }

    private MapEntity? EntityAt(SelectionHit hit)
    {
        if (_navigationPicking.TryGetValue(hit.Model, out var primitives) && hit.TriangleIndex >= 0 && hit.TriangleIndex < primitives.Count)
            return new NavigationEntity(primitives[hit.TriangleIndex], _navigation.Nv2!.Id);

        if (_sceneHost.TryGetPlacement(hit.Model, out var placement) &&
            _placements.TryGetValue(placement, out var placementEntity))
        {
            return placementEntity;
        }

        if (_lightByModel.TryGetValue(hit.Model, out var lightEntity))
        {
            return lightEntity;
        }

        if (_cameras.Find(camera => ReferenceEquals(camera.Marker, hit.Model)) is { } camera)
        {
            return camera;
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

    /// <summary>Adds a copy of an object at the same place and selects it.</summary>
    /// <returns>The copy, or null when there is none to show. <see cref="AddObjectStatus"/> says why.</returns>
    public async Task<PlacementEntity?> DuplicatePlacementAsync(
        PlacementEntity placement,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        CollisionEffectDuplicate? effectDuplicate = null;
        PlacementEntity? result = null;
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
                    effectDuplicate = _collisionEditor.DuplicateEffect(sourceEffect);
                }
                if (effectDuplicate != null && placement.Placement.StandsOnPropertyChild)
                {
                    await ShowCopyAtMarkerAsync(placement, effectDuplicate.Change, cancellationToken);
                    if (_selectedEntity is not PlacementEntity standing)
                    {
                        return null;
                    }
                    CopyShapes(placement.Placement, standing.Placement);
                    return standing;
                }

                var duplicate = await _gcxEditor.DuplicatePlacementAsync(
                    placement.Placement,
                    effectDuplicate?.Hash,
                    cancellationToken) ??
                    throw new InvalidOperationException("The script of this object is no longer open.");
                if (duplicate.Placement is not { } copy)
                {
                    _addObjectStatus = "The placement was duplicated, but the copy could not be resolved.";
                }
                else if (_placements.TryGetValue(copy, out var duplicateEntity))
                {
                    _addObjectStatus = string.Empty;
                    SelectPlacement(duplicateEntity);
                    result = duplicateEntity;
                }
                else
                {
                    _addObjectStatus = "The placement was duplicated, but its MDN could not be loaded from the workspace.";
                }
                var marker = effectDuplicate?.Change;
                RecordAdded(
                    $"duplicate {placement.ModelName}",
                    duplicate,
                    undo: () =>
                    {
                        if (marker != null)
                        {
                            _collisionEditor.RemoveEffect(marker, null);
                        }
                    },
                    redo: () =>
                    {
                        if (marker != null)
                        {
                            _collisionEditor.RestoreEffect(marker, null);
                        }
                    });
                if (result != null)
                {
                    CopyShapes(placement.Placement, result.Placement);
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
        finally
        {
            OnPropertyChanged(nameof(AddObjectStatus));
            OnPropertyChanged(nameof(HasAddObjectStatus));
            NotifyNoticeChanged();
        }
        return result;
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
        CloseCameraView();
        switch (_selectedEntity)
        {
            case CameraEntity camera:
                // The marker is tiny for a viewer who stands where the camera is.
                FocusOnModels([camera.Marker], CameraMarker.SmallestSize);
                break;
            case PlacementEntity placement:
                FocusOnModels(placement.Models);
                break;
            case BlockEntity block:
                _collisionEditor.FocusOnBlock(block.Block);
                break;
            case PrimEntity prim:
                _collisionEditor.FocusOnPrim(prim.Prim, prim.GeoPrim);
                break;
            case EffectEntity effect:
                _collisionEditor.FocusOnEffect(effect.Effect);
                break;
            case LightEntity light:
                FocusOnModels(light.Models);
                break;
            case MultiSelectionEntity multi:
                FocusOnModels(multi.Items.SelectMany(item => item switch
                {
                    PlacementEntity placement => placement.Models,
                    LightEntity light => light.Models,
                    EffectEntity effect => _collisionEditor.FindEffectModels(effect.Effect),
                    _ => []
                }).ToArray());
                break;
            case null when _selectedOutlineItem is StageModelEntity stageModel:
                FocusOnModels(stageModel.Models);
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
        NavigationEditor.RouteChanged -= OnNavigationRouteChanged;
        NavigationEditor.PropertyChanged -= OnNavigationEditorPropertyChanged;
        NavigationEditor.FilterChanged -= RebuildNavigationLayer;
        NavigationEditor.Dispose();
        _navigation.Dispose();
        _sceneHost.LayerChanged -= OnLayerChanged;
        _collisionEditor.SelectionChanged -= OnCollisionSelectionChanged;
        _collisionEditor.PropertyChanged -= OnCollisionEditorPropertyChanged;
        _collisionEditor.EffectChanged -= SynchronizePlacementsFromEffect;
        _gcxEditor.PropertyChanged -= OnGcxEditorPropertyChanged;
        _gcxEditor.PlacementsReplaced -= OnPlacementsReplaced;
        _history.Changed -= OnHistoryChanged;
        foreach (var session in _lightDocuments)
        {
            session.Changed -= OnLightDocumentChanged;
        }
        CancelLightingBake();
        _gameModeReading?.Cancel();
        _gameModelLoading?.Cancel();
        CancelManipulation();
    }

    private void ProcessDragUpdate(MapDragUpdate update)
    {
        var entity = (MapEntity)update.Target.Entity;
        if (update.IsTurn) return; // The whole turn is one edit on release.
        if (entity is NavigationEntity) return; // Ghost preview only; one atomic session edit on release.
        if (_isCopyDrag)
        {
            if (update.Started && entity is not MultiSelectionEntity)
            {
                SelectEntity(entity);
            }
            return; // The copy is made on release.
        }
        if (entity is MultiSelectionEntity) return; // All of it is written on release, as one edit.
        if (entity is CameraEntity)
        {
            // The script is written once, on release.
            if (update.Started)
            {
                SelectEntity(entity);
            }
            return;
        }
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
            case MultiSelectionEntity multi:
                return CreateTogetherTarget(multi);
            case NavigationEntity navigation when !navigation.Primitive.IsNv2 && _navigation.Zon is { } session && session.Id == navigation.DocumentId:
            {
                SelectEntity(navigation);
                var node = session.Document.Zones[navigation.Primitive.ZoneIndex].Nodes[navigation.Primitive.NodeIndex];
                return SelectedNavigationNode < 0 ? null : new MapManipulationTarget(navigation,
                    new Vector3(node.Position.X, node.Position.Y, node.Position.Z), []);
            }
            case PlacementEntity placement when
                placement.CanEditPosition && placement.Placement.Position is { } position:
            {
                var models = placement.Models.ToList();
                if (UsesEffectPosition(placement.Placement) &&
                    _collisionEditor.FindEffect(placement.Placement.SourceEffect!) is { } effect)
                {
                    models.AddRange(_collisionEditor.FindEffectModels(effect));
                }
                return new MapManipulationTarget(
                    placement, position, models, placement.Placement.Rotation ?? Vector3.Zero);
            }
            case EffectEntity effect:
            {
                var models = _collisionEditor.FindEffectModels(effect.Effect).ToList();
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
                        models,
                        new Vector3(effect.Effect.RotationX, effect.Effect.RotationY, effect.Effect.RotationZ));
            }
            case LightEntity light when light.CanEditPosition && light.GetPosition() is { } position:
                return new MapManipulationTarget(light, position, light.Models, light.Angles);
            case CameraEntity camera:
                return new MapManipulationTarget(
                    camera, camera.Camera.Position, [camera.Marker], camera.Camera.Rotation);
            default:
                return null;
        }
    }

    private bool TryApplyEntityPosition(MapEntity entity, Vector3 position, out string? error)
    {
        switch (entity)
        {
            case PlacementEntity { Placement.SourceEffect: { } marker }:
                if (!_collisionEditor.TrySetEffectPosition(marker, position))
                {
                    error = "The placement's GEOM effect is not loaded in the collision editor.";
                    return false;
                }
                error = null;
                return true;
            case EffectEntity effect:
                if (!_collisionEditor.TrySetEffectPosition(effect.Effect.Effect, position))
                {
                    error = "The selected GEOM effect is no longer loaded.";
                    return false;
                }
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
            CameraEntity camera => (Vector3)camera.Camera.Position,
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
            case CameraEntity camera:
                SelectCamera(camera);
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

    private static bool UsesEffectPosition(PlacedModelReference placement)
    {
        return placement.Binding?.Site.Editable != true && placement.SourceEffect != null;
    }

    /// <summary>Moves the objects that stand on a marker along with it.</summary>
    private void SynchronizePlacementsFromEffect(GeoEffect effect)
    {
        foreach (var (candidate, entity) in _placements)
        {
            if (!UsesEffectPosition(candidate) || !ReferenceEquals(candidate.SourceEffect, effect))
            {
                continue;
            }

            candidate.Position = new Vector3(effect.X, effect.Y, effect.Z);
            candidate.Rotation = new Vector3(effect.RotationX, effect.RotationY, effect.RotationZ);
            entity.RefreshTransformFromSource();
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
        catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException)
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
        (_selectedEntity as MultiSelectionEntity)?.Shared?.Refresh();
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
            case CameraEntity camera:
                SelectCamera(camera);
                break;
            case StageLookEntity look:
                _collisionEditor.ClearSelection();
                SetSelectedEntity(look, look);
                break;
            case NavigationOutlineItem navigation:
                _collisionEditor.ClearSelection();
                NavigationEditor.Selected = navigation;
                break;
            case LightFileOutline or LightGroupOutline or StageModelEntity or StageBranchOutline:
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

        if (_selectedEntity is not PlacementEntity and not LightEntity and not CameraEntity and not StageLookEntity
            and not MultiSelectionEntity)
        {
            SetSelectedEntity(null, null);
        }
    }

    private void SetSelectedEntity(MapEntity? entity, object? outlineItem)
    {
        var previousLights = SelectedTogether().OfType<LightEntity>().ToArray();
        _selectedEntity = entity;
        OutlineSelection();
        MarkSelectedCamera();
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
        OnPropertyChanged(nameof(SelectedOutlineItems));
        if (outlineItem is not NavigationOutlineItem && NavigationEditor.Selected != null)
        {
            NavigationEditor.Selected = null;
        }
        OnPropertyChanged(nameof(SelectedEntity));
        OnPropertyChanged(nameof(HasSelection));
        NotifyInspectorChanged();
        RefreshCamo();
        OnPropertyChanged(nameof(CanEditSelectedLightStructure));
        OnPropertyChanged(nameof(LightBoundsWarning));
        OnPropertyChanged(nameof(HasLightBoundsWarning));
        if (!previousLights.SequenceEqual(SelectedTogether().OfType<LightEntity>(), ReferenceEqualityComparer.Instance))
        {
            RebuildLightScene();
        }
    }

    private void OutlineSelection() => _sceneHost.OutlineModels(SelectedTogether()
        .SelectMany(entity => entity switch
        {
            PlacementEntity placement => placement.Models,
            // The first one is the pin, which shows by its colour that it is selected.
            EffectEntity effect => _collisionEditor.FindEffectModels(effect.Effect).Skip(1),
            _ => []
        })
        .ToArray());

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
        OnPropertyChanged(nameof(CanDeleteSelection));
        OnPropertyChanged(nameof(CanShowInScript));
        OnPropertyChanged(nameof(CanDuplicateSelection));
        OnPropertyChanged(nameof(CanCopySelection));
        OnPropertyChanged(nameof(CanPutOnGround));
        OnPropertyChanged(nameof(CanHideSelection));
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
        ReplaceChildren(_collisionGroup, _collisionEditor.Blocks);
        ApplyGameMode();
        OnPropertyChanged(nameof(SceneSummary));
        if (_selectedEntity is MultiSelectionEntity)
        {
            RebindMultiSelection(MultiSelectionKeys());
        }
    }

    private void RefreshPlacements()
    {
        if (!_areShapesKnown)
        {
            FindShapes();
        }
        var together = MultiSelectionKeys();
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
                : FindModelName(placement.ModelHash);
            var entity = new PlacementEntity(
                placement,
                models,
                index,
                name,
                projectModels,
                geoReferences,
                MovePlacement,
                RotatePlacement,
                (changed, hash) => EditScript(
                    "change model", changed, () => _gcxEditor.UpdatePlacementModelHashes([changed], hash).FirstOrDefault()),
                (changed, hash) => EditScript(
                    "change collision mesh", changed, () => _gcxEditor.UpdatePlacementCollisionReference(changed, hash)),
                transformed => RedrawMoved(transformed.Models))
            {
                IsVisible = !_hiddenObjects.Contains(placement),
                IsLocked = _lockedObjects.Contains(placement),
                ViewChanged = OnObjectViewChanged
            };
            entity.Shape = new ObjectShapeEntity(this, entity);
            _placements[placement] = entity;
            DrawIfVisible(entity);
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
        else if (together.Count > 0)
        {
            RebindMultiSelection(together);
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
        options.AddRange(_gcxEditor.SharedModels
            .Where(model => knownHashes.Add(model.Key))
            .Select(model => new ProjectModelOption(model.Key, $"{model.Value}  (0x{model.Key:X6})")));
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

    private string? MovePlacement(PlacedModelReference placement, Vector3 position) =>
        UsesEffectPosition(placement)
            ? EditEffect("move placement", placement.SourceEffect!, effect => effect.SetPosition(position.X, position.Y, position.Z))
            : EditScript("move placement", placement, () => _gcxEditor.UpdatePlacementPosition(placement, position));

    private string? RotatePlacement(PlacedModelReference placement, Vector3 rotation) =>
        UsesEffectPosition(placement)
            ? EditEffect("rotate placement", placement.SourceEffect!, effect => effect.SetRotation(rotation.X, rotation.Y, rotation.Z))
            : EditScript("rotate placement", placement, () => _gcxEditor.UpdatePlacementRotation(placement, rotation));

    /// <summary>Changes the command of an object as one undoable edit. Returns why it was not possible.</summary>
    private string? EditScript(string description, PlacedModelReference placement, Func<string?> edit) =>
        placement.Binding is { } binding
            ? EditScript(description, binding.Source, edit)
            : "The command that places this object was not found.";

    private string? EditScript(string description, ScriptSource source, Func<string?> edit)
    {
        var before = _gcxEditor.CaptureScript(source);
        if (edit() is { } error)
        {
            return error;
        }
        var after = _gcxEditor.CaptureScript(source);
        if (!after.Bytes.AsSpan().SequenceEqual(before.Bytes))
        {
            _history.RecordApplied(description, () => ReturnToScript(after, before), () => ReturnToScript(before, after));
        }
        return null;
    }

    private void ReturnToScript(ScriptState expected, ScriptState state)
    {
        _gcxEditor.RestoreScript(expected, state);
        foreach (var item in state.Placements)
        {
            if (_placements.TryGetValue(item.Placement, out var entity))
            {
                entity.RefreshFromSource();
            }
        }
    }

    /// <summary>Moves and turns an effect, with the objects that stand on it, as one undoable edit.</summary>
    /// <param name="rotation">In radians.</param>
    /// <returns>Why it was not possible.</returns>
    public string? TransformEffect(GeoEffect effect, Vector3? position, Vector3? rotation)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (!GeoEffectLayout.CanRotate(effect))
        {
            return "This effect has no position in the GEOM.";
        }
        return EditEffect("move effect", effect, viewModel =>
        {
            if (position is { } place)
            {
                viewModel.SetPosition(place.X, place.Y, place.Z);
            }
            if (rotation is { } angles)
            {
                viewModel.SetRotation(angles.X, angles.Y, angles.Z);
            }
        });
    }

    /// <summary>Changes the marker that objects stand on as one undoable edit. Returns why it was not possible.</summary>
    private string? EditEffect(string description, GeoEffect effect, Action<CollisionEffectViewModel> edit)
    {
        if (_collisionEditor.FindEffect(effect) is not { } viewModel)
        {
            return "The placement's GEOM effect is not loaded in the collision editor.";
        }
        var before = MarkerState.Of(effect);
        edit(viewModel);
        var after = MarkerState.Of(effect);
        if (after != before)
        {
            _history.RecordApplied(description, () => ReturnTo(before), () => ReturnTo(after));
        }
        return null;

        void ReturnTo(MarkerState state)
        {
            if (!ReferenceEquals(_collisionEditor.FindEffect(effect), viewModel))
            {
                throw new InvalidOperationException("The placement's GEOM effect is no longer loaded.");
            }
            viewModel.SetPosition(state.Position.X, state.Position.Y, state.Position.Z);
            viewModel.SetRotation(state.Rotation.X, state.Rotation.Y, state.Rotation.Z);
            _collisionEditor.SetEffectIndex(viewModel, state.Index);
        }
    }

    /// <param name="Index">Changes when a marker gets its first rotation.</param>
    private sealed record MarkerState(Vector3 Position, Vector3 Rotation, int Index)
    {
        public static MarkerState Of(GeoEffect effect) => new(
            new(effect.X, effect.Y, effect.Z),
            new(effect.RotationX, effect.RotationY, effect.RotationZ),
            effect.Index);
    }

    private string ResolveGeoReferenceName(uint hash)
    {
        if (_collisionMeshNames.TryGetValue(hash, out var model))
        {
            return model;
        }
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
        RefreshLookSettings();
        OnPropertyChanged(nameof(LightDocuments));
        OnPropertyChanged(nameof(PrimaryLightDocument));
        OnPropertyChanged(nameof(HasLights));
        OnPropertyChanged(nameof(InspectionViews));
        OnPropertyChanged(nameof(LightSummary));
        OnPropertyChanged(nameof(CanAddLightGroup));
        OnPropertyChanged(nameof(CanAddCharacterLight));
        ApplyGameLighting();
    }

    private void RefreshLightOutline()
    {
        var together = MultiSelectionKeys();
        _lightEntities.Clear();
        var files = new List<object>(_lightDocuments.Count + 1);
        if (LookSettings.IsAvailable)
        {
            files.Add(LookSettings);
        }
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
        if (together.Count > 0)
        {
            RebindMultiSelection(together);
        }
        RebuildLightScene();
        OnPropertyChanged(nameof(LightSummary));
    }

    private void RebuildLightScene()
    {
        var selected = SelectedTogether().OfType<LightEntity>().Append(_selectedEntity as LightEntity).ToArray();
        _lightByModel.Clear();
        var models = new List<Model3D>();
        foreach (var entity in _lightEntities)
        {
            var entityModels = LightSceneBuilder.BuildEntity(
                entity, selected.Any(other => ReferenceEquals(other, entity)));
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
        RebuildLightScene();
        // A script can take the sun from the light file.
        RefreshLookSettings();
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
        // A selected entity finds its light by number, and the numbers change here.
        var selected = SelectedTogether().Select(KeyOf).ToArray();
        var hasLights = selected.OfType<LitLight>().Any();
        if (hasLights)
        {
            SetSelectedEntity(null, null);
        }
        mutation();
        RefreshLightOutline();
        session.MarkDirty();
        if (hasLights)
        {
            RebindMultiSelection(selected);
        }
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

    private LitLight CreateLight(LitGroup group, LitDocumentSession session, Vector3 position) =>
        group.Kind == CharacterLightKind
            ? CreateCharacterLight(position)
            : CreateDefaultLight(group.Type, session, position);

    private static HavenStudio.Formats.Lit.LitLight CreateDefaultLight(
        uint type,
        LitDocumentSession session,
        Vector3 position)
    {
        var document = session.Document;
        var prefixed = document.Variant == HavenStudio.Formats.Lit.LitVariant.Prefixed;
        // In prefixed files the fourth byte is how strong the light is, and zero is no light.
        var color = prefixed ? document.Color with { A = Math.Max((byte)1, document.Color.A) } : document.Color;
        HavenStudio.Formats.Lit.LitLight light = HavenStudio.Formats.Lit.LitGroup.GetKind(type) switch
        {
            1 => new HavenStudio.Formats.Lit.LitPointLight
            {
                Point = new Vector4(position, 0),
                Color = color,
                Range = prefixed ? 1000 : 500,
                BoxRange = 1000
            },
            2 => new HavenStudio.Formats.Lit.LitSpotLight
            {
                BoundsMin = new Vector4(position - new Vector3(500), 0),
                BoundsMax = new Vector4(position + new Vector3(500), 0),
                Point = new Vector4(position, 0),
                Direction = new Vector4(0, -1, 0, 0),
                Color = color,
                Umbra = 0.9f,
                Penumbra = 0.7f,
                Range = 500
            },
            4 => new HavenStudio.Formats.Lit.LitLineLight
            {
                BoundsMin = new Vector4(position - new Vector3(500), 0),
                BoundsMax = new Vector4(position + new Vector3(500), 0),
                Point = new Vector4(position, 0),
                Direction = new Vector4(Vector3.UnitY, prefixed ? 0 : 500),
                Length = 500,
                Color = color,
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
                Color = color,
                Ambient = document.Ambient,
                Force = 1
            },
            _ => throw new InvalidOperationException($"Cannot create an editable light for group type {type}.")
        };
        light.VariantExtra = new byte[HavenStudio.Formats.Lit.LitFile.GetVariantExtraSize(light, document.Variant)];
        if (prefixed)
        {
            light.Flag = HavenStudio.Formats.Lit.LitLight.FlagStage;
        }
        return light;
    }

    private static string LightTypeName(uint type) => HavenStudio.Formats.Lit.LitGroup.GetKind(type) switch
    {
        1 => "point",
        2 => "spot",
        4 => "line",
        8 or 16 => "black point",
        32 => "parallel",
        64 => "character",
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
            RefreshPlacements();
            RefreshCameras();
            RefreshStageModels();
            RefreshPolygons();
            RefreshGameModes();
            ApplyGameLighting();
        }
        NotifyLayerVisibility(layer);
    }

    /// <summary>The steps of the history belong to the objects from before.</summary>
    private void OnPlacementsReplaced()
    {
        CancelManipulation();
        _history.Clear();
        _areShapesKnown = false;
        _hiddenObjects.Clear();
        _lockedObjects.Clear();
    }

    private void OnCollisionEditorPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(CollisionEditorViewModel.BlockSummary))
        {
            RefreshCollisionOutline();
            if (!_isChangingShapes)
            {
                RefreshPlacements();
            }
        }
        else if (eventArgs.PropertyName == nameof(CollisionEditorViewModel.GeomFile))
        {
            LeaveCamoView();
            CancelManipulation();
            _history.Clear();
            _areShapesKnown = false;
            NavigationEditor.NotifySourceChanged();
        }
    }

    private void OnGcxEditorPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(GcxEditorViewModel.StageScript))
        {
            RefreshCameras();
            RefreshStageModels();
            RefreshPolygons();
            RefreshGameModes();
            ApplyGameLighting();
            return;
        }
        if (eventArgs.PropertyName == nameof(GcxEditorViewModel.SharedModels))
        {
            RefreshPlacements();
            RefreshMissingModels();
            return;
        }
        if (eventArgs.PropertyName == nameof(GcxEditorViewModel.MissingModels))
        {
            RefreshMissingModels();
            return;
        }
        if (eventArgs.PropertyName != nameof(GcxEditorViewModel.HasDocument))
        {
            return;
        }

        CancelManipulation();
        CloseCameraView();
        if (_selectedEntity is CameraEntity)
        {
            SetSelectedEntity(null, null);
        }
        RefreshCameras();
        _history.Clear();
        _spawnPosition = null;
        _missingModelsStatus = string.Empty;
        NotifyNoticeChanged();
        ApplyGameLighting();
    }

    /// <summary>Models that every stage shares are in another stage, which only the game folder leads to.</summary>
    private void RefreshMissingModels()
    {
        _missingModelsStatus = string.IsNullOrEmpty(SettingsStore.Current.GameDirectory)
            ? _gcxEditor.MissingModels.Count switch
            {
                0 => string.Empty,
                1 => "One model of the script is not in this stage. Choose the game folder in Preferences to show models that all stages share.",
                var count => $"{count} models of the script are not in this stage. Choose the game folder in Preferences to show models that all stages share."
            }
            : string.Empty;
        NotifyNoticeChanged();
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
            SceneLayer.Cameras => nameof(CamerasVisible),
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
        var sceneLighting = GcxSystemLightParser.Parse(CurrentLook.Commands);
        var samples = new Dictionary<PlacedModelReference, SampledLighting>(ReferenceEqualityComparer.Instance);
        var stageModels = new List<(Model3D Model, LightVertexBaker.SpatialBakeInput Input)>();
        var usesStageLook = UsesStageLook;
        if (!usesStageLook)
        {
            SetStageLook(ShowsUnlitPart ? new StageLook() : null);
        }
        foreach (var model in _sceneHost.GetLayerModels(SceneLayer.VisualModels))
        {
            if (ShowsUnlitPart)
            {
                // The baked light has the painted colors in it, but darkened by the ambient light.
                model.StageMesh?.SetLight(null);
            }
            if (!_gameLightingEnabled || primary == null || (usesStageLook && model.StageMesh != null))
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

        var stageMeshes = usesStageLook
            ? _sceneHost.GetLayerModels(SceneLayer.VisualModels).Where(model => model.StageMesh != null).ToArray()
            : [];
        if (stageMeshes.Length > 0)
        {
            StartStageLook(stageMeshes);
            _sceneHost.ViewportControl.RequestNextFrameRendering();
            return;
        }
        if (!_gameLightingEnabled || primary == null || stageModels.Count == 0)
        {
            _lightingUpdateTask = Task.CompletedTask;
            _sceneHost.ViewportControl.RequestNextFrameRendering();
            return;
        }

        var lightingSnapshot = primary.Document.Clone();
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

    /// <summary>Draws models at their new place, in the light that they have there.</summary>
    private void RedrawMoved(IReadOnlyCollection<Model3D> models)
    {
        if (UsesStageLook && models.Any(model => model.StageMesh != null))
        {
            LightMovedModels(models);
        }
        else if (_gameLightingEnabled && PrimaryLightDocument != null)
        {
            foreach (var model in models)
            {
                LightVertexBaker.Apply(
                    model,
                    LightSampler.Sample(
                        PrimaryLightDocument.Document,
                        model.Position,
                        GcxSystemLightParser.Parse(CurrentLook.Commands)));
            }
        }
        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    private void FocusOnModels(IReadOnlyList<Model3D> models, float smallestRadius = 1)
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
        _sceneHost.ViewportControl.FocusOnBounds(center, MathF.Max(radius, smallestRadius), 1.5f);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        if (propertyName != null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
