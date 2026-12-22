using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia3DControl.Core.Models;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.Navigation;

/// <summary>Owns navigation identity and publishes only complete, current loads.</summary>
public sealed class NavigationSceneController : IDisposable
{
    private long _loadGeneration;
    private CancellationTokenSource? _loadCancellation;
    private bool _disposed;
    private IWorkspaceCatalog? _workspace;
    public IWorkspaceCatalog? Workspace => _workspace;
    public ZonDocumentSession? Zon { get; private set; }
    public Nv2DocumentSession? Nv2 { get; private set; }
    public IReadOnlyList<Model3D> Nv2Models { get; private set; } = [];
    public IReadOnlyDictionary<Model3D, IReadOnlyList<NavigationPrimitive>> Nv2Picking { get; private set; } = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
    public IReadOnlyList<WorkspacePath> Candidates { get; private set; } = [];
    public string Status { get; private set; } = string.Empty;
    public bool IsDirty => Zon?.IsDirty == true || Nv2?.IsDirty == true;
    public event Action? Changed;

    public void Reset()
    {
        if (IsDirty) throw new InvalidOperationException("Navigation has unsaved edits. Save Map or discard navigation edits before changing workspace/stage.");
        CancelLoad();
        SetDocuments(null, null, []);
        Candidates = [];
        _workspace = null;
        Status = string.Empty;
        Changed?.Invoke();
    }

    public void DiscardAndReset()
    {
        CancelLoad();
        SetDocuments(null, null, []);
        Candidates = [];
        _workspace = null;
        Status = "Navigation documents closed; unsaved navigation edits discarded.";
        Changed?.Invoke();
    }

    private (long Generation, CancellationToken Token) BeginLoad(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        CancelLoad();
        _loadCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        return (_loadGeneration, _loadCancellation.Token);
    }
    private void CancelLoad()
    {
        Interlocked.Increment(ref _loadGeneration);
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = null;
    }
    private bool Current(long generation, CancellationToken token) =>
        !_disposed && !token.IsCancellationRequested && generation == Volatile.Read(ref _loadGeneration);

    public static IReadOnlyList<WorkspacePath> DiscoverCandidates(IWorkspaceCatalog workspace, WorkspacePath? anchor, string? stem)
    {
        var paths = workspace.Snapshot?.Files.Where(f => f.Extension is ".zon" or ".nv2")
            .Select(f => f.Path).ToArray() ?? [];
        if (anchor != null) paths = paths.Where(p => p.IsSameDirectoryAs(anchor)).ToArray();
        else if (!string.IsNullOrEmpty(stem))
        {
            var exact = paths.Where(p => Path.GetFileNameWithoutExtension(p.FileName).Equals(stem, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (exact.Length > 0)
                paths = paths.Where(p => exact.Any(e => e.IsSameDirectoryAs(p))).ToArray();
        }
        return paths.OrderBy(p => p.ToString(), StringComparer.Ordinal).ToArray();
    }

    private static WorkspacePath? Choose(IReadOnlyList<WorkspacePath> paths, string extension, string? stem)
    {
        var candidates = paths.Where(p => p.Extension == extension).ToArray();
        var exact = candidates.Where(p => Path.GetFileNameWithoutExtension(p.FileName).Equals(stem, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length == 1) return exact[0];
        return exact.Length == 0 && candidates.Length == 1 ? candidates[0] : null;
    }

    public void RefreshCandidates(IWorkspaceCatalog workspace, WorkspacePath? anchor, string? stem)
    {
        Candidates = DiscoverCandidates(workspace, anchor, stem);
        Changed?.Invoke();
    }

    public async Task DiscoverAsync(IWorkspaceCatalog workspace, WorkspacePath? anchor, string? stem, CancellationToken cancellationToken = default)
    {
        if (IsDirty) throw new InvalidOperationException("Save or discard navigation edits before discovering another stage.");
        var (generation, token) = BeginLoad(cancellationToken);
        _workspace = workspace;
        SetDocuments(null, null, []);
        Candidates = DiscoverCandidates(workspace, anchor, stem);
        var zonPath = Choose(Candidates, ".zon", stem);
        var nv2Path = Choose(Candidates, ".nv2", stem);
        // Independent unique candidates in different containers are not companions.
        if (zonPath != null && nv2Path != null && !zonPath.IsSameDirectoryAs(nv2Path)) zonPath = nv2Path = null;
        Status = Candidates.Count == 0 ? "No navigation files in the active stage directory." :
            (zonPath == null && Candidates.Any(p => p.Extension == ".zon") || nv2Path == null && Candidates.Any(p => p.Extension == ".nv2"))
            ? "Multiple navigation candidates. Select a document to open." : string.Empty;
        Changed?.Invoke();
        try
        {
            var loaded = await Task.Run(() =>
            {
                var errors = new List<string>();
                ZonDocumentSession? zon = null;
                Nv2DocumentSession? nv2 = null;
                try { if (zonPath != null) zon = ZonDocumentSession.Load(workspace, zonPath); }
                catch (Exception e) when (e is InvalidDataException or IOException or OverflowException) { errors.Add($"{zonPath}: {e.Message}"); }
                token.ThrowIfCancellationRequested();
                try { if (nv2Path != null) nv2 = Nv2DocumentSession.Load(workspace, nv2Path); }
                catch (Exception e) when (e is InvalidDataException or IOException or OverflowException) { errors.Add($"{nv2Path}: {e.Message}"); }
                var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
                var models = nv2 == null ? [] : NavigationSceneBuilder.BuildNv2Models(nv2.Document, true, picks);
                return (zon, nv2, models, picks, errors);
            }, token);
            if (!Current(generation, token)) return;
            SetDocuments(loaded.zon, loaded.nv2, loaded.models);
            Nv2Picking = loaded.picks;
            if (loaded.errors.Count > 0) Status = string.Join("; ", loaded.errors);
            Changed?.Invoke();
        }
        catch (OperationCanceledException) when (!Current(generation, token)) { }
    }

    public async Task LoadAsync(IWorkspaceCatalog workspace, WorkspacePath path, CancellationToken cancellationToken = default)
    {
        if (path.Extension is not (".zon" or ".nv2")) throw new ArgumentException("Select a ZON or NV2 file.", nameof(path));
        if (IsDirty) throw new InvalidOperationException("Save or discard navigation edits before replacing navigation documents.");
        var (generation, token) = BeginLoad(cancellationToken);
        try
        {
            var loaded = await Task.Run(() =>
            {
                ZonDocumentSession? zon = path.Extension == ".zon" ? ZonDocumentSession.Load(workspace, path) : null;
                Nv2DocumentSession? nv2 = path.Extension == ".nv2" ? Nv2DocumentSession.Load(workspace, path) : null;
                token.ThrowIfCancellationRequested();
                var picks = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
                var models = nv2 == null ? [] : NavigationSceneBuilder.BuildNv2Models(nv2.Document, true, picks);
                return (zon, nv2, models, picks);
            }, token);
            if (!Current(generation, token)) return;
            if (IsDirty)
            {
                Status = $"Navigation load not applied: {path}. The current document was edited while loading; save or discard it first.";
                Changed?.Invoke();
                return;
            }
            bool compatible = _workspace != null && workspace.Endianness == _workspace.Endianness &&
                string.Equals(workspace.RootPath, _workspace.RootPath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
                (Zon == null || Zon.Path.IsSameDirectoryAs(path)) && (Nv2 == null || Nv2.Path.IsSameDirectoryAs(path));
            _workspace = workspace;
            SetDocuments(loaded.zon ?? (compatible ? Zon : null), loaded.nv2 ?? (compatible ? Nv2 : null),
                loaded.nv2 != null ? loaded.models : compatible ? Nv2Models : []);
            if (loaded.nv2 != null) Nv2Picking = loaded.picks;
            else if (!compatible) Nv2Picking = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
            Status = string.Empty;
            Changed?.Invoke();
        }
        catch (OperationCanceledException) when (!Current(generation, token)) { }
        catch (Exception e) when (e is InvalidDataException or IOException or OverflowException)
        {
            if (!Current(generation, token)) return;
            Status = $"Navigation load failed: {path}: {e.Message}";
            Changed?.Invoke();
        }
    }

    private void SetDocuments(ZonDocumentSession? zon, Nv2DocumentSession? nv2, IReadOnlyList<Model3D> models)
    {
        if (Zon != null) Zon.Changed -= OnDocumentChanged;
        if (Nv2 != null) Nv2.Changed -= OnDocumentChanged;
        Zon = zon; Nv2 = nv2; Nv2Models = models;
        if (nv2 == null) Nv2Picking = new Dictionary<Model3D, IReadOnlyList<NavigationPrimitive>>();
        if (Zon != null) Zon.Changed += OnDocumentChanged;
        if (Nv2 != null) Nv2.Changed += OnDocumentChanged;
    }
    private void OnDocumentChanged() => Changed?.Invoke();
    public void Dispose()
    {
        _disposed = true;
        CancelLoad();
        SetDocuments(null, null, []);
    }
}
