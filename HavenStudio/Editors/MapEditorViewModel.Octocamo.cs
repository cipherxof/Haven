using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia3DControl;
using HavenStudio.Formats.Octocamo;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>Several collision polygons that were selected together.</summary>
public sealed record CamoFacesEntity(IReadOnlyList<CollisionGeoPrimViewModel> Faces)
    : MapEntity($"{Faces.Count} faces");

/// <summary>The OctoCamo view of the collision mode.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>A shorter drag is a click.</summary>
    private const double SmallestBox = 4;

    private static readonly ILogger CamoLog = Serilog.Log.ForContext<OctocamoStage>();

    private readonly HashSet<CollisionGeoPrimViewModel> _camoSelection = [];
    private OctocamoStage? _camoStage;
    private byte[]? _camoRegistry;
    private OctocamoPatterns? _camoPatterns;
    private string? _camoPatternFile;
    private bool _camoShowsPatterns;
    private bool _camoNeedsPatternFile;
    private bool _camoLoading;
    private (bool Models, bool Placements) _beforeCamo;
    private Point? _boxStart;
    private Rect _selectionBox;

    /// <summary>Where the list of patterns of the game is, or null when there is no game folder with one.</summary>
    public Func<string?>? FindPatternFile { get; set; }

    public bool IsCamoView
    {
        get => _camoStage != null;
        set => _ = SetCamoViewAsync(value);
    }

    public bool IsCamoCloth
    {
        get => !_camoShowsPatterns;
        set
        {
            if (value)
            {
                _ = ShowCamoPatternsAsync(false);
            }
        }
    }

    public bool IsCamoPattern
    {
        get => _camoShowsPatterns;
        set
        {
            if (value)
            {
                _ = ShowCamoPatternsAsync(true);
            }
        }
    }

    /// <summary>The patterns were wanted, but the game folder did not lead to them.</summary>
    public bool CamoNeedsPatternFile => _camoNeedsPatternFile && IsCamoView;

    /// <summary>What the inspector shows about the camo of the selection.</summary>
    public OctocamoFacesViewModel? Camo { get; private set; }

    public Rect SelectionBox => _selectionBox;
    public bool HasSelectionBox => _selectionBox.Width > 0 || _selectionBox.Height > 0;

    public async Task SetCamoViewAsync(bool enabled)
    {
        if (!enabled)
        {
            LeaveCamoView();
            return;
        }
        if (IsCamoView || _camoLoading || Files is not { } files || _collisionEditor.GeomFile is not { } geometry ||
            _collisionEditor.GeomWorkspacePath is not { } geomPath || !IsCollisionMode)
        {
            OnPropertyChanged(nameof(IsCamoView));
            return;
        }

        _camoLoading = true;
        try
        {
            // The toggle ignores a change of the property while it is still setting it.
            await Task.Yield();
            var table = OctocamoStage.FindTable(files, geomPath);
            if (table == null)
            {
                SetManipulationStatus("This stage has no OctoCamo table (.octt).");
                return;
            }
            var registry = OctocamoStage.FindRegistry(files, geomPath);
            var (tableData, registryData) = await Task.Run(() =>
                (files.ReadAllBytes(table), registry == null ? null : files.ReadAllBytes(registry)));
            if (!ReferenceEquals(files, Files) || !ReferenceEquals(geometry, _collisionEditor.GeomFile) ||
                !IsCollisionMode)
            {
                return;
            }
            var stage = new OctocamoStage(geometry, table, new OctocamoTable(tableData, registryData));

            _camoStage = stage;
            _camoRegistry = registryData;
            _beforeCamo = (VisualModelsVisible, PlacementsVisible);
            VisualModelsVisible = false;
            PlacementsVisible = false;
            CollisionVisible = true;
            NotifyCamoChanged();
            PaintCamo();
            RefreshCamo();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            CamoLog.Warning(exception, "Could not read the camo table");
            SetManipulationStatus($"Could not read the camo table: {exception.Message}");
            return;
        }
        finally
        {
            _camoLoading = false;
            OnPropertyChanged(nameof(IsCamoView));
        }

        // The inspector offers the patterns even while the view shows the cloth.
        await LoadCamoPatternsAsync();
    }

    public async Task ShowCamoPatternsAsync(bool show)
    {
        if (!IsCamoView || _camoShowsPatterns == show)
        {
            return;
        }
        if (show && _camoPatterns == null)
        {
            await Task.Yield();
            await LoadCamoPatternsAsync();
            if (!IsCamoView)
            {
                return;
            }
            _camoNeedsPatternFile = _camoPatterns == null;
            if (_camoNeedsPatternFile)
            {
                SetManipulationStatus(
                    $"The patterns are in {OctocamoPatternFile.FileName} of the game. Choose it with the button above.");
                NotifyCamoChanged();
                return;
            }
        }
        _camoShowsPatterns = show;
        NotifyCamoChanged();
        PaintCamo();
    }

    /// <summary>Reads the patterns from a file that the user chose, or from the game folder.</summary>
    public async Task LoadCamoPatternsAsync(string? chosen = null)
    {
        if (chosen == null && _camoPatterns != null)
        {
            return;
        }
        if ((chosen ?? _camoPatternFile ?? FindPatternFile?.Invoke()) is not { } path)
        {
            return;
        }
        try
        {
            var pictures = await Task.Run(() => OctocamoPatternFile.Read(File.ReadAllBytes(path)));
            _camoPatterns = new OctocamoPatterns(pictures);
            _camoPatternFile = path;
            _camoNeedsPatternFile = false;
            NotifyCamoChanged();
            if (_camoShowsPatterns)
            {
                PaintCamo();
            }
            RefreshCamo();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                              or ArgumentException or OverflowException)
        {
            CamoLog.Warning(exception, "Could not read the patterns from {Path}", path);
            SetManipulationStatus($"Could not read the patterns: {exception.Message}");
        }
    }

    private void LeaveCamoView()
    {
        _boxStart = null;
        SetSelectionBox(default);
        if (_camoStage == null)
        {
            return;
        }
        _camoStage = null;
        _camoRegistry = null;
        _camoShowsPatterns = false;
        _camoNeedsPatternFile = false;
        _camoSelection.Clear();
        _collisionEditor.SetPainter(null);
        VisualModelsVisible = _beforeCamo.Models;
        PlacementsVisible = _beforeCamo.Placements;
        if (_selectedEntity is CamoFacesEntity)
        {
            SetSelectedEntity(null, null);
        }
        RefreshCamo();
        NotifyCamoChanged();
    }

    private void NotifyCamoChanged()
    {
        OnPropertyChanged(nameof(IsCamoView));
        OnPropertyChanged(nameof(IsCamoCloth));
        OnPropertyChanged(nameof(IsCamoPattern));
        OnPropertyChanged(nameof(CamoNeedsPatternFile));
        OnPropertyChanged(nameof(HintText));
    }

    private void PaintCamo()
    {
        if (_camoStage == null)
        {
            return;
        }
        _collisionEditor.SetPainter(new OctocamoPainter(
            _camoStage, _camoShowsPatterns ? _camoPatterns : null, _camoSelection, _sceneHost.ViewportControl));
    }

    /// <summary>Shows the camo of what is selected now, in the viewport and in the inspector.</summary>
    private void RefreshCamo()
    {
        Camo = null;
        if (_camoStage is { } stage)
        {
            CollisionGeoPrimViewModel[] selected = _selectedEntity switch
            {
                CamoFacesEntity entity => [.. entity.Faces],
                PrimEntity { GeoPrim: { } face } when OctocamoStage.CanBeSampled(face) => [face],
                _ => []
            };
            var keys = selected.Select(OctocamoStage.GetStorageKey).ToHashSet();
            var stored = keys.Count == 0 ? [] : AllPolygons()
                .Where(polygon => keys.Contains(OctocamoStage.GetStorageKey(polygon)))
                .ToArray();
            _camoSelection.Clear();
            _camoSelection.UnionWith(stored);
            _collisionEditor.Repaint();
            if (stored.Length > 0)
            {
                Camo = new OctocamoFacesViewModel(
                    stage, _camoPatterns, stored, keys.Count, SetCamoAttributes, SetCamoPattern);
            }
        }
        OnPropertyChanged(nameof(Camo));
    }

    private IEnumerable<CollisionGeoPrimViewModel> AllPolygons() => _collisionEditor.Blocks
        .SelectMany(block => block.Prims)
        .SelectMany(prim => prim.Children)
        .Where(polygon => polygon.Poly != null);

    private void SetCamoAttributes(IReadOnlyList<(CollisionGeoPrimViewModel Polygon, ushort Attribute)> changes)
    {
        var before = changes.Select(change => (change.Polygon, change.Polygon.Poly!.Attribute)).ToArray();
        _history.Execute("change camo of faces", () => Apply(changes), () => Apply(before));

        void Apply(IReadOnlyList<(CollisionGeoPrimViewModel Polygon, ushort Attribute)> attributes)
        {
            _collisionEditor.PaintAfter(() =>
            {
                foreach (var (polygon, attribute) in attributes)
                {
                    polygon.AttributeText = $"0x{attribute:X}";
                }
            });
            RefreshCamo();
        }
    }

    private void SetCamoPattern(uint material, uint pattern)
    {
        if (_camoStage is not { } stage || Files is not { } files)
        {
            return;
        }
        var registry = _camoRegistry;
        byte[] before;
        byte[] after;
        try
        {
            before = files.ReadAllBytes(stage.TablePath);
            after = new OctocamoTable(before, registry).WithPattern(material, pattern, stage.UsedMaterials);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException)
        {
            SetManipulationStatus(exception.Message);
            return;
        }
        _history.Execute("change camo pattern of a material", () => Apply(after), () => Apply(before));

        void Apply(byte[] table)
        {
            files.Edit([new WorkspaceChange(stage.TablePath, table)]);
            stage.Table = new OctocamoTable(table, registry);
            FilesChanged?.Invoke();
            if (ReferenceEquals(stage, _camoStage))
            {
                PaintCamo();
                RefreshCamo();
            }
        }
    }

    /// <summary>Starts a selection box when Shift is held in the camo view.</summary>
    private bool TryStartSelectionBox(Point point, bool isShiftHeld)
    {
        if (!IsCamoView || !isShiftHeld || _activeTool != MapTool.Select)
        {
            return false;
        }
        _boxStart = point;
        return true;
    }

    private bool TryDragSelectionBox(Point point)
    {
        if (_boxStart is not { } start)
        {
            return false;
        }
        SetSelectionBox(new Rect(
            new Point(Math.Min(start.X, point.X), Math.Min(start.Y, point.Y)),
            new Point(Math.Max(start.X, point.X), Math.Max(start.Y, point.Y))));
        return true;
    }

    private bool TryFinishSelectionBox(Point point, OpenGL3DControl control)
    {
        if (!TryDragSelectionBox(point))
        {
            return false;
        }
        var box = _selectionBox;
        _boxStart = null;
        SetSelectionBox(default);

        if (box.Width < SmallestBox && box.Height < SmallestBox)
        {
            // Shift and a click adds a face, or takes it away.
            if (PickEntityAt(point, control) is PrimEntity { GeoPrim: { } face } && OctocamoStage.CanBeSampled(face))
            {
                var key = OctocamoStage.GetStorageKey(face);
                var faces = SelectedFaces().ToList();
                // Equals, because == compares the objects in the keys by reference.
                if (faces.RemoveAll(other => OctocamoStage.GetStorageKey(other).Equals(key)) == 0)
                {
                    faces.Add(face);
                }
                SelectFaces(faces);
            }
            return true;
        }

        var camera = _sceneHost.Scene.Camera;
        var found = SelectionBoxPicker
            .FindTriangles(
                box, control.Bounds.Size, camera.GetViewMatrix() * camera.GetProjectionMatrix(),
                _sceneHost.GetLayerModels(SceneLayer.Collision).Where(model => model.Visible))
            .Select(hit => _collisionEditor.TryResolveHit(new SelectionHit(hit.Model, hit.Triangle, 0), out var selection)
                ? selection.GeoPrim
                : null)
            .OfType<CollisionGeoPrimViewModel>()
            .Where(OctocamoStage.CanBeSampled)
            .DistinctBy(OctocamoStage.GetStorageKey)
            .ToArray();
        SelectFaces(found);
        return true;
    }

    private IEnumerable<CollisionGeoPrimViewModel> SelectedFaces() => _selectedEntity switch
    {
        CamoFacesEntity entity => entity.Faces,
        PrimEntity { GeoPrim: { } face } when OctocamoStage.CanBeSampled(face) => [face],
        _ => []
    };

    private void SelectFaces(IReadOnlyList<CollisionGeoPrimViewModel> faces)
    {
        if (faces is [var face])
        {
            SelectEntity(new PrimEntity(face.ParentPrim, face));
            return;
        }
        _collisionEditor.ClearSelection();
        SetSelectedEntity(faces.Count == 0 ? null : new CamoFacesEntity(faces), null);
    }

    private void SetSelectionBox(Rect box)
    {
        if (_selectionBox == box)
        {
            return;
        }
        _selectionBox = box;
        OnPropertyChanged(nameof(SelectionBox));
        OnPropertyChanged(nameof(HasSelectionBox));
    }
}
