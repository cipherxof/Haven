using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Avalonia3DControl.Core.Models;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;
using HavenStudio.Formats.Geo;
using HavenStudio.Navigation;
using HavenStudio.Extensions;
using HavenStudio.Services;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.Navigation;

public sealed record NavigationOutlineItem(string Key, string Label, object? Entity,
    int ZoneIndex = -1, int NodeIndex = -1, IReadOnlyList<NavigationOutlineItem>? Items = null)
{
    public IReadOnlyList<NavigationOutlineItem> Children => Items ?? [];
}

/// <summary>An outgoing link of the selected movement node.</summary>
public sealed record NavigationLinkItem(int Slot, int Distance, ushort Flags)
{
    public string Name => $"Node {Slot}";
    public string DistanceText => Distance.ToString("N0", CultureInfo.InvariantCulture);
}

public sealed class NavigationEditorViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly NavigationSceneController _controller;
    private readonly EditHistory _history;
    private NavigationOutlineItem? _selected;
    private bool _disposed;
    private Guid? _zonId, _nv2Id;
    private WorkspacePath? _zonPath, _nv2Path;
    private long _zonRevision = -1;
    public NavigationEditorViewModel(NavigationSceneController controller, EditHistory history)
    {
        _controller = controller; _history = history;
        controller.Changed += OnChanged;
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<IReadOnlyList<Model3D>>? FocusRequested;
    public event Action? SelectionChanged;
    public event Action? FilterChanged;
    public event Action? RouteChanged;
    public NavigationSceneFilter Filter { get; private set; } = new();
    public bool IsFiltered => Filter != new NavigationSceneFilter();
    public string MinimumY { get; set; } = string.Empty;
    public string MaximumY { get; set; } = string.Empty;
    public IReadOnlyList<NavigationOutlineItem> Outline { get; private set; } = [];
    public IReadOnlyList<WorkspacePath> Candidates => _controller.Candidates;
    public WorkspacePath? SelectedCandidate { get; set; }
    public sealed record NavigationGenerationSource(GeomFile Geometry, IWorkspaceCatalog Workspace, WorkspacePath SourcePath);

    /// <summary>Wired by the map editor to the loaded collision document.</summary>
    public Func<NavigationGenerationSource?>? SourceFactory { get; set; }
    public bool CanGenerate => SourceFactory?.Invoke() is not null && !_controller.IsDirty;
    public string Summary => string.Join(" · ", new[]
    {
        _controller.Zon is { } z ? $"{z.Path.FileName}{(z.IsDirty ? " *" : "")}" : null,
        _controller.Nv2 is { } n ? $"{n.Path.FileName}{(n.IsDirty ? " *" : "")}" : null
    }.Where(s => s != null));
    public NavigationOutlineItem? Selected
    {
        get => _selected;
        set { _selected = value; RefreshInspector(); }
    }
    public bool CanEditNode => _selected?.NodeIndex >= 0 && _selected.Entity is ZonNode;
    public string SelectedSlotText => _selected is { NodeIndex: >= 0 } item ? item.NodeIndex.ToString(CultureInfo.InvariantCulture) : string.Empty;
    public string Title => SceneTreeText.Describe(_selected ?? (object)string.Empty).Title;
    public ZonDocumentSession? ZonDocument => _controller.Zon;
    public Nv2DocumentSession? Nv2Document => _controller.Nv2;
    public string Subtitle => _selected is { ZoneIndex: >= 0 } item && _controller.Zon is { } zon
        ? item.NodeIndex >= 0 ? $"Zone {zon.Document.Zones[item.ZoneIndex].ZoneId} in {zon.Path.FileName}" : $"Movement zone in {zon.Path.FileName}"
        : _selected?.Entity is ZonDocumentSession ? "Movement graph"
        : _selected?.Entity is Nv2DocumentSession ? "Fine navigation"
        : _controller.Nv2?.Path.FileName ?? string.Empty;
    public IReadOnlyList<NavigationLinkItem> Links => _selected?.Entity is ZonNode node && CanEditNode
        ? node.Links.Take(node.LinkCount).Select(link => new NavigationLinkItem(link.LinkId, link.Distance, link.Flags)).ToArray()
        : [];
    public bool HasLinks => Links.Count > 0;
    public bool HasNoLinks => CanEditNode && !HasLinks;

    /// <summary>The previewed route as node array slots, empty when none is shown.</summary>
    public IReadOnlyList<int> Route { get; private set; } = [];
    public bool HasRoute => Route.Count > 0;
    public string RouteText => string.Join(" › ", Route);
    public string Inspector { get; private set; } = "Select a navigation document, zone, cell or link.";
    public string Status { get; private set; } = string.Empty;
    public string X { get; set; } = "0";
    public string Y { get; set; } = "0";
    public string Z { get; set; } = "0";
    public string SizeX { get; set; } = "0";
    public string SizeY { get; set; } = "0";
    public string SizeZ { get; set; } = "0";
    public string TargetNode { get; set; } = "0";
    /// <summary>Distance for a new link; when empty, the distance between the two nodes.</summary>
    public string Distance { get; set; } = string.Empty;
    public bool Reciprocal { get; set; } = true;
    public string NodeStride { get; set; } = "";

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    private void OnChanged()
    {
        if (_disposed) return;
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnChanged); return; }
        if (_zonId is { } oldZon && oldZon != _controller.Zon?.Id) _history.RemoveOwner(oldZon);
        if (_nv2Id is { } oldNv2 && oldNv2 != _controller.Nv2?.Id) _history.RemoveOwner(oldNv2);
        if (SelectedCandidate == null || !Candidates.Contains(SelectedCandidate)) SelectedCandidate = Candidates.FirstOrDefault();
        bool reload = _zonPath != _controller.Zon?.Path || _nv2Path != _controller.Nv2?.Path || _zonId != _controller.Zon?.Id || _nv2Id != _controller.Nv2?.Id || _zonRevision != (_controller.Zon?.Revision ?? -1);
        if (reload)
        {
            if (_zonId != _controller.Zon?.Id || _nv2Id != _controller.Nv2?.Id)
            { Filter = new(); MinimumY = MaximumY = string.Empty; FilterChanged?.Invoke(); }
            _zonPath = _controller.Zon?.Path; _nv2Path = _controller.Nv2?.Path;
            _zonId = _controller.Zon?.Id; _nv2Id = _controller.Nv2?.Id; _zonRevision = _controller.Zon?.Revision ?? -1;
            string? key = _selected?.Key;
            var roots = new List<NavigationOutlineItem>();
            if (_controller.Zon is { } zon)
            {
                var diagnostics = ZonGraphValidator.Validate(zon.Document);
                roots.Add(new($"{zon.Id}", zon.Path.FileName, zon, Items: zon.Document.Zones.Select((zone, z) =>
                    new NavigationOutlineItem($"{zon.Id}/{z}", $"Zone {zone.ZoneId} · {zone.NameHash:X8} ({zone.Nodes.Count})", zone, z,
                        Items: zone.Nodes.Select((node, n) => new NavigationOutlineItem($"{zon.Id}/{z}/{n}",
                            $"Node {node.NodeId} · {node.NameHash:X8}{(diagnostics.Any(d => d.ZoneIndex == z && d.NodeIndex == n) ? " !" : "")}", node, z, n)).ToArray())).ToArray()));
            }
            if (_controller.Nv2 is { } nv2)
            {
                roots.Add(new($"{nv2.Id}", nv2.Path.FileName, nv2, Items: nv2.Document.Groups.Select(group =>
                    new NavigationOutlineItem($"{nv2.Id}/g{group.Chunk.Offset}", $"Group {group.GroupId:X8} · {group.ChildCount} children", group,
                        Items: nv2.Document.Bsps.Where(b => group.Chunk.Children.Any(c => c.Offset == b.ChunkOffset)).SelectMany(b => b.Cells)
                        .Select(cell => new NavigationOutlineItem($"{nv2.Id}/c{cell.SourceOffset}", $"Cell {group.FirstNodeId + (uint)cell.Index} · {cell.Portals.Count} links", cell,
                            Items: cell.Portals.Select(portal => new NavigationOutlineItem($"{nv2.Id}/p{portal.SourceOffset}",
                                $"Link {portal.RecordIndex} → {portal.DestinationId:X8}", portal)).ToArray())).ToArray())).ToArray()));
            }
            Outline = roots;
            _selected = Walk(roots).FirstOrDefault(i => i.Key == key);
            RefreshInspector();
        }
        Notify();
    }
    private static IEnumerable<NavigationOutlineItem> Walk(IEnumerable<NavigationOutlineItem> items)
    {
        foreach (var item in items) { yield return item; foreach (var child in Walk(item.Children)) yield return child; }
    }
    private void RefreshInspector()
    {
        SetRoute([]);
        Inspector = _selected?.Entity switch
        {
            ZonDocumentSession s => $"{s.Path}\n{s.Document.Endianness} · version {s.Document.Version:X8}\n{ZonGraphValidator.Validate(s.Document).Count} diagnostics\nPosition edits preserve authored distances. Node/zone creation and deletion await relocation and reference verification.",
            Nv2DocumentSession s => $"{s.Path}\n{s.Document.Endianness} · version {s.Document.Version:X4}\n{s.EditCapability}\nOpaque chunks: {string.Join(", ", s.Document.UnknownChunkTypes)}",
            ZonZone z => $"Zone ID {z.ZoneId} · hash {z.NameHash:X8}\nNodes @0x{z.NodeOffset:X} · costs @0x{z.MapOffset:X}\n{z.MapCosts.Count} stored costs",
            ZonNode n => NodeDetails(n),
            Nv2GroupView g => $"Group {g.GroupId:X8} @0x{g.Chunk.Offset:X}\nChild type {g.ChildType} · first node {g.FirstNodeId}\n{g.ExportLinks.Count} exports · {g.Routes.Count} routes\n{string.Join("; ", g.Routes.Select(r => $"@{r.SourceOffset:X}: {r.NodeCount} nodes / {r.StoredPairCount} pairs / {r.Flags:X8}"))}\nBounds: {(g.PortalBounds is { } b ? b.ToString() : "unknown / empty")}\nCell surface reconstruction unsupported.",
            Nv2Cell c => $"Cell index {c.Index} @0x{c.SourceOffset:X}\nFlags 0x{c.Flags:X8} · opaque header {c.OpaqueHeader}\n{c.Portals.Count} link records",
            Nv2Portal p => $"Link @0x{p.SourceOffset:X} → 0x{p.DestinationId:X8}\nFlags 0x{p.Flags:X8} · attributes 0x{p.Attributes:X8}\nPosition {p.Position}\nDirection {p.Direction}\nHalf width {p.HalfWidth:R} · height {p.Height:R}\n{(Nv2Geometry.TryGetQuad(p, out _, out _, out _, out _) ? "Finite portal extent decoded." : "Finite portal quad unsupported / invalid; raw fields retained.")}\nEditing blocked until spatial/route/safety dependencies are verified.",
            _ => "Select a navigation document, zone, cell or link."
        };
        if (_selected?.Entity is ZonNode node) LoadNodeFields(node);
        Notify();
        SelectionChanged?.Invoke();
    }
    private string NodeDetails(ZonNode n)
    {
        var zone = _controller.Zon!.Document.Zones[_selected!.ZoneIndex];
        return $"Node ID {n.NodeId} · array slot {_selected.NodeIndex} @0x{zone.NodeOffset + _selected.NodeIndex * 0x84:X}\nHash {n.NameHash:X8} · flags {n.Flags:X8}\nSize semantics remain under audit; values are authored fields.\n" +
            string.Join("\n", n.Links.Take(n.LinkCount).Select(l => $"→ {l.LinkId} · distance {l.Distance} · flags {l.Flags:X4}")) + "\n" +
            string.Join("\n", ZonGraphValidator.Validate(_controller.Zon.Document).Where(d => d.ZoneIndex == _selected.ZoneIndex && (d.NodeIndex == null || d.NodeIndex == _selected.NodeIndex)).Select(d => d.Message));
    }
    private static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static float Parse(string text) => float.Parse(text, CultureInfo.InvariantCulture);
    private void Run(Action action)
    {
        try { action(); Status = string.Empty; }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or FormatException or OverflowException or InvalidOperationException) { Status = e.Message; }
        Notify();
    }
    public void ApplyHeightFilter() => Run(() =>
    {
        float? min = string.IsNullOrWhiteSpace(MinimumY) ? null : Parse(MinimumY);
        float? max = string.IsNullOrWhiteSpace(MaximumY) ? null : Parse(MaximumY);
        if (min is { } a && !float.IsFinite(a) || max is { } b && !float.IsFinite(b) || min > max)
            throw new InvalidDataException("Use finite, ordered height limits or leave either limit empty.");
        Filter = Filter with { MinimumY = min, MaximumY = max };
        FilterChanged?.Invoke();
    });
    public void IsolateSelection() => Run(() =>
    {
        Filter = _selected?.Entity switch
        {
            ZonZone or ZonNode => Filter with { ZoneIndex = _selected.ZoneIndex, PortalOffsets = null },
            Nv2Portal p => Filter with { ZoneIndex = null, PortalOffsets = new HashSet<int> { p.SourceOffset } },
            Nv2Cell c => Filter with { ZoneIndex = null, PortalOffsets = c.Portals.Select(p => p.SourceOffset).ToHashSet() },
            Nv2GroupView g => Filter with { ZoneIndex = null, PortalOffsets = _controller.Nv2!.Document.Portals
                .Where(p => p.SourceOffset >= g.Chunk.Offset && p.SourceOffset < g.Chunk.Offset + 16 + g.Chunk.PayloadSize)
                .Select(p => p.SourceOffset).ToHashSet() },
            _ => Filter
        };
        FilterChanged?.Invoke();
    });
    public void ClearFilter() { Filter = new(); MinimumY = MaximumY = string.Empty; FilterChanged?.Invoke(); Notify(); }
    public void ApplyNode() => Run(() =>
    {
        if (!CanEditNode) return;
        _controller.Zon!.EditNode(_selected!.ZoneIndex, _selected.NodeIndex,
            new(Parse(X), Parse(Y), Parse(Z)), new(Parse(SizeX), Parse(SizeY), Parse(SizeZ)), _history);
    });
    /// <summary>Applies typed position and size values, if any of them changed.</summary>
    public void ApplyNodeEdits()
    {
        if (_selected?.Entity is ZonNode node && CanEditNode &&
            (X != F(node.Position.X) || Y != F(node.Position.Y) || Z != F(node.Position.Z) ||
             SizeX != F(node.Size.X) || SizeY != F(node.Size.Y) || SizeZ != F(node.Size.Z)))
        {
            ApplyNode();
        }
    }
    public void RevertNodeEdits()
    {
        if (_selected?.Entity is ZonNode node) LoadNodeFields(node);
        Notify();
    }
    private void LoadNodeFields(ZonNode node)
    {
        X = F(node.Position.X); Y = F(node.Position.Y); Z = F(node.Position.Z);
        SizeX = F(node.Size.X); SizeY = F(node.Size.Y); SizeZ = F(node.Size.Z);
    }
    public void SetLink(bool disconnect) => Run(() =>
    {
        if (!CanEditNode) return;
        int target = int.Parse(TargetNode, CultureInfo.InvariantCulture);
        int? distance = disconnect ? null
            : string.IsNullOrWhiteSpace(Distance) ? MeasureNewLink(target)
            : int.Parse(Distance, CultureInfo.InvariantCulture);
        _controller.Zon!.SetLink(_selected!.ZoneIndex, _selected.NodeIndex, target, distance, Reciprocal, _history);
    });
    /// <summary>
    /// Every link in the shipped files stores the straight distance between its nodes, rounded down.
    /// An existing link may have been tuned by hand, so it is never measured again.
    /// </summary>
    private int MeasureNewLink(int target)
    {
        var nodes = _controller.Zon!.Document.Zones[_selected!.ZoneIndex].Nodes;
        if (target < 0 || target >= nodes.Count)
            throw new InvalidDataException($"This zone has no node {target}.");
        var from = nodes[_selected.NodeIndex];
        var to = nodes[target];
        if (from.Links.Take(from.LinkCount).Any(link => link.LinkId == to.NodeId))
            throw new InvalidDataException($"Node {_selected.NodeIndex} is already linked to node {target}. Change the distance in its list of links.");
        double x = from.Position.X - to.Position.X, y = from.Position.Y - to.Position.Y, z = from.Position.Z - to.Position.Z;
        return Math.Max(1, checked((int)Math.Sqrt(x * x + y * y + z * z)));
    }
    /// <summary>Links the selected node to another one with the distance between them.</summary>
    public void ConnectTo(int slot)
    {
        var typed = Distance;
        (TargetNode, Distance) = (slot.ToString(CultureInfo.InvariantCulture), string.Empty);
        SetLink(false);
        Distance = typed;
        Notify();
    }
    /// <summary>Changes the authored distance of an existing link and leaves the fields for new links alone.</summary>
    public void SetLinkDistance(int slot, string distance)
    {
        if (!CanEditNode) return;
        var (target, authored, reciprocal) = (TargetNode, Distance, Reciprocal);
        var node = _controller.Zon!.Document.Zones[_selected!.ZoneIndex].Nodes[slot];
        var linksBack = node.Links.Take(node.LinkCount).Any(link => link.LinkId == _selected.NodeIndex);
        // Reweighting a one-way link must not create the way back.
        (TargetNode, Distance, Reciprocal) = (slot.ToString(CultureInfo.InvariantCulture), distance, reciprocal && linksBack);
        SetLink(false);
        (TargetNode, Distance, Reciprocal) = (target, authored, reciprocal);
        Notify();
    }
    public void DisconnectFrom(int slot)
    {
        TargetNode = slot.ToString(CultureInfo.InvariantCulture);
        SetLink(true);
    }
    public void RouteTo(int slot)
    {
        TargetNode = slot.ToString(CultureInfo.InvariantCulture);
        PreviewRoute();
    }
    public void SelectSlot(int slot)
    {
        if (_selected is { ZoneIndex: >= 0 } item) SelectPrimitive(new NavigationPrimitive(false, item.ZoneIndex, slot, 0));
    }
    public void ClearStatus()
    {
        Status = string.Empty;
        Notify();
    }
    private void SetRoute(IReadOnlyList<int> route)
    {
        if (Route.Count == 0 && route.Count == 0) return;
        Route = route;
        RouteChanged?.Invoke();
    }
    public void LocateInNv2() => Run(() =>
    {
        if (_selected?.Entity is not ZonNode node || _controller.Nv2 is not { } session) return;
        if (!session.Document.SupportsPortalGeometry) throw new InvalidOperationException("This NV2 version has no verified position query.");
        var hits = new List<string>();
        foreach (var bsp in session.Document.Bsps.Where(b => b.ChildType == 2))
        {
            if (Nv2Geometry.FindCell(bsp, new(node.Position.X, node.Position.Y, node.Position.Z)) is not { } cell) continue;
            var group = session.Document.Groups.First(g => g.Chunk.Children.Any(c => c.Offset == bsp.ChunkOffset));
            hits.Add($"Group {group.GroupId:X8}, cell {group.FirstNodeId + (uint)cell}, block @0x{bsp.Cells[cell].SourceOffset:X}");
        }
        Inspector = "Static BSP position lookup:\n" + (hits.Count == 0 ? "No enabled cell found." : string.Join("\n", hits)) +
            "\nMembership does not establish route connectivity or physical clearance.";
    });
    public void PreviewRoute() => Run(() =>
    {
        if (!CanEditNode) return;
        SetRoute([]);
        var zone = _controller.Zon!.Document.Zones[_selected!.ZoneIndex];
        var route = ZonCostBuilder.PreviewRoute(zone, _selected.NodeIndex, int.Parse(TargetNode, CultureInfo.InvariantCulture));
        SetRoute(route);
    });
    public async Task OpenCandidateAsync()
    {
        if (SelectedCandidate is { } path && (_controller.Zon?.Workspace ?? _controller.Nv2?.Workspace ?? _controller.Workspace) is { } workspace)
            await _controller.LoadAsync(workspace, path);
    }
    public async Task SaveAsync(CancellationToken token = default)
    {
        if (_controller.Zon is { IsDirty: true } zon) await zon.SaveAsync(token);
        if (_controller.Nv2 is { IsDirty: true } nv2) await nv2.SaveAsync(token);
        Notify();
    }
    public async Task GenerateNavigationAsync(CancellationToken token = default)
    {
        if (_controller.IsDirty)
            throw new InvalidOperationException("Save or discard navigation edits before generating.");
        var source = SourceFactory?.Invoke()
            ?? throw new InvalidOperationException("Load a GEOM in the collision editor first.");
        if (source.SourcePath.IsArchiveEntry)
            throw new NotSupportedException("Generate navigation from a GEOM on the file system, not from an archive entry.");
        // A ZON already loaded from the same stage directory calibrates the floor Y
        // band, so generation stays on the levels the game actually routes enemies on.
        NavBuildOptions? buildOptions = _controller.Zon is { } reference &&
            reference.Path.IsSameDirectoryAs(source.SourcePath)
            ? NavigationGenerator.FromReferenceZon(reference.Document)
            : null;
        if (!string.IsNullOrWhiteSpace(NodeStride))
        {
            if (!int.TryParse(NodeStride.Trim(), out int stride) || stride < 1 || stride > 512)
                throw new InvalidOperationException("Node stride must be a whole number between 1 and 512.");
            buildOptions = (buildOptions ?? new NavBuildOptions()) with { NodeStride = stride };
        }
        var result = await Task.Run(() => NavigationGenerator.Generate(
            source.Geometry, buildOptions,
            new ZonGenerateOptions { Endianness = source.Workspace.Endianness },
            new Nv2GenerateOptions { Endianness = source.Workspace.Endianness }), token);
        string stem = Path.GetFileNameWithoutExtension(source.SourcePath.FileName);
        string directory = Path.GetDirectoryName(source.Workspace.GetRelativePath(source.SourcePath.PhysicalPath)) ?? string.Empty;
        var zonPath = WorkspacePath.Physical(source.Workspace.GetPhysicalPath(Path.Combine(directory, stem + ".gen.zon")));
        var nv2Path = WorkspacePath.Physical(source.Workspace.GetPhysicalPath(Path.Combine(directory, stem + ".gen.nv2")));
        await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            if (source.Workspace.Snapshot?.TryGetFile(zonPath, out _) == true) source.Workspace.Replace(zonPath, result.Zon);
            else source.Workspace.Create(zonPath, result.Zon);
            if (source.Workspace.Snapshot?.TryGetFile(nv2Path, out _) == true) source.Workspace.Replace(nv2Path, result.Nv2);
            else source.Workspace.Create(nv2Path, result.Nv2);
        }, token);
        await _controller.LoadAsync(source.Workspace, zonPath, token);
        await _controller.LoadAsync(source.Workspace, nv2Path, token);
        _controller.RefreshCandidates(source.Workspace, source.SourcePath, null);
        Status = $"Generated {result.Graph.Nodes.Length} nodes / {result.Graph.Edges.Length} links (node stride {result.Options.NodeStride}); wrote {zonPath.FileName} and {nv2Path.FileName}.";
        Notify();
    }
    public void NotifySourceChanged() => Notify();
    public async Task ExportConvertedAsync(WorkspacePath destination, Endianness endian)
    {
        if (destination.Extension != SelectedExtension) throw new InvalidDataException("Choose the selected document's format extension.");
        byte[] bytes;
        IWorkspaceCatalog workspace;
        if (SelectedExtension == ".nv2" && _controller.Nv2 is { } nv2)
        {
            bytes = nv2.Document.ToArray(endian);
            _ = Nv2File.Read(new MemoryStream(bytes, writable: false));
            workspace = nv2.WorkspaceForDestination(destination);
        }
        else if (_controller.Zon is { } zon)
        {
            bytes = zon.Document.ToArray(endian);
            _ = ZonFile.Read(new MemoryStream(bytes, writable: false));
            workspace = zon.WorkspaceForDestination(destination);
        }
        else return;
        await Task.Run(() => workspace.Create(destination, bytes));
        Status = $"Exported {endian}-endian copy; source version retained.";
        Notify();
    }
    public Task SaveSelectedAsAsync(WorkspacePath destination) => _selected?.Entity is Nv2DocumentSession ||
        _selected?.Entity is Nv2GroupView or Nv2Cell or Nv2Portal
        ? _controller.Nv2!.SaveAsAsync(destination) : _controller.Zon is { } zon ? zon.SaveAsAsync(destination) : Task.CompletedTask;
    public string? SelectedExtension => _selected?.Entity is Nv2DocumentSession or Nv2GroupView or Nv2Cell or Nv2Portal ? ".nv2" : _controller.Zon != null ? ".zon" : null;
    public void Discard() { _controller.DiscardAndReset(); }
    public void SelectPrimitive(NavigationPrimitive primitive)
    {
        string key = primitive.IsNv2 ? $"{_controller.Nv2?.Id}/p{primitive.SourceOffset}" :
            $"{_controller.Zon?.Id}/{primitive.ZoneIndex}/{primitive.NodeIndex}";
        Selected = Walk(Outline).FirstOrDefault(item => item.Key == key);
    }
    /// <summary>File rows and empty zones, cells and groups have no place to move the camera to.</summary>
    public bool CanFocus => SelectionBounds().Count > 0;
    public void Focus() => FocusRequested?.Invoke(SelectionBounds());
    private IReadOnlyList<Model3D> SelectionBounds() => _selected?.Entity switch
    {
        // Far enough away to see the nodes around it.
        ZonNode node => NodeBoundsModels([node], 2500),
        ZonZone zone => NodeBoundsModels(zone.Nodes),
        Nv2Portal portal => PortalBoundsModels([portal]),
        Nv2Cell cell => PortalBoundsModels(cell.Portals),
        Nv2GroupView group => group.PortalBounds is { } bounds ? BoundsModel(bounds.Min, bounds.Max) : [],
        _ => []
    };
    public static IReadOnlyList<Model3D> NodeBoundsModels(IEnumerable<ZonNode> nodes, float margin = 100)
    {
        var points = nodes.Select(n => new Nv2Vector(n.Position.X, n.Position.Y, n.Position.Z)).Where(Nv2Geometry.IsFinite).ToArray();
        if (points.Length == 0) return [];
        return BoundsModel(new(points.Min(p => p.X) - margin, points.Min(p => p.Y) - margin, points.Min(p => p.Z) - margin),
            new(points.Max(p => p.X) + margin, points.Max(p => p.Y) + margin, points.Max(p => p.Z) + margin));
    }
    private static IReadOnlyList<Model3D> PortalBoundsModels(IEnumerable<Nv2Portal> portals) =>
        Nv2Geometry.PortalBounds(portals) is { } b ? BoundsModel(b.Min, b.Max) : [];
    private static IReadOnlyList<Model3D> BoundsModel(Nv2Vector min, Nv2Vector max) =>
        [new Model3D { Name = "NavigationFocusBounds", Positions = [min.X, min.Y, min.Z, max.X, max.Y, max.Z], VertexCount = 2 }];
    public void Dispose() { _disposed = true; _controller.Changed -= OnChanged; }
}
