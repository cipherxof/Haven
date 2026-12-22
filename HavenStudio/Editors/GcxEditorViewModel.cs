using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using AvaloniaHex.Document;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Editors;

public sealed class GcxEditorViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<GcxEditorViewModel>();

    private readonly SceneHost _sceneHost;
    private readonly GcxDocumentSession _documentSession;
    private readonly GcxScriptEditor _scriptEditor;
    private readonly GcxModelReferenceScanner _modelReferenceScanner;
    private readonly ProjectModelLoader _projectModelLoader;
    private readonly GcxValidationService _validationService;
    private readonly GcxDecompilationService _decompilationService;

    private IWorkspaceCatalog? _workspace;
    private WorkspaceSnapshot? _workspaceSnapshot;
    private GeomFile? _geometry;
    private CancellationTokenSource? _operationCancellation;
    private string _gcxFileName = "No GCX loaded";
    private string _gcxScriptCount = "-";
    private bool _isBusy;
    private bool _isProgressIndeterminate;
    private double _progressValue;
    private string _progressText = string.Empty;
    private bool _disposed;
    private Dictionary<string, string> _decompiledScripts = new(StringComparer.OrdinalIgnoreCase);
    private GcxModelReferences _projectReferences = GcxModelReferences.Empty;
    private IReadOnlyDictionary<uint, string> _sharedModels = new Dictionary<uint, string>();

    public GcxEditorViewModel(SceneHost sceneHost)
    {
        _sceneHost = sceneHost ?? throw new ArgumentNullException(nameof(sceneHost));
        _documentSession = new GcxDocumentSession();
        _scriptEditor = new GcxScriptEditor(_documentSession);
        _modelReferenceScanner = new GcxModelReferenceScanner();
        _projectModelLoader = new ProjectModelLoader();
        _validationService = new GcxValidationService();
        _decompilationService = new GcxDecompilationService();
        Text = new GclEditorViewModel(_documentSession, GclLanguageStore.Current, ApplyCompiled);
        Text.PropertyChanged += OnTextPropertyChanged;
    }

    /// <summary>The script as editable GCL text.</summary>
    public GclEditorViewModel Text { get; }

    public ObservableCollection<GcxScriptNode> ScriptItems { get; } = [];

    public string GcxFileName => _gcxFileName;
    public string GcxScriptCount => _gcxScriptCount;
    public IBinaryDocument? HexDocument => _scriptEditor.HexDocument;
    public bool HasSelectedScript => _scriptEditor.HasSelectedScript;
    public bool IsDirty => _documentSession.IsDirty || Text.HasPendingEdits;
    public bool IsBusy => _isBusy;
    public bool IsProgressIndeterminate => _isProgressIndeterminate;
    public double ProgressValue => _progressValue;
    public string ProgressText => _progressText;
    public bool HasDocument => _documentSession.HasDocument;
    public SceneLightSettings? SystemLighting => GcxSystemLightParser.Parse(_decompiledScripts.Values);
    public IReadOnlyList<string> ProcedureNames => ScriptItems
        .Select(node => node.Name)
        .ToArray();

    public string? DefaultPlacementProcedureName
    {
        get
        {
            foreach (var node in ScriptItems)
            {
                var sites = new List<GcxPlacementSite>();
                GcxDecompiler.Decompile(node.Script.Bytes, node.Name, SettingsStore.Current.IsMgs3, sites);
                if (sites.Any(site => site.IsModelPlacement))
                {
                    return node.Name;
                }
            }
            return ProcedureNames.FirstOrDefault();
        }
    }

    /// <summary>Opens the stage whose models every other stage can use.</summary>
    public Func<CancellationToken, Task<IWorkspaceCatalog?>>? OpenShared
    {
        set => _projectModelLoader.OpenShared = value;
    }

    /// <summary>The names of the models that every stage can use.</summary>
    public IReadOnlyDictionary<uint, string> SharedModels => _sharedModels;

    /// <summary>Models that the script places but that could not be found.</summary>
    public IReadOnlyCollection<uint> MissingModels => _projectModelLoader.MissingModels;

    /// <summary>Shows models of the script that were missing until now.</summary>
    public void SetSharedModels(IReadOnlyDictionary<uint, string> models)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (models.Count == _sharedModels.Count && models.All(model => _sharedModels.ContainsKey(model.Key)))
        {
            return;
        }
        _sharedModels = models;
        OnPropertyChanged(nameof(SharedModels));
        // A load that is still running opens the shared stage by itself.
        if (!_isBusy && _documentSession.HasDocument && MissingModels.Any(models.ContainsKey))
        {
            _ = RefreshProjectModelsSafelyAsync();
        }
    }

    public IReadOnlyDictionary<uint, WorkspacePath> GetProjectModelPaths()
    {
        return _workspaceSnapshot == null
            ? new Dictionary<uint, WorkspacePath>()
            : ProjectModelLoader.BuildPathLookup(_workspaceSnapshot);
    }

    public void SetWorkspace(IWorkspaceCatalog workspace, WorkspaceSnapshot snapshot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(snapshot);
        CancelPendingModelScan();
        _workspace = workspace;
        _workspaceSnapshot = snapshot;
        _documentSession.SetWorkspace(workspace);
    }

    public void SetGeomFile(GeomFile? geometry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _geometry = geometry;
        if (_documentSession.Document != null)
        {
            _ = RefreshProjectModelsSafelyAsync();
        }
    }

    public Task LoadFromFilePathAsync(string? gcxPath)
    {
        return LoadAsync(string.IsNullOrWhiteSpace(gcxPath)
            ? null
            : WorkspacePath.ParseLegacy(gcxPath));
    }

    public Task LoadFromWorkspacePathAsync(WorkspacePath? gcxPath)
    {
        return LoadAsync(gcxPath);
    }

    /// <summary>The script in the hex editor. Bytes that were typed there are kept when another one is chosen.</summary>
    public GcxScriptNode? SelectedScript
    {
        get => _scriptEditor.SelectedScript;
        set
        {
            // A list clears its selection while its items are replaced.
            if (value != null && !ReferenceEquals(value, _scriptEditor.SelectedScript))
            {
                if (_scriptEditor.CommitHexDocument())
                {
                    _ = RefreshDecompilationAsync(_scriptEditor.SelectedScript, CancellationToken.None);
                    OnPropertyChanged(nameof(IsDirty));
                }
                SelectScript(value);
            }
        }
    }

    private void SelectScript(GcxScriptNode? scriptNode)
    {
        _scriptEditor.Select(scriptNode);
        PublishSelection();
    }

    /// <summary>Saves the script with everything that was changed as text, as bytes or on the map.</summary>
    /// <exception cref="InvalidDataException">The script text has errors.</exception>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (!_documentSession.HasDocument)
        {
            return;
        }

        await CommitHexAsync(cancellationToken);
        if (!await Text.ApplyAsync(cancellationToken))
        {
            throw new InvalidDataException(Text.ApplyError);
        }
        await _documentSession.SaveAsync(cancellationToken);
        UpdateMetadata();
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>Takes over bytes that were typed into the hex editor.</summary>
    public async Task CommitHexAsync(CancellationToken cancellationToken = default)
    {
        if (!_scriptEditor.CommitHexDocument())
        {
            return;
        }
        await RefreshDecompilationAsync(_scriptEditor.SelectedScript, cancellationToken);
        PublishSelection();
        UpdateMetadata();
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>Puts a compiled script in place of the open one and shows its objects on the map.</summary>
    private void ApplyCompiled(byte[] bytes)
    {
        var selected = _scriptEditor.SelectedScript?.Name;
        _documentSession.Replace(bytes);
        _decompiledScripts.Clear();
        PublishLoadedDocument();
        if (ScriptItems.FirstOrDefault(node => node.Name == selected) is { } node)
        {
            SelectScript(node);
        }
        _ = RefreshProjectModelsSafelyAsync();
    }

    private void OnTextPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GclEditorViewModel.HasPendingEdits))
        {
            OnPropertyChanged(nameof(IsDirty));
        }
    }

    public async Task UpdateSelectedProcSizeAsync(CancellationToken cancellationToken = default)
    {
        if (!_scriptEditor.UpdateSelectedProcedureSize())
        {
            return;
        }

        await RefreshDecompilationAsync(_scriptEditor.SelectedScript, cancellationToken);
        PublishSelection();
        OnPropertyChanged(nameof(IsDirty));
    }

    public string? UpdatePlacementPosition(PlacedModelReference placement, OpenTK.Mathematics.Vector3 position)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var binding = placement.Binding;
        if (binding == null)
        {
            return "This placement has no writable GCX source site.";
        }

        try
        {
            var storedPosition = new OpenTK.Mathematics.Vector3(
                MathF.Round(position.X),
                MathF.Round(position.Y),
                MathF.Round(position.Z));
            var previousSite = binding.Site;
            var result = GcxPlacementWriter.WritePosition(binding.Script.Bytes, previousSite, storedPosition);
            var refreshedSites = new List<GcxPlacementSite>();
            var text = GcxDecompiler.Decompile(result.Bytes, binding.ScriptName, SettingsStore.Current.IsMgs3, refreshedSites);
            var refreshedSite = refreshedSites
                .Where(site => site.CommandHash == previousSite.CommandHash &&
                    site.ModelHash == previousSite.ModelHash)
                .OrderBy(site => Math.Abs(site.CommandOffset - previousSite.CommandOffset))
                .FirstOrDefault();
            if (refreshedSite == null)
            {
                throw new InvalidDataException("The rewritten placement could not be found in the GCX script.");
            }

            _scriptEditor.ReplaceScriptBytes(binding.Script, result.Bytes);
            binding.Site = refreshedSite;
            placement.Position = storedPosition;
            _decompiledScripts[binding.ScriptName] = text;
            _documentSession.MarkDirty();
            UpdateMetadata();
            PublishSelection();
            OnPropertyChanged(nameof(IsDirty));
            return null;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or OverflowException)
        {
            return exception.Message;
        }
    }

    public string? UpdatePlacementModelHash(PlacedModelReference placement, uint modelHash)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var binding = placement.Binding;
        if (binding == null)
        {
            return "This placement has no writable GCX source site.";
        }

        try
        {
            var previousSite = binding.Site;
            var previousModelSite = binding.ModelSite;
            var affectedPlacements = _projectReferences.PlacedModels
                .Where(candidate => SharesModelSite(candidate, binding.Script, previousModelSite))
                .Distinct()
                .ToList();
            if (!affectedPlacements.Contains(placement))
            {
                affectedPlacements.Add(placement);
            }
            var result = GcxPlacementWriter.WriteModelHash(
                binding.Script.Bytes,
                previousModelSite,
                modelHash);
            var refreshedSites = new List<GcxPlacementSite>();
            var text = GcxDecompiler.Decompile(result.Bytes, binding.ScriptName, SettingsStore.Current.IsMgs3, refreshedSites);
            var refreshedSite = refreshedSites
                .Where(site => site.CommandHash == previousSite.CommandHash)
                .OrderBy(site => Math.Abs(site.CommandOffset - previousSite.CommandOffset))
                .FirstOrDefault();
            if (refreshedSite == null)
            {
                throw new InvalidDataException("The rewritten placement could not be found in the GCX script.");
            }

            _scriptEditor.ReplaceScriptBytes(binding.Script, result.Bytes);
            foreach (var affected in affectedPlacements)
            {
                var affectedBinding = affected.Binding;
                if (affectedBinding == null)
                {
                    continue;
                }

                var oldModelSite = affectedBinding.ModelSite;
                affectedBinding.Site = refreshedSite;
                affectedBinding.ModelSite = refreshedSite.Model ??
                    refreshedSite.ForeachModelSites.FirstOrDefault(site =>
                        site?.ValueOffset == oldModelSite?.ValueOffset) ??
                    (oldModelSite is { } site
                        ? site with { Value = modelHash }
                        : null);
                affected.ModelHash = modelHash;
            }
            _decompiledScripts[binding.ScriptName] = text;
            _documentSession.MarkDirty();
            UpdateMetadata();
            PublishSelection();
            OnPropertyChanged(nameof(IsDirty));
            _ = RefreshPlacementModelsSafelyAsync(affectedPlacements);
            return null;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or OverflowException)
        {
            return exception.Message;
        }
    }

    public string? UpdatePlacementCollisionReference(
        PlacedModelReference placement,
        uint? collisionReferenceHash)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var binding = placement.Binding;
        if (binding == null)
        {
            return "This placement has no writable GCX source site.";
        }

        try
        {
            var previousSite = binding.Site;
            var collisionSite = binding.CollisionReferenceSite;
            var isForeachDataSite = collisionSite != null &&
                previousSite.CollisionReference?.ValueOffset != collisionSite.ValueOffset;
            if (isForeachDataSite)
            {
                if (collisionReferenceHash is not { } nestedHash || nestedHash == 0)
                {
                    throw new InvalidOperationException(
                        "A foreach collision reference can be changed, but it cannot be removed safely.");
                }

                var affectedRows = _projectReferences.PlacedModels
                    .Where(candidate => SharesCollisionReferenceSite(
                        candidate,
                        binding.Script,
                        collisionSite))
                    .Distinct()
                    .ToList();
                if (!affectedRows.Contains(placement))
                {
                    affectedRows.Add(placement);
                }
                var nestedResult = GcxPlacementWriter.WriteCollisionReference(
                    binding.Script.Bytes,
                    collisionSite!,
                    nestedHash);
                var nestedText = GcxDecompiler.Decompile(
                    nestedResult.Bytes,
                    binding.ScriptName,
                    SettingsStore.Current.IsMgs3);
                _scriptEditor.ReplaceScriptBytes(binding.Script, nestedResult.Bytes);
                foreach (var affected in affectedRows)
                {
                    affected.CollisionReferenceHash = nestedHash;
                    if (affected.Binding?.CollisionReferenceSite is { } affectedSite)
                    {
                        affected.Binding.CollisionReferenceSite = affectedSite with { Value = nestedHash };
                    }
                }
                _decompiledScripts[binding.ScriptName] = nestedText;
                _documentSession.MarkDirty();
                UpdateMetadata();
                PublishSelection();
                OnPropertyChanged(nameof(IsDirty));
                return null;
            }

            var affectedPlacements = _projectReferences.PlacedModels
                .Where(candidate => SharesCollisionReferenceSite(
                    candidate,
                    binding.Script,
                    previousSite.CollisionReference))
                .Distinct()
                .ToList();
            if (!affectedPlacements.Contains(placement))
            {
                affectedPlacements.Add(placement);
            }
            var result = GcxPlacementWriter.WriteCollisionReference(
                binding.Script.Bytes,
                previousSite,
                collisionReferenceHash);
            var refreshedSites = new List<GcxPlacementSite>();
            var text = GcxDecompiler.Decompile(result.Bytes, binding.ScriptName, SettingsStore.Current.IsMgs3, refreshedSites);
            var refreshedSite = refreshedSites
                .Where(site => site.CommandHash == previousSite.CommandHash &&
                    site.ModelHash == previousSite.ModelHash)
                .OrderBy(site => Math.Abs(site.CommandOffset - previousSite.CommandOffset))
                .FirstOrDefault();
            if (refreshedSite == null)
            {
                throw new InvalidDataException("The rewritten placement could not be found in the GCX script.");
            }

            _scriptEditor.ReplaceScriptBytes(binding.Script, result.Bytes);
            foreach (var affected in affectedPlacements)
            {
                if (affected.Binding != null)
                {
                    affected.Binding.Site = refreshedSite;
                    affected.Binding.CollisionReferenceSite = refreshedSite.CollisionReference;
                    affected.Binding.TransformSourceSite = refreshedSite.Effect ??
                        refreshedSite.PropertyPosition;
                }
                affected.CollisionReferenceHash = collisionReferenceHash is > 0
                    ? collisionReferenceHash
                    : null;
            }
            _decompiledScripts[binding.ScriptName] = text;
            _documentSession.MarkDirty();
            UpdateMetadata();
            PublishSelection();
            OnPropertyChanged(nameof(IsDirty));
            return null;
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or OverflowException)
        {
            return exception.Message;
        }
    }

    /// <summary>Takes over edits of the script text, so that a change on the map does not conflict with them.</summary>
    /// <exception cref="InvalidDataException">The text has errors.</exception>
    public async Task ApplyTextAsync(CancellationToken cancellationToken = default)
    {
        if (!Text.HasPendingEdits)
        {
            return;
        }
        if (!await Text.ApplyAsync(cancellationToken))
        {
            throw new InvalidDataException(Text.ApplyError);
        }
        CancelPendingModelScan();
    }

    public byte[] CopyDocument() => _documentSession.ToBytes() ?? [];

    /// <summary>Returns to an earlier version of the script.</summary>
    /// <exception cref="InvalidOperationException">The script was changed since then.</exception>
    public void RestoreDocument(byte[] expected, byte[] bytes)
    {
        if (Text.HasPendingEdits || !CopyDocument().AsSpan().SequenceEqual(expected))
        {
            throw new InvalidOperationException(
                "The script was changed in the meantime. Remove or add the object in Scripting instead.");
        }
        ApplyCompiled(bytes);
    }

    public async Task<PlacedModelReference?> AddObjectAsync(
        byte[] commandBytes,
        string targetProcedure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commandBytes);
        if (commandBytes.Length == 0)
        {
            return null;
        }
        var document = _documentSession.Document;
        var target = ScriptItems.FirstOrDefault(node =>
            node.Name.Equals(targetProcedure, StringComparison.OrdinalIgnoreCase));
        if (document == null || target == null)
        {
            return null;
        }

        BeginProgress("Adding map object...", indeterminate: true);
        try
        {
            _scriptEditor.Select(target);
            if (!_scriptEditor.InsertCommandBytes(commandBytes))
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var isMgs3 = SettingsStore.Current.IsMgs3;
            var analysis = await Task.Run(() =>
            {
                var decompiled = _decompilationService.DecompileDocument(document, isMgs3, cancellationToken);
                var references = _modelReferenceScanner.Scan(
                    document,
                    _geometry,
                    isMgs3,
                    cancellationToken);
                return new DocumentAnalysis(decompiled, references);
            }, cancellationToken);
            _decompiledScripts = new Dictionary<string, string>(
                analysis.DecompiledScripts,
                StringComparer.OrdinalIgnoreCase);
            PublishSelection();
            UpdateMetadata();
            OnPropertyChanged(nameof(IsDirty));
            await LoadProjectModelsAsync(analysis.References, cancellationToken);

            return analysis.References.PlacedModels
                .Where(placement => ReferenceEquals(placement.Binding?.Script, target.Script))
                .OrderByDescending(placement => placement.Binding?.Site.CommandOffset ?? -1)
                .FirstOrDefault();
        }
        finally
        {
            EndProgress();
        }
    }

    public async Task<PlacedModelReference?> DuplicatePlacementAsync(
        PlacedModelReference placement,
        uint? replacementTransformHash = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var binding = placement.Binding ?? throw new InvalidOperationException(
            "This placement has no writable GCX source site.");
        var document = _documentSession.Document;
        var target = ScriptItems.FirstOrDefault(node =>
            ReferenceEquals(node.Script, binding.Script));
        if (document == null || target == null)
        {
            return null;
        }

        BeginProgress("Duplicating map placement...", indeterminate: true);
        try
        {
            var sourceSite = binding.Site;
            var sourceForeachRow = binding.ForeachRowIndex;
            var result = GcxPlacementWriter.DuplicatePlacement(
                binding.Script.Bytes,
                sourceSite,
                sourceForeachRow,
                binding.TransformSourceSite,
                replacementTransformHash);
            _scriptEditor.Select(target);
            _scriptEditor.ReplaceScriptBytes(binding.Script, result.Bytes);
            _documentSession.MarkDirty();

            cancellationToken.ThrowIfCancellationRequested();
            var isMgs3 = SettingsStore.Current.IsMgs3;
            var analysis = await Task.Run(() =>
            {
                var decompiled = _decompilationService.DecompileDocument(document, isMgs3, cancellationToken);
                var references = _modelReferenceScanner.Scan(
                    document,
                    _geometry,
                    isMgs3,
                    cancellationToken);
                return new DocumentAnalysis(decompiled, references);
            }, cancellationToken);
            _decompiledScripts = new Dictionary<string, string>(
                analysis.DecompiledScripts,
                StringComparer.OrdinalIgnoreCase);
            PublishSelection();
            UpdateMetadata();
            OnPropertyChanged(nameof(IsDirty));
            await LoadProjectModelsAsync(analysis.References, cancellationToken);

            var candidates = analysis.References.PlacedModels.Where(candidate =>
                candidate.Binding is { } candidateBinding &&
                ReferenceEquals(candidateBinding.Script, target.Script) &&
                candidateBinding.Site.CommandHash == sourceSite.CommandHash &&
                candidate.ModelHash == placement.ModelHash);
            if (sourceForeachRow is { } rowIndex && sourceSite.Foreach is { } sourceForeach)
            {
                return candidates.FirstOrDefault(candidate =>
                    candidate.Binding!.ForeachRowIndex == rowIndex + 1 &&
                    candidate.Binding.Site.Foreach?.CommandOffset == sourceForeach.CommandOffset);
            }

            var duplicateOffset = sourceSite.CommandOffset + sourceSite.CommandLength;
            return candidates.FirstOrDefault(candidate =>
                candidate.Binding!.Site.CommandOffset == duplicateOffset);
        }
        finally
        {
            EndProgress();
        }
    }


    public IReadOnlyList<string> GetProcSizeErrors()
    {
        return _validationService.GetProcedureSizeErrors(_documentSession.Document);
    }

    public void CancelPendingModelScan()
    {
        _operationCancellation?.Cancel();
        _projectModelLoader.Cancel();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Text.PropertyChanged -= OnTextPropertyChanged;
        Text.Dispose();
        var activeOperation = _operationCancellation;
        _operationCancellation = null;
        activeOperation?.Cancel();
        _projectModelLoader.Cancel();
        _projectModelLoader.Dispose();
        _documentSession.Unload();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private async Task LoadAsync(WorkspacePath? path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var cancellation = BeginOperation();
        ResetEditorState();
        BeginProgress("Loading GCX...", indeterminate: true);

        try
        {
            if (!await _documentSession.LoadAsync(path, cancellation.Token))
            {
                ResetMetadata();
                return;
            }

            cancellation.Token.ThrowIfCancellationRequested();
            var analysis = await AnalyzeDocumentAsync(
                forceDecompilation: true,
                cancellationToken: cancellation.Token);
            _decompiledScripts = new Dictionary<string, string>(analysis.DecompiledScripts, StringComparer.OrdinalIgnoreCase);
            PublishLoadedDocument();
            var references = analysis.References;
            await LoadProjectModelsAsync(references, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_operationCancellation, cancellation))
            {
                _operationCancellation = null;
                EndProgress();
            }

            cancellation.Dispose();
        }
    }

    private async Task RefreshProjectModelsSafelyAsync()
    {
        var cancellation = BeginOperation();
        try
        {
            var analysis = await AnalyzeDocumentAsync(
                forceDecompilation: false,
                cancellationToken: cancellation.Token);
            _decompiledScripts = new Dictionary<string, string>(analysis.DecompiledScripts, StringComparer.OrdinalIgnoreCase);
            var references = analysis.References;
            await LoadProjectModelsAsync(references, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to refresh GCX project models after GEOM changed");
        }
        finally
        {
            if (ReferenceEquals(_operationCancellation, cancellation))
            {
                _operationCancellation = null;
                EndProgress();
            }

            cancellation.Dispose();
        }
    }

    private Task<DocumentAnalysis> AnalyzeDocumentAsync(
        bool forceDecompilation,
        CancellationToken cancellationToken)
    {
        var document = _documentSession.Document;
        if (document == null)
        {
            return Task.FromResult(new DocumentAnalysis(
                new Dictionary<string, string>(),
                GcxModelReferences.Empty));
        }

        var geometry = _geometry;
        var isMgs3 = SettingsStore.Current.IsMgs3;
        var cachedDecompilation = forceDecompilation || _decompiledScripts.Count == 0
            ? null
            : new Dictionary<string, string>(_decompiledScripts, StringComparer.OrdinalIgnoreCase);
        BeginProgress("Scanning GCX model references...", indeterminate: true);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var decompiled = cachedDecompilation ?? _decompilationService.DecompileDocument(
                document,
                isMgs3,
                cancellationToken);
            var references = _modelReferenceScanner.Scan(
                document,
                geometry,
                isMgs3,
                cancellationToken);
            return new DocumentAnalysis(decompiled, references);
        }, cancellationToken);
    }

    private async Task LoadProjectModelsAsync(
        GcxModelReferences references,
        CancellationToken cancellationToken)
    {
        _projectReferences = references;
        if (!SettingsStore.Current.LoadSceneFromGcx ||
            _workspace == null ||
            _workspaceSnapshot == null ||
            !references.RequiredModelHashes().Any())
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                _sceneHost.ClearLayer(SceneLayer.VisualModels));
            return;
        }

        BeginProgress("Scanning project...", indeterminate: false);
        var progress = new Progress<ProjectModelLoadProgress>(value =>
            UpdateProgress(value.Value, value.Text));
        await _projectModelLoader.LoadAsync(
            references,
            _workspace,
            _workspaceSnapshot,
            PublishSceneAsync,
            progress,
            cancellationToken);
    }

    private async Task RefreshPlacementModelsSafelyAsync(
        IReadOnlyList<PlacedModelReference> placements)
    {
        var cancellation = BeginOperation();
        try
        {
            if (!SettingsStore.Current.LoadSceneFromGcx ||
                _workspace == null ||
                _workspaceSnapshot == null)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    _sceneHost.ReplacePlacementModels(placements, []));
                return;
            }

            BeginProgress(
                placements.Count == 1
                    ? "Reloading placed model..."
                    : $"Reloading {placements.Count} placed models...",
                indeterminate: false);
            var references = new GcxModelReferences(
                new HashSet<uint>(),
                placements);
            var progress = new Progress<ProjectModelLoadProgress>(value =>
                UpdateProgress(value.Value, value.Text));
            await _projectModelLoader.LoadAsync(
                references,
                _workspace,
                _workspaceSnapshot,
                async (batches, token) =>
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        _sceneHost.ReplacePlacementModels(placements, batches);
                    });
                },
                progress,
                cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to reload edited GCX placement models");
        }
        finally
        {
            if (ReferenceEquals(_operationCancellation, cancellation))
            {
                _operationCancellation = null;
                EndProgress();
            }

            cancellation.Dispose();
        }
    }

    private async Task PublishSceneAsync(
        IReadOnlyList<MdnSceneBatch> batches,
        CancellationToken cancellationToken)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            _sceneHost.ReplaceModels(batches);
            OnPropertyChanged(nameof(MissingModels));
        });
    }

    private CancellationTokenSource BeginOperation()
    {
        _operationCancellation?.Cancel();
        _projectModelLoader.Cancel();
        _operationCancellation = new CancellationTokenSource();
        return _operationCancellation;
    }

    private void ResetEditorState()
    {
        ScriptItems.Clear();
        Text.Reset();
        _scriptEditor.Reset();
        _decompiledScripts.Clear();
        _projectReferences = GcxModelReferences.Empty;
        ResetMetadata();
        OnPropertyChanged(nameof(ScriptItems));
        OnPropertyChanged(nameof(HexDocument));
        OnPropertyChanged(nameof(HasSelectedScript));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(ProcedureNames));
        OnPropertyChanged(nameof(DefaultPlacementProcedureName));
    }

    private static bool SharesModelSite(
        PlacedModelReference placement,
        GcxScript script,
        GcxStringCodeSite? modelSite)
    {
        return modelSite != null &&
            ReferenceEquals(placement.Binding?.Script, script) &&
            placement.Binding.ModelSite?.ValueOffset == modelSite.ValueOffset;
    }

    private static bool SharesCollisionReferenceSite(
        PlacedModelReference placement,
        GcxScript script,
        GcxStringCodeSite? collisionReference)
    {
        return collisionReference != null &&
            ReferenceEquals(placement.Binding?.Script, script) &&
            placement.Binding.CollisionReferenceSite?.ValueOffset == collisionReference.ValueOffset;
    }

    private void PublishLoadedDocument()
    {
        var document = _documentSession.Document;
        if (document == null)
        {
            return;
        }

        ScriptItems.Clear();
        ScriptItems.Add(new GcxScriptNode("main", document.MainScript));
        for (var index = 0; index < document.ScriptDefinitions.Count; index++)
        {
            var definition = document.ScriptDefinitions[index];
            definition.Script ??= new GcxScript(Array.Empty<byte>());
            ScriptItems.Add(new GcxScriptNode($"proc{index + 1}", definition.Script));
        }

        SelectScript(ScriptItems.FirstOrDefault());
        UpdateMetadata();
        OnPropertyChanged(nameof(ScriptItems));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(ProcedureNames));
        OnPropertyChanged(nameof(DefaultPlacementProcedureName));
    }

    private void PublishSelection()
    {
        OnPropertyChanged(nameof(SelectedScript));
        OnPropertyChanged(nameof(HexDocument));
        OnPropertyChanged(nameof(HasSelectedScript));
    }

    private async Task RefreshDecompilationAsync(
        GcxScriptNode? node,
        CancellationToken cancellationToken)
    {
        if (node == null)
        {
            return;
        }

        var bytes = (node.Script.Bytes ?? Array.Empty<byte>()).ToArray();
        var name = node.Name;
        var isMgs3 = SettingsStore.Current.IsMgs3;
        var text = await Task.Run(
            () => _decompilationService.Decompile(bytes, name, isMgs3),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (node.Script.Bytes.AsSpan().SequenceEqual(bytes))
        {
            _decompiledScripts[name] = text;
            OnPropertyChanged(nameof(SystemLighting));
        }
    }

    private void UpdateMetadata()
    {
        var document = _documentSession.Document;
        if (document == null)
        {
            ResetMetadata();
            return;
        }

        _gcxFileName = _documentSession.CurrentPath?.FileName ?? "No GCX loaded";
        _gcxScriptCount = document.ScriptDefinitions.Count.ToString();
        NotifyMetadataChanged();
    }

    private void ResetMetadata()
    {
        _gcxFileName = "No GCX loaded";
        _gcxScriptCount = "-";
        NotifyMetadataChanged();
    }

    private void NotifyMetadataChanged()
    {
        OnPropertyChanged(nameof(GcxFileName));
        OnPropertyChanged(nameof(GcxScriptCount));
    }

    private void BeginProgress(string text, bool indeterminate)
    {
        _isBusy = true;
        _isProgressIndeterminate = indeterminate;
        _progressValue = 0;
        _progressText = text;
        NotifyProgressChanged();
    }

    private void UpdateProgress(double value, string text)
    {
        _progressValue = Math.Clamp(value, 0, 1);
        if (!string.IsNullOrWhiteSpace(text))
        {
            _progressText = text;
        }

        OnPropertyChanged(nameof(ProgressValue));
        OnPropertyChanged(nameof(ProgressText));
    }

    private void EndProgress()
    {
        _isBusy = false;
        _isProgressIndeterminate = false;
        _progressValue = 0;
        _progressText = string.Empty;
        NotifyProgressChanged();
    }

    private void NotifyProgressChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(ProgressValue));
        OnPropertyChanged(nameof(ProgressText));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private sealed record DocumentAnalysis(
        IReadOnlyDictionary<string, string> DecompiledScripts,
        GcxModelReferences References);
}
