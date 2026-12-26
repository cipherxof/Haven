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
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Editors;

public sealed partial class GcxEditorViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<GcxEditorViewModel>();

    private readonly SceneHost _sceneHost;
    private readonly GcxDocumentSession _documentSession;
    private readonly GcxScriptEditor _scriptEditor;
    private readonly GcxModelReferenceScanner _modelReferenceScanner;
    private readonly ProjectModelLoader _projectModelLoader;
    private readonly GcxValidationService _validationService;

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
    private GcxModelReferences _projectReferences = GcxModelReferences.Empty;
    /// <summary>Whether the map shows the objects of the open script.</summary>
    private bool _isSceneCurrent;
    /// <summary>Objects whose models are loaded after an edit, and whether the map shows all others.</summary>
    private (IReadOnlyCollection<PlacedModelReference> Placements, bool IsRestCurrent)? _placementLoad;

    /// <summary>The latest load by <see cref="RefreshModelsAsync"/>. It runs while it is the current operation.</summary>
    private CancellationTokenSource? _modelReload;
    private IReadOnlyDictionary<uint, string> _sharedModels = new Dictionary<uint, string>();

    public GcxEditorViewModel(SceneHost sceneHost)
    {
        _sceneHost = sceneHost ?? throw new ArgumentNullException(nameof(sceneHost));
        _documentSession = new GcxDocumentSession();
        _scriptEditor = new GcxScriptEditor(_documentSession);
        _modelReferenceScanner = new GcxModelReferenceScanner();
        _projectModelLoader = new ProjectModelLoader();
        _validationService = new GcxValidationService();
        Text = new GclEditorViewModel(_documentSession, GclLanguageStore.Current, ApplyCompiled);
        Text.PropertyChanged += OnTextPropertyChanged;
    }

    /// <summary>The script as editable GCL text.</summary>
    public GclEditorViewModel Text { get; }

    public ObservableCollection<GcxScriptNode> ScriptItems { get; } = [];

    public string GcxFileName => _gcxFileName;
    public WorkspacePath? GcxWorkspacePath => _documentSession.CurrentPath;
    public string StageFolder => _workspace?.RootPath ?? string.Empty;
    internal Gcx? Document => _documentSession.Document;
    /// <summary>The hash of the file's contents when it was read or saved here last.</summary>
    public byte[]? SavedHash => _documentSession.SavedHash;
    public string GcxScriptCount => _gcxScriptCount;
    public IBinaryDocument? HexDocument => _scriptEditor.HexDocument;
    public bool HasSelectedScript => _scriptEditor.HasSelectedScript;
    public bool IsDirty => _documentSession.IsDirty || Text.HasPendingEdits;
    /// <summary>The script is being written on another thread, which changes the offsets in it.</summary>
    public bool IsSaving { get; private set; }
    public bool IsBusy => _isBusy;
    public bool IsProgressIndeterminate => _isProgressIndeterminate;
    public double ProgressValue => _progressValue;
    public string ProgressText => _progressText;
    public bool HasDocument => _documentSession.HasDocument;
    /// <summary>What the script loads and sets up for the whole stage.</summary>
    public StageScript StageScript => _projectReferences.Script;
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

    /// <summary>Whether the map shows a model from this file, or from an entry of it when it is an archive.</summary>
    public bool ShowsModelFrom(WorkspacePath file)
    {
        if (!SettingsStore.Current.LoadSceneFromGcx)
        {
            return false;
        }
        var paths = GetProjectModelPaths();
        return _projectReferences.RequiredModelHashes().Any(hash =>
            paths.TryGetValue(hash, out var path) &&
            (path == file || !file.IsArchiveEntry && path.PhysicalPath == file.PhysicalPath));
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

    private bool IsLoadingAllModels =>
        _modelReload != null && ReferenceEquals(_modelReload, _operationCancellation);

    /// <summary>Whether the map has the objects of the open script, even when their models are still being loaded.</summary>
    private bool AreObjectsKnown =>
        _isSceneCurrent || IsLoadingAllModels || _placementLoad is { IsRestCurrent: true };

    /// <summary>Finds the objects again when the script was changed as a whole. This clears the undo history.</summary>
    public Task LoadChangedSceneAsync() =>
        AreObjectsKnown || !_documentSession.HasDocument ? Task.CompletedTask : RefreshProjectModelsSafelyAsync();

    /// <summary>
    /// Loads all models and textures again after their files changed. The objects stay the same, so edits of them can
    /// still be undone.
    /// </summary>
    public async Task RefreshModelsAsync()
    {
        if (_workspace == null || _workspaceSnapshot == null || !_documentSession.HasDocument)
        {
            return;
        }
        if (!AreObjectsKnown)
        {
            await RefreshProjectModelsSafelyAsync();
            return;
        }
        if (!SettingsStore.Current.LoadSceneFromGcx)
        {
            return;
        }

        var cancellation = BeginOperation();
        _modelReload = cancellation;
        try
        {
            BeginProgress("Loading changed models...", indeterminate: false);
            // When this is one step of a longer undo, the next ones can still bring back objects.
            await Task.Yield();
            cancellation.Token.ThrowIfCancellationRequested();
            await _projectModelLoader.LoadAsync(
                _projectReferences,
                _workspace,
                _workspaceSnapshot,
                async (batches, token) => await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    token.ThrowIfCancellationRequested();
                    _sceneHost.ReplaceModels(batches);
                    OnPropertyChanged(nameof(MissingModels));
                }),
                new Progress<ProjectModelLoadProgress>(value => UpdateProgress(value.Value, value.Text)),
                cancellation.Token,
                geometry: _geometry);
            _isSceneCurrent = !cancellation.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to load changed models");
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
                    _ = RefreshStageScriptAsync(CancellationToken.None);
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
        IsSaving = true;
        try
        {
            await _documentSession.SaveAsync(cancellationToken);
        }
        finally
        {
            IsSaving = false;
        }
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
        await RefreshStageScriptAsync(cancellationToken);
        PublishSelection();
        UpdateMetadata();
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>Puts a compiled script in place of the open one and shows its objects on the map.</summary>
    private void ApplyCompiled(byte[] bytes)
    {
        var selected = _scriptEditor.SelectedScript?.Name;
        _documentSession.Replace(bytes);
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

        await RefreshStageScriptAsync(cancellationToken);
        PublishSelection();
        OnPropertyChanged(nameof(IsDirty));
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

    /// <summary>Raised before all objects on the map are replaced by those of a new scan of the script.</summary>
    public event Action? PlacementsReplaced;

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
            var references = await ScanReferencesAsync(cancellation.Token);
            PublishLoadedDocument();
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
            await LoadProjectModelsAsync(await ScanReferencesAsync(cancellation.Token), cancellation.Token);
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

    private Task<GcxModelReferences> ScanReferencesAsync(CancellationToken cancellationToken)
    {
        if (_documentSession.Document is not { } document)
        {
            return Task.FromResult(GcxModelReferences.Empty);
        }

        var geometry = _geometry;
        var isMgs3 = SettingsStore.Current.IsMgs3;
        BeginProgress("Scanning GCX model references...", indeterminate: true);
        return Task.Run(
            () => _modelReferenceScanner.Scan(document, geometry, isMgs3, cancellationToken, Names),
            cancellationToken);
    }

    private async Task LoadProjectModelsAsync(
        GcxModelReferences references,
        CancellationToken cancellationToken)
    {
        _projectReferences = references;
        _isSceneCurrent = false;
        if (!SettingsStore.Current.LoadSceneFromGcx ||
            _workspace == null ||
            _workspaceSnapshot == null ||
            !references.RequiredModelHashes().Any())
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                PlacementsReplaced?.Invoke();
                _sceneHost.ClearLayer(SceneLayer.VisualModels);
                _isSceneCurrent = true;
                OnPropertyChanged(nameof(StageScript));
            });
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
            cancellationToken,
            geometry: _geometry);
    }

    /// <summary>Loads the models of some objects. The rest of the scene stays as it is.</summary>
    private async Task RefreshPlacementModelsSafelyAsync(
        IReadOnlyCollection<PlacedModelReference> changed)
    {
        if (IsLoadingAllModels)
        {
            // Loading only some objects would end it, and the others would keep the models of the old files.
            await RefreshModelsAsync();
            return;
        }
        // This ends the loading that an edit before this one started, so its objects are loaded now, too.
        var (placements, wasCurrent) = _placementLoad is { } unfinished
            ? (unfinished.Placements.Union(changed).ToArray(), unfinished.IsRestCurrent)
            : (changed, _isSceneCurrent);
        var cancellation = BeginOperation();
        _placementLoad = (placements, wasCurrent);
        try
        {
            if (!SettingsStore.Current.LoadSceneFromGcx ||
                _workspace == null ||
                _workspaceSnapshot == null)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    _sceneHost.ReplacePlacementModels(placements, []));
                _isSceneCurrent = wasCurrent;
                return;
            }

            BeginProgress(
                placements.Count == 1
                    ? "Loading placed model..."
                    : $"Loading {placements.Count} placed models...",
                indeterminate: false);
            var references = new GcxModelReferences(
                new HashSet<uint>(),
                placements.ToArray());
            var progress = new Progress<ProjectModelLoadProgress>(value =>
                UpdateProgress(value.Value, value.Text));
            var status = await _projectModelLoader.LoadAsync(
                references,
                _workspace,
                _workspaceSnapshot,
                async (batches, token) =>
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        _sceneHost.ReplacePlacementModels(placements, batches);
                        _isSceneCurrent = wasCurrent;
                        OnPropertyChanged(nameof(MissingModels));
                    });
                },
                progress,
                cancellation.Token,
                isPartial: true);
            if (status == ProjectModelLoadStatus.NoModels)
            {
                _isSceneCurrent = wasCurrent;
            }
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
                _placementLoad = null;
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
            PlacementsReplaced?.Invoke();
            _sceneHost.ReplaceModels(batches);
            _isSceneCurrent = true;
            OnPropertyChanged(nameof(MissingModels));
        });
    }

    private CancellationTokenSource BeginOperation()
    {
        // What the operation before this one did not finish is done again when it is needed.
        _isSceneCurrent = false;
        _placementLoad = null;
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
        _projectReferences = GcxModelReferences.Empty;
        ResetMetadata();
        OnPropertyChanged(nameof(ScriptItems));
        OnPropertyChanged(nameof(HexDocument));
        OnPropertyChanged(nameof(HasSelectedScript));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(HasDocument));
        OnPropertyChanged(nameof(ProcedureNames));
        OnPropertyChanged(nameof(DefaultPlacementProcedureName));
        OnPropertyChanged(nameof(StageScript));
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

    /// <summary>Loads what the game shows at the markers of the stage.</summary>
    public Task<EffectModelSet> LoadEffectModelsAsync(EffectModels effects, CancellationToken cancellationToken) =>
        SettingsStore.Current.LoadSceneFromGcx && _workspace != null && _workspaceSnapshot != null
            ? _projectModelLoader.LoadEffectModelsAsync(effects, _workspace, _workspaceSnapshot, cancellationToken)
            : Task.FromResult(EffectModelSet.Empty);

    /// <summary>Finds out which markers the stage uses in each game mode.</summary>
    public Task<StageModes> ReadModesAsync(CancellationToken cancellationToken)
    {
        var document = _documentSession.Document ?? throw new InvalidOperationException("No script is loaded.");
        return Task.Run(() => StageModes.Read(document, Names, cancellationToken), cancellationToken);
    }

    /// <summary>Reads again what the script sets up, after bytes of it were typed.</summary>
    private async Task RefreshStageScriptAsync(CancellationToken cancellationToken)
    {
        if (SettingsStore.Current.IsMgs3 || _documentSession.Document is not { } document)
        {
            return;
        }

        var script = await Task.Run(() => StageScript.Read(document, Names, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (ReferenceEquals(document, _documentSession.Document))
        {
            _projectReferences = _projectReferences.With(script);
            OnPropertyChanged(nameof(StageScript));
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

    private static GclNames Names => GclLanguageStore.Current.Names;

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
}
