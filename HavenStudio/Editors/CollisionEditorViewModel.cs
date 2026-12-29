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
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;
using OpenTK.Mathematics;
using Serilog;

namespace HavenStudio.Editors;

public sealed record CollisionFlagFilterOption(ulong? Flag, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record CollisionEffectStructureChange(
    CollisionEffectViewModel Effect,
    CollisionEffectViewModel? Parent,
    int Index,
    CollisionEffectViewModel? PreviousSelection);

public sealed record CollisionEffectDuplicate(
    CollisionEffectStructureChange Change,
    uint Hash);

public sealed class CollisionEditorViewModel : INotifyPropertyChanged
{
    private static readonly ILogger Log = Serilog.Log.ForContext<CollisionEditorViewModel>();

    private readonly SceneHost _sceneHost;
    private readonly GeomDocumentSession _documentSession;
    private readonly CollisionSceneController _sceneController;
    private readonly Dictionary<CollisionPrimViewModel, CollisionCategory> _primCategories = new();
    private readonly HashSet<CollisionCategory> _hiddenCategories = [];
    private bool _isChangingLegend;
    private GeoEffectChunkLayout? _effectLayout;
    private CollisionBlockViewModel? _selectedBlock;
    private CollisionPrimViewModel? _selectedPrim;
    private CollisionGeoPrimViewModel? _selectedGeoPrim;
    private CollisionEffectViewModel? _selectedEffect;
    private object? _selectedTreeItem;
    private string _blockFilterText = string.Empty;
    private string _effectFilterText = string.Empty;
    private bool _showAllEffects;
    private bool _wireframeMode;
    private bool _showEdges = true;
    private CollisionFlagFilterOption _selectedCollisionFlagFilter;

    public CollisionEditorViewModel(SceneHost sceneHost)
    {
        _sceneHost = sceneHost ?? throw new ArgumentNullException(nameof(sceneHost));
        _documentSession = new GeomDocumentSession();
        _sceneController = new CollisionSceneController(sceneHost);
        var flagFilters = new List<CollisionFlagFilterOption>
        {
            new(null, "All collision flags"),
            new(0, "No flags (0x0)")
        };
        flagFilters.AddRange(GeoCollisionAttributes.Definitions.Select(definition =>
            new CollisionFlagFilterOption(
                definition.Flag,
                $"{definition.DisplayName} (0x{definition.Flag:X})")));
        CollisionFlagFilters = flagFilters;
        _selectedCollisionFlagFilter = flagFilters[0];
    }

    public ObservableCollection<CollisionBlockViewModel> Blocks { get; } = [];
    public ObservableCollection<CollisionBlockViewModel> FilteredBlocks { get; } = [];
    public ObservableCollection<CollisionPrimViewModel> Prims { get; } = [];
    public ObservableCollection<CollisionEffectViewModel> Effects { get; } = [];
    public ObservableCollection<CollisionEffectViewModel> FilteredEffects { get; } = [];
    public IReadOnlyList<CollisionFlagFilterOption> CollisionFlagFilters { get; }

    /// <summary>The kinds of collision that have polygons, in the order in which they claim a surface.</summary>
    public ObservableCollection<CollisionLegendEntry> Legend { get; } = [];

    public string GeomFileName => _documentSession.CurrentPath?.FileName ?? "No GEOM loaded";
    public string GeomPath => _documentSession.CurrentPath?.ToLegacyString() ?? string.Empty;
    public string BlockSummary => $"Blocks: {Blocks.Count} | Effects: {CountEffects(Effects)}";
    public bool HasGeomLoaded => _documentSession.HasDocument;
    public GeomFile? GeomFile => _documentSession.Document;
    public WorkspacePath? GeomWorkspacePath => _documentSession.CurrentPath;
    public IWorkspaceCatalog? GeomWorkspace => _documentSession.Workspace;
    public bool IsDirty => _documentSession.IsDirty;
    /// <summary>The GEOM is being written on another thread, which changes the offsets in it.</summary>
    public bool IsSaving { get; private set; }
    /// <summary>The hash of the file's contents when it was read or saved here last.</summary>
    public byte[]? SavedHash => _documentSession.SavedHash;
    public bool HasSelectedBlock => _selectedBlock != null;
    public bool HasSelectedPrim => _selectedPrim != null;
    public bool HasSelectedGeoPrim => _selectedGeoPrim != null;
    public bool HasSelectedEffect => _selectedEffect != null;
    public bool CanAddEffect => _effectLayout != null;
    public bool CanDeleteEffect => _selectedEffect != null && _effectLayout != null;
    public bool ShowBlockEditor => _selectedEffect == null && _selectedPrim == null && _selectedBlock != null;
    public bool ShowPrimEditor => _selectedEffect == null && _selectedPrim != null;
    public bool ShowEffectEditor => _selectedEffect != null;
    public bool ShowGeoPrimEditor => _selectedGeoPrim != null;

    public object? SelectedTreeItem
    {
        get => _selectedTreeItem;
        set
        {
            if (ReferenceEquals(_selectedTreeItem, value))
            {
                return;
            }
            _selectedTreeItem = value;
            OnPropertyChanged();
        }
    }

    public string BlockFilterText
    {
        get => _blockFilterText;
        set
        {
            value ??= string.Empty;
            if (_blockFilterText == value)
            {
                return;
            }
            _blockFilterText = value;
            ApplyBlockFilter();
            OnPropertyChanged();
        }
    }

    public string EffectFilterText
    {
        get => _effectFilterText;
        set
        {
            value ??= string.Empty;
            if (_effectFilterText == value)
            {
                return;
            }
            _effectFilterText = value;
            ApplyEffectFilter();
            OnPropertyChanged();
        }
    }

    public bool ShowAllEffects
    {
        get => _showAllEffects;
        set
        {
            if (_showAllEffects == value)
            {
                return;
            }
            _showAllEffects = value;
            OnPropertyChanged();
            _sceneController.UpdateEffectVisibility();
        }
    }

    public bool WireframeMode
    {
        get => _wireframeMode;
        set
        {
            if (_wireframeMode == value)
            {
                return;
            }
            _wireframeMode = value;
            OnPropertyChanged();
            _sceneHost.SetLayerRenderMode(
                SceneLayer.Collision,
                value ? Avalonia3DControl.Materials.RenderMode.Line : null);
        }
    }

    /// <summary>Outlines every polygon, so that neighbours of the same colour can be told apart.</summary>
    public bool ShowEdges
    {
        get => _showEdges;
        set
        {
            if (_showEdges == value)
            {
                return;
            }
            _showEdges = value;
            _sceneController.SetShowEdges(value);
            OnPropertyChanged();
        }
    }

    public CollisionFlagFilterOption SelectedCollisionFlagFilter
    {
        get => _selectedCollisionFlagFilter;
        set
        {
            if (value == null || Equals(_selectedCollisionFlagFilter, value))
            {
                return;
            }

            _selectedCollisionFlagFilter = value;
            ClearHover();
            _sceneController.SetAttributeFilter(value.Flag);
            OnPropertyChanged();
            ClearSelectionIfHidden();
        }
    }

    /// <summary>Shows only one kind of collision. Shows all kinds again if it already was the only one.</summary>
    public void ShowOnly(CollisionLegendEntry entry)
    {
        var isAlone = Legend.All(other => other.IsShown == (other == entry));
        ChangeLegend(() =>
        {
            foreach (var other in Legend)
            {
                other.IsShown = isAlone || other == entry;
            }
        });
    }

    public CollisionBlockViewModel? SelectedBlock
    {
        get => _selectedBlock;
        set => ApplyCollisionSelection(value, null, null);
    }

    public CollisionPrimViewModel? SelectedPrim
    {
        get => _selectedPrim;
        set
        {
            var block = value?.ParentBlock ?? _selectedBlock;
            ApplyCollisionSelection(block, value, null);
        }
    }

    public CollisionGeoPrimViewModel? SelectedGeoPrim
    {
        get => _selectedGeoPrim;
        set
        {
            var prim = value?.ParentPrim ?? _selectedPrim;
            var block = prim?.ParentBlock ?? _selectedBlock;
            ApplyCollisionSelection(block, prim, value);
        }
    }

    public CollisionEffectViewModel? SelectedEffect
    {
        get => _selectedEffect;
        set
        {
            if (ReferenceEquals(_selectedEffect, value) && (value == null || _selectedBlock == null))
            {
                return;
            }

            _selectedEffect = value;
            if (value != null)
            {
                ClearCollisionSelectionFields();
                EnsureEffectSelectionVisible(value);
            }
            PublishSelection();
        }
    }

    public event Action? SelectionChanged;
    /// <summary>Raised when the lines that are drawn around collision may have changed.</summary>
    public event Action? HighlightChanged;

    public CollisionHover? Hover { get; private set; }

    /// <summary>The lines around the selected primitive.</summary>
    public IReadOnlyList<(Vector3 Start, Vector3 End)> SelectedPrimOutline =>
        _selectedPrim == null ? [] : _sceneController.FindOutline(_selectedPrim);

    /// <summary>The lines around the selected polygon.</summary>
    public IReadOnlyList<(Vector3 Start, Vector3 End)> SelectedFaceOutline =>
        _selectedPrim == null || _selectedGeoPrim == null
            ? []
            : _sceneController.FindOutline(_selectedPrim, _selectedGeoPrim);
    /// <summary>Raised when a marker was moved, turned, shown or hidden.</summary>
    public event Action<GeoEffect>? EffectChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetWorkspace(IWorkspaceCatalog workspace)
    {
        _documentSession.SetWorkspace(workspace);
    }

    public Task LoadFromFilePathAsync(string? geomPath)
    {
        return LoadAsync(string.IsNullOrWhiteSpace(geomPath) ? null : WorkspacePath.Physical(geomPath));
    }

    public Task LoadFromWorkspacePathAsync(WorkspacePath? geomPath)
    {
        return LoadAsync(geomPath);
    }

    public void Save()
    {
        SaveAsync().GetAwaiter().GetResult();
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        RebuildEffectChunk();
        IsSaving = true;
        try
        {
            if (await _documentSession.SaveAsync(cancellationToken))
            {
                OnPropertyChanged(nameof(IsDirty));
            }
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>The contents of the GEOM file with all edits.</summary>
    public byte[] CopyDocument()
    {
        var geometry = _documentSession.Document ?? throw new InvalidOperationException("No GEOM is open.");
        RebuildEffectChunk();
        using var stream = new MemoryStream();
        geometry.Save(stream, geometry.Reader.Endianness);
        return stream.ToArray();
    }

    public void Clear()
    {
        _effectLayout = null;
        _documentSession.Unload();
        Blocks.Clear();
        FilteredBlocks.Clear();
        Prims.Clear();
        Effects.Clear();
        FilteredEffects.Clear();
        Legend.Clear();
        _primCategories.Clear();
        ClearHover();
        ClearSelectionFields();
        _sceneController.Clear();
        NotifyDocumentChanged();
        PublishSelection();
    }

    /// <summary>
    /// Which of the faces under the pointer a click takes: the front one, or with <paramref name="isBehind"/> the one
    /// behind the selected one. Repeated, that goes through all of them and starts over.
    /// </summary>
    public static int ChooseSurface(
        IReadOnlyList<CollisionSceneSelection> surfaces,
        CollisionPrimViewModel? selectedPrim,
        CollisionGeoPrimViewModel? selectedGeoPrim,
        bool isBehind)
    {
        if (!isBehind)
        {
            return 0;
        }

        for (var index = 0; selectedPrim != null && index < surfaces.Count; index++)
        {
            if (surfaces[index].Prim == selectedPrim && surfaces[index].GeoPrim == selectedGeoPrim)
            {
                return (index + 1) % surfaces.Count;
            }
        }
        return Math.Min(1, surfaces.Count - 1);
    }

    /// <summary>The face behind the front one or the selected one under a point.</summary>
    public CollisionSceneSelection? FindBehind(Point point, OpenGL3DControl control)
    {
        var surfaces = _sceneController.FindSurfaces(point, control);
        return surfaces.Count == 0
            ? null
            : surfaces[ChooseSurface(surfaces, _selectedPrim, _selectedGeoPrim, isBehind: true)];
    }

    public void UpdateHover(Point point, OpenGL3DControl control, bool isBehind = false)
    {
        var surfaces = _sceneController.FindSurfaces(point, control);
        var index = surfaces.Count == 0 ? -1 : ChooseSurface(surfaces, _selectedPrim, _selectedGeoPrim, isBehind);
        if (index < 0 || surfaces[index] is not { Block: { } block, Prim: { } prim } surface)
        {
            ClearHover();
            return;
        }

        var category = CollisionCategory.Of(prim.Prim.Attribute);
        var flags = GeoCollisionAttributes.Definitions
            .Where(definition => (prim.Prim.Attribute & definition.Flag) != 0)
            .Select(definition => definition.DisplayName)
            .ToArray();
        // More than a few names would make the label wider than what it describes.
        const int shownFlags = 4;
        var flagNames = flags.Length == 0 ? "No flags" : string.Join(" · ", flags.Take(shownFlags));
        if (flags.Length > shownFlags)
        {
            flagNames += $"  +{flags.Length - shownFlags} more";
        }
        var source = string.Join(" · ", new[] { block.DisplayName, prim.ShortName, surface.GeoPrim?.ShortName }.OfType<string>());
        // Some of them may be copies of this face, which several blocks store.
        if (surfaces.Count > 1)
        {
            source += $"   +{surfaces.Count - 1} here (Alt+click)";
        }

        Hover = new CollisionHover(
            surface,
            _sceneController.FindOutline(prim, surface.GeoPrim),
            point,
            CollisionLegendEntry.BrushOf(category),
            category.Name,
            flagNames,
            source);
        HighlightChanged?.Invoke();
    }

    public void ClearHover()
    {
        if (Hover != null)
        {
            Hover = null;
            HighlightChanged?.Invoke();
        }
    }

    public void SelectAt(Point point, OpenGL3DControl control)
    {
        if (_sceneController.TryPick(point, control, out var selection))
        {
            Select(selection);
        }
        else
        {
            ClearSelection();
        }
    }

    public bool TryResolveHit(SelectionHit hit, out CollisionSceneSelection selection)
    {
        return _sceneController.TryResolveHit(hit, out selection);
    }

    public void Select(CollisionSceneSelection selection)
    {
        if (selection.Effect != null)
        {
            SelectedEffect = selection.Effect;
            return;
        }
        ApplyCollisionSelection(selection.Block, selection.Prim, selection.GeoPrim);
    }

    public void ClearSelection()
    {
        if (_selectedBlock == null && _selectedPrim == null && _selectedGeoPrim == null && _selectedEffect == null)
        {
            return;
        }
        ClearSelectionFields();
        PublishSelection();
    }

    public void SetAllBlocksVisible(bool isVisible)
    {
        foreach (var block in Blocks)
        {
            block.IsVisible = isVisible;
        }
    }

    public bool CanHideSelection => _selectedPrim != null || _selectedBlock != null;

    /// <summary>Takes the selected primitive, or block, out of the view. Nothing in the file changes.</summary>
    public void HideSelected()
    {
        if (_selectedPrim is { } prim)
        {
            prim.IsVisible = false;
        }
        else if (_selectedBlock is { } block)
        {
            block.IsVisible = false;
        }
    }

    /// <summary>Shows only the selected primitive, or block.</summary>
    public void IsolateSelected()
    {
        var selectedPrim = _selectedPrim;
        var selectedBlock = selectedPrim?.ParentBlock ?? _selectedBlock;
        if (selectedBlock == null)
        {
            return;
        }

        foreach (var block in Blocks.Where(block => block != selectedBlock))
        {
            block.IsVisible = false;
        }
        if (selectedPrim != null)
        {
            foreach (var prim in selectedBlock.Prims.Where(prim => prim != selectedPrim))
            {
                prim.IsVisible = false;
            }
        }
    }

    /// <summary>Shows all collision again, whatever hid it.</summary>
    public void ShowAll()
    {
        foreach (var block in Blocks)
        {
            block.ShowAll();
        }
        _hiddenCategories.Clear();
        ChangeLegend(() =>
        {
            foreach (var entry in Legend)
            {
                entry.IsShown = true;
            }
        });
        SelectedCollisionFlagFilter = CollisionFlagFilters[0];
    }

    public void SetAllEffectsVisible(bool isVisible)
    {
        foreach (var effect in TreeTraversal.Flatten(Effects, effect => effect.Children))
        {
            effect.IsVisible = isVisible;
        }
        _sceneController.UpdateEffectVisibility();
    }

    /// <summary>Leaves out effects that are not for the chosen game mode, whatever the user shows or hides.</summary>
    public void LeaveOutEffects(IReadOnlySet<GeoEffect> others)
    {
        ArgumentNullException.ThrowIfNull(others);
        foreach (var effect in TreeTraversal.Flatten(Effects, effect => effect.Children))
        {
            effect.IsInMode = !others.Contains(effect.Effect);
        }
        _sceneController.UpdateEffectVisibility();
    }

    /// <summary>Shows what the game shows at the markers. Their pins are only there from afar.</summary>
    public void SetGameModels(EffectModelSet models)
    {
        _sceneController.SetGameModels(models, Effects);
        _sceneController.SetSelection(_selectedBlock, _selectedPrim, _selectedGeoPrim, _selectedEffect);
    }

    public void SetSigns(IReadOnlyDictionary<uint, MapObjective> signs) => _sceneController.SetSigns(signs);

    public void SetPainter(ICollisionPainter? painter) => _sceneController.SetPainter(painter);
    public void Repaint() => _sceneController.Repaint();
    public void PaintAfter(Action changes) => _sceneController.PaintAfter(changes);

    /// <summary>False for blocks that hold only records without vertices, which are not drawn.</summary>
    public bool HasBlockMesh(CollisionBlockViewModel block) => _sceneController.HasBlockModel(block);

    public Avalonia3DControl.Core.Models.Model3D? FindBlockModel(CollisionBlockViewModel block) => _sceneController.FindBlockModel(block);

    public void FocusOnBlock(CollisionBlockViewModel block) => _sceneController.FocusOnBlock(block);

    public void FocusOnPrim(CollisionPrimViewModel prim, CollisionGeoPrimViewModel? geoPrim = null) =>
        _sceneController.FocusOnPrim(prim, geoPrim);

    public void FocusOnEffect(CollisionEffectViewModel effect) => _sceneController.FocusOnEffect(effect);

    /// <summary>What stands for an effect in the viewport: its pin first, and then what the game shows there.</summary>
    public IReadOnlyList<Model3D> FindEffectModels(CollisionEffectViewModel effect) =>
        _sceneController.FindEffectModels(effect);

    public void SnapSelectedEffectToCamera()
    {
        if (_selectedEffect == null)
        {
            return;
        }
        var position = _sceneHost.Scene.Camera.Position;
        _selectedEffect.SetPosition(position.X, position.Y, position.Z);
    }

    /// <param name="name">The name that a script uses for it. An effect without one can get it later.</param>
    public CollisionEffectStructureChange? AddEffect(Vector3 position, uint name = 0)
    {
        var geometry = _documentSession.Document;
        if (geometry == null || _effectLayout == null)
        {
            return null;
        }

        var effect = new GeoEffect
        {
            Name = unchecked((int)name),
            Index = 2,
            X = position.X,
            Y = position.Y,
            Z = position.Z,
            W = 1f
        };
        var viewModel = BuildEffectViewModel(effect, null);
        var change = new CollisionEffectStructureChange(
            viewModel,
            null,
            Effects.Count,
            _selectedEffect);
        RestoreEffect(change, viewModel);
        return change;
    }

    /// <summary>Deletes an effect with its children. Returns null when the GEOM has no effects that can be changed.</summary>
    public CollisionEffectStructureChange? DeleteEffect(CollisionEffectViewModel effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (_documentSession.Document == null || _effectLayout == null)
        {
            return null;
        }

        var index = effect.Parent == null
            ? Effects.IndexOf(effect)
            : effect.Parent.Children.IndexOf(effect);
        if (index < 0)
        {
            throw new InvalidOperationException("The selected effect is no longer in the GEOM hierarchy.");
        }

        var change = new CollisionEffectStructureChange(effect, effect.Parent, index, _selectedEffect);
        RemoveEffect(change, null);
        return change;
    }

    /// <summary>Adds a copy of an effect behind it.</summary>
    /// <param name="name">The name of the copy. Null for one that no other effect has.</param>
    public CollisionEffectDuplicate DuplicateEffect(GeoEffect source, uint? name = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_documentSession.Document == null)
        {
            throw new InvalidOperationException("No GEOM document is loaded.");
        }
        if (_effectLayout == null)
        {
            throw new InvalidOperationException("The loaded GEOM has no effect chunk.");
        }

        var sourceViewModel = TreeTraversal.Flatten(Effects, effect => effect.Children)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.Effect, source)) ??
            throw new InvalidOperationException("The placement's GEOM effect is no longer present.");
        var hash = name ?? FindFreeName(unchecked((uint)source.Name) + 1);

        var clone = CloneEffect(source);
        clone.Name = unchecked((int)hash);
        var cloneViewModel = BuildEffectViewModel(clone, sourceViewModel.Parent);
        var siblings = sourceViewModel.Parent == null ? Effects : sourceViewModel.Parent.Children;
        var index = siblings.IndexOf(sourceViewModel);
        if (index < 0)
        {
            throw new InvalidOperationException("The placement's GEOM effect hierarchy is stale.");
        }

        var change = new CollisionEffectStructureChange(
            cloneViewModel,
            sourceViewModel.Parent,
            index + 1,
            _selectedEffect);
        RestoreEffect(change, _selectedEffect);
        return new CollisionEffectDuplicate(change, hash);

        GeoEffect CloneEffect(GeoEffect effect)
        {
            var result = new GeoEffect
            {
                Name = effect.Name,
                Index = effect.Index,
                X = effect.X,
                Y = effect.Y,
                Z = effect.Z,
                W = effect.W,
                RotationX = effect.RotationX,
                RotationY = effect.RotationY,
                RotationZ = effect.RotationZ
            };
            _effectLayout.CloneRecord(effect, result);
            foreach (var child in effect.Children)
            {
                result.Children.Add(CloneEffect(child));
            }
            return result;
        }
    }

    /// <summary>The first name from here on that no effect has.</summary>
    private uint FindFreeName(uint name)
    {
        var used = TreeTraversal.Flatten(Effects, effect => effect.Children)
            .Select(effect => unchecked((uint)effect.Effect.Name))
            .ToHashSet();
        for (name &= 0xFFFFFF; name == 0 || used.Contains(name); name = (name + 1) & 0xFFFFFF)
        {
        }
        return name;
    }

    /// <summary>Takes an effect with its children out of the document, to add it to this or another one.</summary>
    public CopiedEffect? CopyEffect(CollisionEffectViewModel effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        return _effectLayout is { } layout
            ? new CopiedEffect(
                Copy(effect.Effect),
                effect.Parent is { } parent ? unchecked((uint)parent.Effect.Name) : null,
                layout.Endianness)
            : null;

        CopiedEffectRecord Copy(GeoEffect source) => new(
            source.Name,
            source.Index,
            new Vector4(source.X, source.Y, source.Z, source.W),
            new Vector3(source.RotationX, source.RotationY, source.RotationZ),
            layout.CopyRecord(source),
            source.Children.Select(Copy).ToArray());
    }

    /// <summary>
    /// Adds a copied effect. It goes into the group with the same name as the one it was in, when there is one, and it
    /// keeps its name unless another effect has it.
    /// </summary>
    /// <param name="distance">How far it goes from where it was copied.</param>
    /// <exception cref="InvalidOperationException">The GEOM cannot take the effect.</exception>
    public CollisionEffectStructureChange AddCopiedEffect(CopiedEffect copy, Vector3 distance)
    {
        ArgumentNullException.ThrowIfNull(copy);
        var layout = _effectLayout ?? throw new InvalidOperationException("This stage has no GEOM with effects.");
        if (layout.Endianness != copy.Endianness)
        {
            throw new InvalidOperationException("Effects can only be copied between stages of the same game version.");
        }

        var parent = copy.ParentName is { } name
            ? TreeTraversal.Flatten(Effects, effect => effect.Children)
                .FirstOrDefault(effect => effect.Children.Count > 0 && unchecked((uint)effect.Effect.Name) == name)
            : null;
        var added = Create(copy.Root);
        added.Name = unchecked((int)FindFreeName(unchecked((uint)copy.Root.Name)));
        var change = new CollisionEffectStructureChange(
            BuildEffectViewModel(added, parent), parent, (parent?.Children ?? Effects).Count, _selectedEffect);
        RestoreEffect(change, _selectedEffect);
        return change;

        GeoEffect Create(CopiedEffectRecord record)
        {
            // An effect without a position keeps the values that stand for it.
            var place = GeoEffectLayout.GetPositionSlot(record.Index) == 0 ? record.Position.Xyz : record.Position.Xyz + distance;
            var effect = new GeoEffect
            {
                Name = record.Name,
                Index = record.Index,
                X = place.X,
                Y = place.Y,
                Z = place.Z,
                W = record.Position.W,
                RotationX = record.Rotation.X,
                RotationY = record.Rotation.Y,
                RotationZ = record.Rotation.Z
            };
            if (record.Data is { } data)
            {
                layout.AddRecord(effect, data);
            }
            effect.Children.AddRange(record.Children.Select(Create));
            return effect;
        }
    }

    public void RestoreEffect(
        CollisionEffectStructureChange change,
        CollisionEffectViewModel? selectionAfter)
    {
        ArgumentNullException.ThrowIfNull(change);
        var geometry = _documentSession.Document ??
            throw new InvalidOperationException("No GEOM document is loaded.");
        if (_effectLayout == null)
        {
            throw new InvalidOperationException("The loaded GEOM has no effect chunk.");
        }

        var viewModels = change.Parent == null ? Effects : change.Parent.Children;
        var effects = change.Parent == null ? geometry.GeoEffects : change.Parent.Effect.Children;
        if (change.Index < 0 || change.Index > viewModels.Count || change.Index > effects.Count)
        {
            throw new InvalidOperationException("The effect can no longer be restored at its original position.");
        }
        if (viewModels.Contains(change.Effect) || effects.Contains(change.Effect.Effect))
        {
            throw new InvalidOperationException("The effect is already present in the GEOM hierarchy.");
        }

        ClearSelection();
        change.Effect.Parent = change.Parent;
        effects.Insert(change.Index, change.Effect.Effect);
        viewModels.Insert(change.Index, change.Effect);
        CommitEffectStructure();
        SelectedEffect = selectionAfter;
    }

    public void RemoveEffect(
        CollisionEffectStructureChange change,
        CollisionEffectViewModel? selectionAfter)
    {
        ArgumentNullException.ThrowIfNull(change);
        var geometry = _documentSession.Document ??
            throw new InvalidOperationException("No GEOM document is loaded.");
        if (_effectLayout == null)
        {
            throw new InvalidOperationException("The loaded GEOM has no effect chunk.");
        }

        var viewModels = change.Parent == null ? Effects : change.Parent.Children;
        var effects = change.Parent == null ? geometry.GeoEffects : change.Parent.Effect.Children;
        if (change.Index < 0 || change.Index >= viewModels.Count || change.Index >= effects.Count ||
            !ReferenceEquals(viewModels[change.Index], change.Effect) ||
            !ReferenceEquals(effects[change.Index], change.Effect.Effect))
        {
            throw new InvalidOperationException("The effect hierarchy changed and the edit cannot be replayed.");
        }

        ClearSelection();
        viewModels.RemoveAt(change.Index);
        effects.RemoveAt(change.Index);
        CommitEffectStructure();
        SelectedEffect = selectionAfter;
    }

    /// <summary>Adds a mesh that objects can use for their collision.</summary>
    public void AddReferenceMesh(GeoReferenceMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var geometry = _documentSession.Document ??
            throw new InvalidOperationException("No GEOM document is loaded.");
        geometry.AddReferenceMesh(mesh);
        AddBlockViewModels(geometry, mesh.Blocks);
        CommitBlockStructure();
    }

    public void RemoveReferenceMesh(GeoReferenceMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var geometry = _documentSession.Document ??
            throw new InvalidOperationException("No GEOM document is loaded.");
        geometry.RemoveReferenceMesh(mesh);
        RemoveBlockViewModels(mesh.Blocks);
        CommitBlockStructure();
    }

    /// <summary>Changes which shapes of objects are in the static collision.</summary>
    /// <exception cref="InvalidDataException">There is no room for them. The collision is then as before.</exception>
    public void ChangeShapes(IReadOnlyCollection<GeoShapeBlocks> removed, IReadOnlyCollection<GeoShapeBlocks> added)
    {
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(added);
        var geometry = _documentSession.Document ??
            throw new InvalidOperationException("No GEOM document is loaded.");
        GeomMeshExchange.ChangeShapes(geometry, removed, added);
        RemoveBlockViewModels(removed.SelectMany(shape => shape.Blocks));
        AddBlockViewModels(geometry, added.SelectMany(shape => shape.Blocks));
        CommitBlockStructure();
    }

    private void AddBlockViewModels(GeomFile geometry, IEnumerable<GeoBlock> blocks)
    {
        var added = blocks
            .Select(block => BuildBlockViewModel(geometry, block, geometry.GeomBlocks.IndexOf(block)))
            .OrderBy(block => block.Index)
            .ToArray();
        foreach (var block in added)
        {
            Blocks.Insert(block.Index, block);
        }
        _sceneController.AddBlocks(geometry, added);
    }

    private void RemoveBlockViewModels(IEnumerable<GeoBlock> blocks)
    {
        var gone = blocks.ToHashSet();
        var removed = Blocks.Where(block => gone.Contains(block.Block)).ToArray();
        if (_selectedBlock != null && removed.Contains(_selectedBlock))
        {
            ClearSelection();
        }
        foreach (var block in removed)
        {
            Blocks.Remove(block);
            foreach (var prim in block.Prims)
            {
                UncountPrim(prim);
            }
        }
        _sceneController.RemoveBlocks(removed);
    }

    private void CommitBlockStructure()
    {
        for (var index = 0; index < Blocks.Count; index++)
        {
            Blocks[index].SetIndex(index);
        }
        ApplyBlockFilter();
        MarkDirty();
        OnPropertyChanged(nameof(BlockSummary));
    }

    public bool TrySetEffectPosition(GeoEffect effect, Vector3 position)
    {
        if (FindEffect(effect) is not { } viewModel)
        {
            return false;
        }

        viewModel.SetPosition(position.X, position.Y, position.Z);
        return true;
    }

    public CollisionEffectViewModel? FindEffect(GeoEffect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        return TreeTraversal.Flatten(Effects, candidate => candidate.Children)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.Effect, effect));
    }

    private async Task LoadAsync(WorkspacePath? path)
    {
        Clear();
        if (path == null)
        {
            return;
        }

        try
        {
            if (!await _documentSession.LoadAsync(path))
            {
                return;
            }
            BuildViewModels();
            var geometry = _documentSession.Document!;
            _effectLayout = geometry.GetChunkFromType(GeoChunkType.PROPS) == null
                ? null
                : GeoEffectChunkBuilder.Capture(
                    geometry.GeomChunk6,
                    geometry.GeoEffects,
                    geometry.Reader.Endianness);
            _sceneController.BuildSceneModels(_documentSession.Document!, Blocks, Effects);
            _documentSession.CloseDocumentStream();
            NotifyDocumentChanged();
        }
        catch (Exception exception)
        {
            Log.Error(exception, "[Collision] Failed to load GEOM {GeomPath}", path);
            Clear();
            MessageDialog.Error("GEOM Load Error", $"Failed to load GEOM file:\n\n{path.FileName}\n\n{exception.Message}");
        }
    }

    private void BuildViewModels()
    {
        var geometry = _documentSession.Document;
        if (geometry == null)
        {
            return;
        }

        foreach (var block in geometry.GeomBlocks)
        {
            Blocks.Add(BuildBlockViewModel(geometry, block, Blocks.Count));
        }

        foreach (var effect in geometry.GeoEffects)
        {
            Effects.Add(BuildEffectViewModel(effect, null));
        }
        ApplyBlockFilter();
        ApplyEffectFilter();
    }

    /// <summary>Puts the polygons of a primitive into the legend, under the kind that it is now.</summary>
    private void CountPrim(CollisionPrimViewModel prim)
    {
        var polygons = prim.Children.Count(child => child.Poly != null);
        if (polygons == 0)
        {
            return;
        }

        var category = CollisionCategory.Of(prim.Prim.Attribute);
        if (_primCategories.TryGetValue(prim, out var previous))
        {
            if (previous == category)
            {
                return;
            }
            UncountPrim(prim);
        }
        _primCategories[prim] = category;
        var entry = Legend.FirstOrDefault(candidate => candidate.Category == category);
        if (entry == null)
        {
            entry = new CollisionLegendEntry(category, OnLegendChanged)
            {
                IsShown = !_hiddenCategories.Contains(category)
            };
            var order = CollisionCategory.All.ToList();
            var at = Legend.Count(other => order.IndexOf(other.Category) < order.IndexOf(category));
            Legend.Insert(at, entry);
        }
        entry.Count += polygons;
    }

    private void UncountPrim(CollisionPrimViewModel prim)
    {
        if (!_primCategories.Remove(prim, out var category) ||
            Legend.FirstOrDefault(candidate => candidate.Category == category) is not { } entry)
        {
            return;
        }
        entry.Count -= prim.Children.Count(child => child.Poly != null);
        if (entry.Count == 0)
        {
            Legend.Remove(entry);
        }
    }

    private void ChangeLegend(Action changes)
    {
        _isChangingLegend = true;
        try
        {
            changes();
        }
        finally
        {
            _isChangingLegend = false;
        }
        OnLegendChanged();
    }

    private void OnLegendChanged()
    {
        if (_isChangingLegend)
        {
            return;
        }
        // A kind that has no polygons at the moment keeps being hidden.
        foreach (var entry in Legend)
        {
            if (entry.IsShown)
            {
                _hiddenCategories.Remove(entry.Category);
            }
            else
            {
                _hiddenCategories.Add(entry.Category);
            }
        }
        ClearHover();
        _sceneController.SetHiddenCategories(_hiddenCategories);
        ClearSelectionIfHidden();
    }

    private void ClearSelectionIfHidden()
    {
        if (_selectedPrim != null && !_sceneController.IsDrawn(_selectedPrim))
        {
            ClearSelection();
        }
    }

    private CollisionBlockViewModel BuildBlockViewModel(GeomFile geometry, GeoBlock block, int index)
    {
        var prims = BuildPrimViewModels(geometry, block);
        var viewModel = new CollisionBlockViewModel(block, index, prims, MarkDirty, OnBlockVisibilityChanged);
        foreach (var prim in prims)
        {
            prim.ParentBlock = viewModel;
            CountPrim(prim);
        }
        return viewModel;
    }

    private List<CollisionPrimViewModel> BuildPrimViewModels(GeomFile geometry, GeoBlock block)
    {
        var result = new List<CollisionPrimViewModel>();
        if (!geometry.BlockFaceData.TryGetValue(block, out var faces))
        {
            return result;
        }
        for (var index = 0; index < faces.Count; index++)
        {
            CollisionPrimViewModel? viewModel = null;
            viewModel = new CollisionPrimViewModel(faces[index], index, () =>
            {
                MarkDirty();
                if (viewModel?.ParentBlock is { } parentBlock)
                {
                    CountPrim(viewModel);
                    _sceneController.RefreshBlockAppearance(parentBlock);
                }
            });
            result.Add(viewModel);
        }
        return result;
    }

    private CollisionEffectViewModel BuildEffectViewModel(GeoEffect effect, CollisionEffectViewModel? parent)
    {
        var viewModel = new CollisionEffectViewModel(effect, MarkDirty, OnEffectChanged) { Parent = parent };
        foreach (var child in effect.Children)
        {
            viewModel.Children.Add(BuildEffectViewModel(child, viewModel));
        }
        viewModel.ApplyFilter(string.Empty);
        return viewModel;
    }

    private void ApplyCollisionSelection(
        CollisionBlockViewModel? block,
        CollisionPrimViewModel? prim,
        CollisionGeoPrimViewModel? geoPrim)
    {
        if (ReferenceEquals(_selectedBlock, block) && ReferenceEquals(_selectedPrim, prim) &&
            ReferenceEquals(_selectedGeoPrim, geoPrim) && _selectedEffect == null)
        {
            return;
        }

        _selectedEffect = null;
        _selectedBlock = block;
        _selectedPrim = prim;
        _selectedGeoPrim = geoPrim;
        RebuildSelectedPrims();

        SelectedTreeItem = (object?)geoPrim ?? (object?)prim ?? block;
        PublishSelection();
    }

    private void PublishSelection()
    {
        _sceneController.SetSelection(_selectedBlock, _selectedPrim, _selectedGeoPrim, _selectedEffect);
        OnPropertyChanged(nameof(SelectedBlock));
        OnPropertyChanged(nameof(SelectedPrim));
        OnPropertyChanged(nameof(SelectedGeoPrim));
        OnPropertyChanged(nameof(SelectedEffect));
        OnPropertyChanged(nameof(CanHideSelection));
        OnPropertyChanged(nameof(HasSelectedBlock));
        OnPropertyChanged(nameof(HasSelectedPrim));
        OnPropertyChanged(nameof(HasSelectedGeoPrim));
        OnPropertyChanged(nameof(HasSelectedEffect));
        OnPropertyChanged(nameof(CanDeleteEffect));
        OnPropertyChanged(nameof(ShowBlockEditor));
        OnPropertyChanged(nameof(ShowPrimEditor));
        OnPropertyChanged(nameof(ShowGeoPrimEditor));
        OnPropertyChanged(nameof(ShowEffectEditor));
        SelectionChanged?.Invoke();
        HighlightChanged?.Invoke();
    }

    private void ClearSelectionFields()
    {
        ClearCollisionSelectionFields();
        _selectedEffect = null;
    }

    private void ClearCollisionSelectionFields()
    {
        _selectedBlock = null;
        _selectedPrim = null;
        _selectedGeoPrim = null;
        SelectedTreeItem = null;
        Prims.Clear();
    }

    private void RebuildSelectedPrims()
    {
        Prims.Clear();
        if (_selectedBlock == null)
        {
            return;
        }
        foreach (var prim in _selectedBlock.Prims)
        {
            Prims.Add(prim);
        }
    }

    private void EnsureEffectSelectionVisible(CollisionEffectViewModel selected)
    {
        var root = selected;
        while (root.Parent != null)
        {
            root = root.Parent;
        }
        if (!FilteredEffects.Contains(root))
        {
            FilteredEffects.Add(root);
        }
        var current = selected;
        while (current.Parent != null)
        {
            var parent = current.Parent;
            if (!parent.VisibleChildren.Contains(current))
            {
                parent.VisibleChildren.Add(current);
            }
            current = parent;
        }
    }

    private void ApplyBlockFilter()
    {
        FilteredBlocks.Clear();
        var filter = _blockFilterText.Trim();
        foreach (var block in Blocks)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                block.ApplyPrimFilter(string.Empty);
                FilteredBlocks.Add(block);
                continue;
            }
            var blockMatch = block.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase);
            if (blockMatch || block.ApplyPrimFilter(filter))
            {
                FilteredBlocks.Add(block);
            }
        }
    }

    private void ApplyEffectFilter()
    {
        FilteredEffects.Clear();
        var filter = _effectFilterText.Trim();
        foreach (var effect in Effects)
        {
            var include = effect.ApplyFilter(filter);
            if (_selectedEffect != null && !include && IsAncestorOrSelf(effect, _selectedEffect))
            {
                include = true;
            }
            if (include)
            {
                FilteredEffects.Add(effect);
            }
        }
    }

    private static bool IsAncestorOrSelf(CollisionEffectViewModel root, CollisionEffectViewModel target)
    {
        for (var current = target; current != null; current = current.Parent)
        {
            if (ReferenceEquals(current, root))
            {
                return true;
            }
        }
        return false;
    }

    private void OnBlockVisibilityChanged(CollisionBlockViewModel block)
    {
        ClearHover();
        _sceneController.SetBlockVisible(block);
        HighlightChanged?.Invoke();
        if (ReferenceEquals(_selectedBlock, block) &&
            (!block.IsVisible || _selectedPrim is { IsVisible: false } || _selectedGeoPrim is { IsVisible: false }))
        {
            ClearSelection();
        }
    }

    private void OnEffectChanged(CollisionEffectViewModel effect)
    {
        if (effect.NeedsRotationSlot)
        {
            SetEffectIndex(effect, GeoEffectLayout.WithRotationSlot(effect.Effect.Index));
        }
        _sceneController.UpdateEffect(effect);
        EffectChanged?.Invoke(effect.Effect);
    }

    /// <summary>Changes which values the record of a marker has room for.</summary>
    public void SetEffectIndex(CollisionEffectViewModel effect, int index)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (effect.Effect.Index != index)
        {
            effect.SetIndex(index);
            RebuildEffectChunk();
            MarkDirty();
        }
    }

    private void CommitEffectStructure()
    {
        RebuildEffectChunk();
        MarkDirty();
        ApplyEffectFilter();
        _sceneController.RebuildEffectModels(Effects);
        OnPropertyChanged(nameof(BlockSummary));
        OnPropertyChanged(nameof(CanAddEffect));
        OnPropertyChanged(nameof(CanDeleteEffect));
    }

    private void RebuildEffectChunk()
    {
        var geometry = _documentSession.Document;
        if (geometry == null || _effectLayout == null)
        {
            return;
        }
        geometry.GeomChunk6 = _effectLayout.Rebuild(geometry.GeoEffects);
    }

    private void MarkDirty()
    {
        var wasDirty = _documentSession.IsDirty;
        _documentSession.MarkDirty();
        if (!wasDirty && _documentSession.IsDirty)
        {
            OnPropertyChanged(nameof(IsDirty));
        }
    }

    private void NotifyDocumentChanged()
    {
        OnPropertyChanged(nameof(GeomFileName));
        OnPropertyChanged(nameof(GeomPath));
        OnPropertyChanged(nameof(BlockSummary));
        OnPropertyChanged(nameof(HasGeomLoaded));
        OnPropertyChanged(nameof(GeomFile));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanAddEffect));
        OnPropertyChanged(nameof(CanDeleteEffect));
    }

    private static int CountEffects(IEnumerable<CollisionEffectViewModel> effects)
    {
        return effects.Sum(effect => 1 + CountEffects(effect.Children));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
