using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia3DControl;
using Avalonia3DControl.Core.Models;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

public readonly record struct CollisionSceneSelection(
    CollisionBlockViewModel? Block,
    CollisionPrimViewModel? Prim,
    CollisionGeoPrimViewModel? GeoPrim,
    CollisionEffectViewModel? Effect);

/// <summary>Colours the collision in another way than by its attributes.</summary>
public interface ICollisionPainter
{
    /// <param name="triangles">The polygon of each drawn triangle of the model.</param>
    void Paint(Model3D model, IReadOnlyList<CollisionGeoPrimViewModel?> triangles);

    void ApplyTexture(IReadOnlyList<Model3D> models);
}

public sealed class CollisionSceneController
{
    private const float EffectFocusRadius = 1500.0f;
    // A polygon can be so small that nothing around it would show where it is.
    private const float MinimumPrimFocusRadius = 750f;

    private static readonly Vector3 DefaultBlockColor = new(0.65f, 0.65f, 0.65f);
    // No kind of collision is white, so lightening a surface cannot be mistaken for another kind.
    private static readonly Vector3 SelectedBlockColor = new(0.92f, 0.94f, 1.00f);

    private readonly SceneHost _sceneHost;
    private readonly Dictionary<Model3D, CollisionBlockViewModel> _blockModelLookup = new();
    private readonly Dictionary<CollisionBlockViewModel, Model3D> _blockModels = new();
    // Finding them again at every move of the pointer would take longer than finding the face.
    private readonly Dictionary<Model3D, (Vector3 Min, Vector3 Max)> _blockBounds = new();
    private readonly Dictionary<Model3D, CollisionEffectViewModel> _effectModelLookup = new();
    private readonly Dictionary<CollisionEffectViewModel, EffectView> _effectViews = new();
    private readonly HashSet<MdnSceneBatch> _texturedSources = new(ReferenceEqualityComparer.Instance);
    private EffectModelSet _gameModels = EffectModelSet.Empty;
    private IReadOnlyDictionary<uint, MapObjective> _signs = new Dictionary<uint, MapObjective>();
    private readonly Dictionary<Model3D, int[]> _trianglePrimLookup = new();
    private readonly Dictionary<CollisionPrimViewModel, int[]> _primTriangleLookup = new();
    private readonly Dictionary<CollisionGeoPrimViewModel, int[]> _geoPrimTriangleLookup = new();
    private readonly Dictionary<Model3D, CollisionGeoPrimViewModel?[]> _triangleGeoPrimLookup = new();
    private readonly Dictionary<Model3D, uint[]> _unfilteredIndices = new();
    private readonly Dictionary<Model3D, int[]> _unfilteredTrianglePrimLookup = new();
    private readonly Dictionary<Model3D, int[]> _unfilteredTrianglePolyLookup = new();

    private Model3D? _selectedBlockModel;
    private Model3D? _selectedEffectModel;
    private CollisionPrimViewModel? _selectedPrim;
    private CollisionGeoPrimViewModel? _selectedGeoPrim;
    private ulong? _attributeFilter;
    private IReadOnlySet<CollisionCategory> _hiddenCategories = new HashSet<CollisionCategory>();
    private ICollisionPainter? _painter;
    private bool _showEdges = true;
    private bool _isPaintingHeld;

    public CollisionSceneController(SceneHost sceneHost)
    {
        _sceneHost = sceneHost ?? throw new ArgumentNullException(nameof(sceneHost));
    }

    public void BuildSceneModels(
        GeomFile geom,
        IReadOnlyList<CollisionBlockViewModel> blocks,
        IEnumerable<CollisionEffectViewModel> effects)
    {
        ArgumentNullException.ThrowIfNull(geom);
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(effects);

        ClearLookups();
        _sceneHost.ViewportControl.SetRenderMode(Avalonia3DControl.Materials.RenderMode.Fill);

        var blockModels = BuildBlockModels(geom, blocks);
        _sceneHost.ReplaceLayer(SceneLayer.Collision, blockModels);
        RebuildEffectModels(effects);
        var grid = GeomSceneBuilder.BuildGridModel(geom);
        _sceneHost.ReplaceLayer(SceneLayer.Grid, grid == null ? Array.Empty<Model3D>() : new[] { grid });
        FocusCamera(blockModels);
    }

    /// <summary>Shows blocks that were added to a document that is already visible.</summary>
    public void AddBlocks(GeomFile geom, IReadOnlyList<CollisionBlockViewModel> blocks)
    {
        ArgumentNullException.ThrowIfNull(geom);
        ArgumentNullException.ThrowIfNull(blocks);
        _sceneHost.ReplaceLayer(
            SceneLayer.Collision,
            [.. _sceneHost.GetLayerModels(SceneLayer.Collision), .. BuildBlockModels(geom, blocks)]);
    }

    public void RemoveBlocks(IReadOnlyList<CollisionBlockViewModel> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var removed = new HashSet<Model3D>();
        foreach (var block in blocks)
        {
            if (!_blockModels.Remove(block, out var model))
            {
                continue;
            }
            removed.Add(model);
            _blockModelLookup.Remove(model);
            _blockBounds.Remove(model);
            _trianglePrimLookup.Remove(model);
            if (_triangleGeoPrimLookup.Remove(model, out var geoPrims))
            {
                foreach (var geoPrim in geoPrims.OfType<CollisionGeoPrimViewModel>())
                {
                    _geoPrimTriangleLookup.Remove(geoPrim);
                }
            }
            _unfilteredIndices.Remove(model);
            _unfilteredTrianglePrimLookup.Remove(model);
            _unfilteredTrianglePolyLookup.Remove(model);
            foreach (var prim in block.Prims)
            {
                _primTriangleLookup.Remove(prim);
            }
        }
        _sceneHost.ReplaceLayer(
            SceneLayer.Collision,
            _sceneHost.GetLayerModels(SceneLayer.Collision).Where(model => !removed.Contains(model)).ToArray());
    }

    private List<Model3D> BuildBlockModels(GeomFile geom, IReadOnlyList<CollisionBlockViewModel> blocks)
    {
        var views = blocks.ToDictionary(view => view.Block);
        var blockModels = GeomSceneBuilder.BuildBlockModels(
            geom,
            out var modelToBlock,
            out _,
            out var trianglePrimIndex,
            out var trianglePolyIndex,
            blocks.Select(view => view.Block).ToArray());

        foreach (var model in blockModels)
        {
            model.Color = DefaultBlockColor;
            model.ShowEdges = _showEdges;
            var blockView = views[modelToBlock[model]];
            _blockModelLookup[model] = blockView;
            _blockModels[blockView] = model;
            var (min, max) = model.GetBoundingBox();
            // Flat collision has no thickness, which a ray could miss.
            _blockBounds[model] = (min - new Vector3(0.5f), max + new Vector3(0.5f));
            model.Visible = blockView.IsVisible;
            if (trianglePrimIndex.TryGetValue(model, out var primitiveMap) &&
                trianglePolyIndex.TryGetValue(model, out var polygonMap))
            {
                _unfilteredIndices[model] = model.Indices.ToArray();
                _unfilteredTrianglePrimLookup[model] = primitiveMap.ToArray();
                _unfilteredTrianglePolyLookup[model] = polygonMap.ToArray();
                BuildTriangleLookups(model, blockView, primitiveMap, polygonMap);
            }
        }

        foreach (var model in blockModels)
        {
            ApplyTriangleFilter(model);
        }
        if (_painter != null)
        {
            foreach (var model in blockModels)
            {
                UpdateBlockColor(model);
            }
            _painter.ApplyTexture(blockModels);
        }
        return blockModels;
    }

    /// <summary>Paints the collision with the painter, or by its attributes again when it is null.</summary>
    public void SetPainter(ICollisionPainter? painter)
    {
        var previous = _painter;
        _painter = painter;
        var models = _blockModelLookup.Keys.ToArray();
        foreach (var model in models)
        {
            if (painter == null && previous != null)
            {
                model.UVs = [];
            }
            UpdateBlockColor(model);
        }
        if (painter != null)
        {
            painter.ApplyTexture(models);
        }
        else
        {
            if (previous != null)
            {
                _sceneHost.ViewportControl.SetSharedTexture(models, 0, 0, null);
            }
        }
        ApplyPrimHighlight();
    }

    public void Clear()
    {
        ClearLookups();
        _sceneHost.ClearLayer(SceneLayer.Collision);
        _sceneHost.ClearLayer(SceneLayer.Effects);
        _sceneHost.ClearLayer(SceneLayer.Grid);
    }

    public bool TryPick(Point point, OpenGL3DControl control, out CollisionSceneSelection selection)
    {
        var models = _blockModelLookup.Keys.Concat(_effectModelLookup.Keys).Where(model => model.Visible);
        if (!SelectionRaycaster.TryPickTriangle(point, control, models, out var hit))
        {
            selection = default;
            return false;
        }

        return TryResolveHit(hit, out selection);
    }

    public bool TryResolveHit(SelectionHit hit, out CollisionSceneSelection selection)
    {
        if (_effectModelLookup.TryGetValue(hit.Model, out var effect))
        {
            selection = new CollisionSceneSelection(null, null, null, effect);
            return true;
        }

        if (!_blockModelLookup.TryGetValue(hit.Model, out var block))
        {
            selection = default;
            return false;
        }

        CollisionPrimViewModel? prim = null;
        CollisionGeoPrimViewModel? geoPrim = null;
        if (_trianglePrimLookup.TryGetValue(hit.Model, out var primMap) &&
            hit.TriangleIndex >= 0 && hit.TriangleIndex < primMap.Length)
        {
            var primIndex = primMap[hit.TriangleIndex];
            if (primIndex >= 0 && primIndex < block.Prims.Count)
            {
                prim = block.Prims[primIndex];
            }
        }

        if (_triangleGeoPrimLookup.TryGetValue(hit.Model, out var geoMap) &&
            hit.TriangleIndex >= 0 && hit.TriangleIndex < geoMap.Length)
        {
            geoPrim = geoMap[hit.TriangleIndex];
        }

        selection = new CollisionSceneSelection(block, prim, geoPrim, null);
        return true;
    }

    public void SetSelection(
        CollisionBlockViewModel? block,
        CollisionPrimViewModel? prim,
        CollisionGeoPrimViewModel? geoPrim,
        CollisionEffectViewModel? effect)
    {
        var previousBlockModel = _selectedBlockModel;
        var previousEffectModel = _selectedEffectModel;
        _selectedBlockModel = block != null && _blockModels.TryGetValue(block, out var blockModel) ? blockModel : null;
        _selectedEffectModel = effect != null ? _effectViews.GetValueOrDefault(effect)?.Pin : null;
        _selectedPrim = prim;
        _selectedGeoPrim = geoPrim;

        if (previousBlockModel != null)
        {
            UpdateBlockColor(previousBlockModel);
        }

        UpdateBlockColor(_selectedBlockModel);
        MarkSelected(previousEffectModel, false);
        MarkSelected(_selectedEffectModel, true);
        ApplyPrimHighlight();
    }

    /// <summary>The polygons of the collision under a point, the one that is seen first.</summary>
    public IReadOnlyList<CollisionSceneSelection> FindSurfaces(Point point, OpenGL3DControl control)
    {
        if (!SelectionRaycaster.TryGetPickRay(point, control, out var origin, out var direction))
        {
            return [];
        }

        var models = _sceneHost.GetLayerModels(SceneLayer.Collision).Where(model =>
            model.Visible &&
            _blockBounds.TryGetValue(model, out var bounds) &&
            SelectionRaycaster.RayIntersectsAabb(origin, direction, bounds.Min, bounds.Max, out _));
        var surfaces = new List<CollisionSceneSelection>();
        var markers = _effectModelLookup.Keys.Where(model => model.Visible);
        foreach (var hit in SelectionRaycaster.FindSurfaces(origin, direction, models.Concat(markers)))
        {
            if (_effectModelLookup.ContainsKey(hit.Model))
            {
                // A click on a marker in front of the collision selects the marker. Those behind do not count.
                if (surfaces.Count == 0)
                {
                    break;
                }
                continue;
            }

            // A polygon is two triangles, and a ray can touch both on the line between them.
            if (TryResolveHit(hit, out var selection) && !surfaces.Contains(selection))
            {
                surfaces.Add(selection);
            }
        }
        return surfaces;
    }

    /// <summary>The lines around what is drawn of a primitive, or of one of its polygons.</summary>
    public IReadOnlyList<(Vector3 Start, Vector3 End)> FindOutline(
        CollisionPrimViewModel prim, CollisionGeoPrimViewModel? geoPrim = null)
    {
        var triangles = geoPrim != null
            ? _geoPrimTriangleLookup.GetValueOrDefault(geoPrim)
            : _primTriangleLookup.GetValueOrDefault(prim);
        if (triangles == null || prim.ParentBlock is not { IsVisible: true } block ||
            !_blockModels.TryGetValue(block, out var model))
        {
            return [];
        }

        return GeomSceneBuilder.FindOutline(model.Positions, model.Indices, triangles)
            .Select(edge => (Corner(edge.Start), Corner(edge.End)))
            .ToArray();

        Vector3 Corner(uint vertex) => new(
            model.Positions[vertex * 3], model.Positions[vertex * 3 + 1], model.Positions[vertex * 3 + 2]);
    }

    /// <summary>Shows the block, or what of it is not hidden.</summary>
    public void SetBlockVisible(CollisionBlockViewModel block)
    {
        if (!_blockModels.TryGetValue(block, out var model))
        {
            return;
        }

        if (ApplyTriangleFilter(model) && model == _selectedBlockModel)
        {
            ApplyPrimHighlight();
        }
        if (model.Visible != block.IsVisible)
        {
            _sceneHost.SetModelVisible(SceneLayer.Collision, model, block.IsVisible);
        }
    }

    public void RefreshBlockAppearance(CollisionBlockViewModel block)
    {
        if (!_blockModels.TryGetValue(block, out var model))
        {
            return;
        }

        ApplyTriangleFilter(model);
        if (model == _selectedBlockModel && _selectedPrim != null && _painter == null)
        {
            ApplyPrimHighlight();
        }
        else
        {
            UpdateBlockColor(model);
        }
    }

    public void SetAttributeFilter(ulong? requiredFlag)
    {
        if (_attributeFilter == requiredFlag)
        {
            return;
        }

        _attributeFilter = requiredFlag;
        foreach (var model in _blockModelLookup.Keys)
        {
            ApplyTriangleFilter(model);
        }
        ApplyPrimHighlight();
    }

    public void SetShowEdges(bool showEdges)
    {
        _showEdges = showEdges;
        foreach (var model in _blockModelLookup.Keys)
        {
            model.ShowEdges = showEdges;
        }
        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    public void SetHiddenCategories(IReadOnlySet<CollisionCategory> categories)
    {
        _hiddenCategories = categories;
        foreach (var model in _blockModelLookup.Keys)
        {
            ApplyTriangleFilter(model);
        }
        ApplyPrimHighlight();
    }

    /// <summary>False if the legend or the flag filter keeps all polygons of a primitive out of the view.</summary>
    public bool IsDrawn(CollisionPrimViewModel prim) =>
        !_hiddenCategories.Contains(CollisionCategory.Of(prim.Prim.Attribute)) &&
        GeoCollisionAttributes.MatchesFilter(prim.Prim.Attribute, _attributeFilter);

    /// <summary>Paints all blocks again, after what the painter looks at has changed.</summary>
    public void Repaint()
    {
        if (_painter == null)
        {
            return;
        }
        foreach (var model in _blockModelLookup.Keys)
        {
            UpdateBlockColor(model);
        }
    }

    /// <summary>Paints once after many changes, instead of after each of them.</summary>
    public void PaintAfter(Action changes)
    {
        _isPaintingHeld = true;
        try
        {
            changes();
        }
        finally
        {
            _isPaintingHeld = false;
        }
        Repaint();
    }

    public void UpdateEffect(CollisionEffectViewModel effect)
    {
        if (_effectViews.TryGetValue(effect, out var view))
        {
            view.Place(effect);
            UpdateVisibility(effect, view);
            _sceneHost.ViewportControl.RequestNextFrameRendering();
        }
    }

    /// <summary>Shows what the game shows at the markers. Their pins are only there from afar.</summary>
    public void SetGameModels(EffectModelSet models, IEnumerable<CollisionEffectViewModel> effects)
    {
        ArgumentNullException.ThrowIfNull(models);
        _gameModels = models;
        RebuildEffectModels(effects);
    }

    /// <summary>Gives the pins the signs that the map of the game has for their markers.</summary>
    public void SetSigns(IReadOnlyDictionary<uint, MapObjective> signs)
    {
        ArgumentNullException.ThrowIfNull(signs);
        _signs = signs;
        foreach (var (effect, view) in _effectViews)
        {
            view.Pin.Objective = FindSign(effect);
        }
        if (signs.Count > 0)
        {
            // Without this, a stage that has no models shows no pictures.
            _sceneHost.ViewportControl.SetShadingMode(Avalonia3DControl.Materials.ShadingMode.Texture);
        }
        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    private MapObjective? FindSign(CollisionEffectViewModel effect) =>
        _signs.GetValueOrDefault(unchecked((uint)effect.Effect.Name));

    public void RebuildEffectModels(IEnumerable<CollisionEffectViewModel> effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        _effectModelLookup.Clear();
        _effectViews.Clear();
        _selectedEffectModel = null;
        foreach (var effect in TreeTraversal.Flatten(effects, effect => effect.Children))
        {
            var parts = _gameModels.Create(effect.Effect, effect.Parent?.Effect);
            var view = new EffectView(CreateEffectMarker(effect, parts.Count > 0), parts);
            view.Place(effect);
            _effectViews[effect] = view;
            foreach (var model in view.Models)
            {
                _effectModelLookup[model] = effect;
            }
        }
        _sceneHost.ReplaceLayer(SceneLayer.Effects, _effectModelLookup.Keys);
        ApplyGameTextures();
        UpdateEffectVisibility();
    }

    /// <summary>Every model has its textures only once in the memory of the graphics card.</summary>
    private void ApplyGameTextures()
    {
        var viewport = _sceneHost.ViewportControl;
        foreach (var part in _effectViews.Values.SelectMany(view => view.Parts))
        {
            if (_texturedSources.Add(part.Source))
            {
                MdnSceneRenderer.ApplyTextures(viewport, part.Source.Document, part.Source.Models, part.Source.Textures);
            }
            foreach (var (source, copy) in part.Source.Models.Zip(part.Models))
            {
                copy.Texture = source.Texture;
            }
        }
    }

    public void UpdateEffectVisibility()
    {
        foreach (var (effect, view) in _effectViews)
        {
            UpdateVisibility(effect, view);
        }
    }

    private void UpdateVisibility(CollisionEffectViewModel effect, EffectView view)
    {
        var isShown = effect is { IsVisible: true, IsInMode: true };
        foreach (var model in view.Models)
        {
            _sceneHost.SetModelVisible(SceneLayer.Effects, model, isShown);
        }
    }

    public bool HasBlockModel(CollisionBlockViewModel block) => _blockModels.ContainsKey(block);

    public Model3D? FindBlockModel(CollisionBlockViewModel block) => _blockModels.GetValueOrDefault(block);

    public void FocusOnBlock(CollisionBlockViewModel block)
    {
        if (_blockModels.TryGetValue(block, out var model))
        {
            FocusOnModel(model);
        }
    }

    /// <summary>Frames a polygon, or the whole primitive when no polygon of it is named.</summary>
    public void FocusOnPrim(CollisionPrimViewModel prim, CollisionGeoPrimViewModel? geoPrim = null)
    {
        if (prim.ParentBlock is not { } block || !_blockModels.TryGetValue(block, out var model))
        {
            return;
        }

        var triangles = geoPrim != null
            ? _geoPrimTriangleLookup.GetValueOrDefault(geoPrim)
            : _primTriangleLookup.GetValueOrDefault(prim);
        if (triangles is not { Length: > 0 })
        {
            // Fields and references draw nothing of their own.
            FocusOnModel(model);
            return;
        }

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var vertex in triangles.SelectMany(triangle => model.Indices.Skip(triangle * 3).Take(3)))
        {
            var position = new Vector3(
                model.Positions[vertex * 3], model.Positions[vertex * 3 + 1], model.Positions[vertex * 3 + 2]);
            min = Vector3.ComponentMin(min, position);
            max = Vector3.ComponentMax(max, position);
        }
        var center = (min + max) * 0.5f;
        var margin = new Vector3(MinimumPrimFocusRadius);
        FocusOnBounds(Vector3.ComponentMin(min, center - margin), Vector3.ComponentMax(max, center + margin));
    }

    public void FocusOnEffect(CollisionEffectViewModel effect)
    {
        if (_effectViews.TryGetValue(effect, out var view))
        {
            var radius = new Vector3(EffectFocusRadius);
            var (min, max) = (view.Pin.Position - radius, view.Pin.Position + radius);
            foreach (var model in view.GameModels)
            {
                var bounds = model.GetBoundingBox();
                min = Vector3.ComponentMin(min, bounds.Min);
                max = Vector3.ComponentMax(max, bounds.Max);
            }
            FocusOnBounds(min, max);
        }
    }

    /// <summary>What stands for an effect in the viewport: its pin first, and then what the game shows there.</summary>
    public IReadOnlyList<Model3D> FindEffectModels(CollisionEffectViewModel effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        return _effectViews.GetValueOrDefault(effect)?.Models ?? [];
    }

    private void BuildTriangleLookups(
        Model3D model,
        CollisionBlockViewModel block,
        int[] primIndexMap,
        int[] polyIndexMap)
    {
        _trianglePrimLookup[model] = primIndexMap;
        var primTriangles = new Dictionary<CollisionPrimViewModel, List<int>>();
        var geoTriangles = new Dictionary<CollisionGeoPrimViewModel, List<int>>();
        var triangleGeo = new CollisionGeoPrimViewModel?[primIndexMap.Length];

        for (var triangle = 0; triangle < primIndexMap.Length; triangle++)
        {
            var primIndex = primIndexMap[triangle];
            if (primIndex < 0 || primIndex >= block.Prims.Count)
            {
                continue;
            }

            var prim = block.Prims[primIndex];
            if (!primTriangles.TryGetValue(prim, out var triangles))
            {
                triangles = new List<int>();
                primTriangles[prim] = triangles;
            }
            triangles.Add(triangle);

            if (triangle >= polyIndexMap.Length)
            {
                continue;
            }

            var polyIndex = polyIndexMap[triangle];
            if (polyIndex < 0 || polyIndex >= prim.Children.Count)
            {
                continue;
            }

            var geoPrim = prim.Children[polyIndex];
            triangleGeo[triangle] = geoPrim;
            if (!geoTriangles.TryGetValue(geoPrim, out var geoList))
            {
                geoList = new List<int>();
                geoTriangles[geoPrim] = geoList;
            }
            geoList.Add(triangle);
        }

        foreach (var (prim, triangles) in primTriangles)
        {
            _primTriangleLookup[prim] = triangles.ToArray();
        }
        foreach (var (geoPrim, triangles) in geoTriangles)
        {
            _geoPrimTriangleLookup[geoPrim] = triangles.ToArray();
        }
        _triangleGeoPrimLookup[model] = triangleGeo;
    }

    /// <summary>
    /// Draws only the triangles that no filter and no switch of the scene list hides. Returns true if that changed
    /// which triangles are drawn.
    /// </summary>
    private bool ApplyTriangleFilter(Model3D model)
    {
        if (!_blockModelLookup.TryGetValue(model, out var block) ||
            !_unfilteredIndices.TryGetValue(model, out var indices) ||
            !_unfilteredTrianglePrimLookup.TryGetValue(model, out var primitiveMap) ||
            !_unfilteredTrianglePolyLookup.TryGetValue(model, out var polygonMap))
        {
            return false;
        }

        var primitiveAttributes = block.Prims.Select(prim => prim.Prim.Attribute).ToArray();
        var filtered = GeomSceneBuilder.FilterCollisionTriangles(
            indices,
            primitiveMap,
            polygonMap,
            primitiveAttributes,
            _attributeFilter,
            (primitive, polygon) => IsShown(block, primitive, polygon));
        if (filtered.Indices.AsSpan().SequenceEqual(model.Indices))
        {
            return false;
        }

        model.Indices = filtered.Indices;
        model.IndexCount = filtered.Indices.Length;
        model.IndicesNeedUpdate = true;
        RemoveTriangleLookups(model, block);
        BuildTriangleLookups(model, block, filtered.PrimitiveIndices, filtered.PolygonIndices);
        UpdateBlockColor(model);
        return true;
    }

    private bool IsShown(CollisionBlockViewModel block, int primitive, int polygon)
    {
        if (primitive < 0 || primitive >= block.Prims.Count)
        {
            return true;
        }
        var prim = block.Prims[primitive];
        return prim.IsVisible &&
            !_hiddenCategories.Contains(CollisionCategory.Of(prim.Prim.Attribute)) &&
            (polygon < 0 || polygon >= prim.Children.Count || prim.Children[polygon].IsVisible);
    }

    private void RemoveTriangleLookups(Model3D model, CollisionBlockViewModel block)
    {
        _trianglePrimLookup.Remove(model);
        _triangleGeoPrimLookup.Remove(model);
        foreach (var primitive in block.Prims)
        {
            _primTriangleLookup.Remove(primitive);
            foreach (var polygon in primitive.Children)
            {
                _geoPrimTriangleLookup.Remove(polygon);
            }
        }
    }

    private void ApplyPrimHighlight()
    {
        // A painter shows the selection itself, so that it does not hide what the polygon looks like.
        if (_selectedBlockModel == null || _painter != null)
        {
            return;
        }

        if (_selectedPrim == null || !_primTriangleLookup.TryGetValue(_selectedPrim, out var triangles))
        {
            UpdateBlockColor(_selectedBlockModel);
            return;
        }

        var face = _selectedGeoPrim != null
            ? _geoPrimTriangleLookup.GetValueOrDefault(_selectedGeoPrim)?.ToHashSet()
            : null;
        var model = _selectedBlockModel;
        if (model.Positions.Length == 0 || model.Indices.Length == 0)
        {
            return;
        }

        UpdateBlockColor(model);
        var colors = model.Colors.ToArray();
        var lightened = new HashSet<int>();
        foreach (var triangle in triangles)
        {
            var start = triangle * 3;
            if (start + 2 >= model.Indices.Length)
            {
                continue;
            }

            // The flags belong to the primitive, so all of it is marked, and the clicked polygon more.
            var amount = face == null ? 0.6f : face.Contains(triangle) ? 0.75f : 0.35f;
            for (var corner = start; corner < start + 3; corner++)
            {
                var vertex = (int)model.Indices[corner];
                if (lightened.Add(vertex))
                {
                    Lighten(colors, vertex, amount);
                }
            }
        }

        model.Colors = colors;
        model.Alpha = GeomSceneBuilder.CollisionMeshAlpha;
        model.VerticesNeedUpdate = true;
        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    private void UpdateBlockColor(Model3D? model)
    {
        if (model == null)
        {
            return;
        }

        if (_painter != null)
        {
            if (!_isPaintingHeld)
            {
                _painter.Paint(model, _triangleGeoPrimLookup.GetValueOrDefault(model) ?? []);
                _sceneHost.ViewportControl.RequestNextFrameRendering();
            }
            return;
        }

        model.Alpha = GeomSceneBuilder.CollisionMeshAlpha;

        if (model == _selectedBlockModel && _selectedPrim == null)
        {
            model.Color = SelectedBlockColor;
            model.Colors = GeomSceneBuilder.BuildVertexColors(model.Positions, model.Indices, SelectedBlockColor);
        }
        else if (_blockModelLookup.TryGetValue(model, out var block) &&
                 _trianglePrimLookup.TryGetValue(model, out var primitiveIndices))
        {
            var primitiveAttributes = block.Prims.Select(prim => prim.Prim.Attribute).ToArray();
            model.Color = DefaultBlockColor;
            model.Colors = GeomSceneBuilder.BuildCollisionVertexColors(
                model.Positions,
                model.Indices,
                primitiveIndices,
                primitiveAttributes);
        }

        model.VerticesNeedUpdate = true;
        _sceneHost.ViewportControl.RequestNextFrameRendering();
    }

    private void MarkSelected(Model3D? model, bool isSelected)
    {
        if (model is EffectMarker marker)
        {
            marker.IsSelected = isSelected;
            _sceneHost.ViewportControl.RequestNextFrameRendering();
        }
    }

    /// <summary>Mixes a vertex colour with white.</summary>
    private static void Lighten(float[] colors, int vertexIndex, float amount)
    {
        var destination = vertexIndex * 4;
        if (destination + 3 >= colors.Length)
        {
            return;
        }

        for (var channel = destination; channel < destination + 3; channel++)
        {
            colors[channel] += (1.0f - colors[channel]) * amount;
        }
    }

    private EffectMarker CreateEffectMarker(CollisionEffectViewModel effect, bool hasGameModel) => new(_sceneHost.Scene.Camera)
    {
        HasGameModel = hasGameModel,
        Objective = FindSign(effect),
        Name = $"Effect_{effect.IndexText}",
        Position = new Vector3(effect.X, effect.Y, effect.Z)
    };

    private void FocusCamera(IReadOnlyCollection<Model3D> models)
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
        FocusOnBounds(min, max);
    }

    private void FocusOnModel(Model3D model)
    {
        var bounds = model.GetBoundingBox();
        FocusOnBounds(bounds.Min, bounds.Max);
    }

    private void FocusOnBounds(Vector3 min, Vector3 max)
    {
        var center = (min + max) * 0.5f;
        var size = max - min;
        var radius = MathF.Max(size.X, MathF.Max(size.Y, size.Z)) * 0.5f;
        _sceneHost.ViewportControl.FocusOnBounds(center, radius <= 0.001f ? 1.0f : radius, 1.5f);
    }

    private void ClearLookups()
    {
        _blockModelLookup.Clear();
        _blockModels.Clear();
        _blockBounds.Clear();
        _effectModelLookup.Clear();
        _effectViews.Clear();
        _trianglePrimLookup.Clear();
        _primTriangleLookup.Clear();
        _geoPrimTriangleLookup.Clear();
        _triangleGeoPrimLookup.Clear();
        _unfilteredIndices.Clear();
        _unfilteredTrianglePrimLookup.Clear();
        _unfilteredTrianglePolyLookup.Clear();
        _texturedSources.Clear();
        _selectedBlockModel = null;
        _selectedEffectModel = null;
        _selectedPrim = null;
        _selectedGeoPrim = null;
    }

    /// <summary>The models of an effect: its pin, and what the game shows there.</summary>
    private sealed record EffectView(EffectMarker Pin, IReadOnlyList<EffectPart> Parts)
    {
        public IReadOnlyList<Model3D> GameModels { get; } = Parts.SelectMany(part => part.Models).ToArray();

        public IReadOnlyList<Model3D> Models => [Pin, .. GameModels];

        public void Place(CollisionEffectViewModel effect)
        {
            var position = new Vector3(effect.X, effect.Y, effect.Z);
            Pin.Position = position;
            foreach (var part in Parts)
            {
                foreach (var model in part.Models)
                {
                    model.Position = position;
                    model.Rotation = part.IsTurned
                        ? new Vector3(effect.RotationX, effect.RotationY, effect.RotationZ)
                        : Vector3.Zero;
                }
            }
        }
    }
}
