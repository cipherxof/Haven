using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Services.Game;

/// <summary>The stages, files and models of the installed game.</summary>
public sealed class GameLibrary : INotifyPropertyChanged, IDisposable
{
    private const int OpenStageLimit = 2;

    private static readonly ILogger Log = Serilog.Log.ForContext<GameLibrary>();

    private readonly string _indexFolder;
    private readonly string _backupFolder;
    private readonly List<WorkspaceCatalog> _openStages = [];
    private CancellationTokenSource? _loading;
    private TaskCompletionSource _stagesKnown = CreateCompleted();

    public GameLibrary() : this(AppPaths.GameIndex, AppPaths.Backups)
    {
    }

    public GameLibrary(string indexFolder, string backupFolder)
    {
        _indexFolder = indexFolder;
        _backupFolder = backupFolder;
    }

    public GameIndex? Index { get; private set; }
    public IReadOnlyList<GameStage> Stages => Index?.Stages ?? [];
    public IReadOnlyList<GamePrefab> Prefabs { get; private set; } = [];
    public OriginalFileStore? Originals { get; private set; }
    public bool HasGame => Index != null;

    /// <summary>True until the archives are listed. Stages and loose files are known earlier.</summary>
    public bool IsLoading { get; private set; }

    public string StatusText { get; private set; } = string.Empty;

    /// <summary>Lists the game in a folder. Null closes the current game.</summary>
    public async Task LoadAsync(string? root, Endianness endianness)
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        var token = loading.Token;
        _openStages.Clear();
        root = string.IsNullOrWhiteSpace(root) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        // The lists stay in use while the same game is read again.
        if (root != Index?.Root || !Directory.Exists(root))
        {
            Index = null;
            Prefabs = [];
        }
        var stagesKnown = Index == null ? _stagesKnown = new TaskCompletionSource() : _stagesKnown;
        try
        {
            await LoadAsync(root, endianness, stagesKnown, token);
        }
        finally
        {
            stagesKnown.TrySetResult();
        }
    }

    private async Task LoadAsync(
        string? root,
        Endianness endianness,
        TaskCompletionSource stagesKnown,
        CancellationToken token)
    {
        // A stage can be changed before the game is read, so its originals must be kept from the start.
        Originals = root == null ? null : new OriginalFileStore(root, _backupFolder);
        if (root == null)
        {
            Publish(isLoading: false, string.Empty);
            return;
        }
        if (!Directory.Exists(root))
        {
            Publish(isLoading: false, $"The game folder {root} was not found.");
            return;
        }

        Publish(isLoading: true, "Reading the game folder…");
        try
        {
            var index = await Task.Run(() => GameIndex.Scan(root, token), token);
            token.ThrowIfCancellationRequested();
            if (index.Stages.Count == 0)
            {
                Index = index;
                Prefabs = [];
                Publish(isLoading: false, index.HasPackedStages
                    ? "The stages of this game are packed in stage .dat files. Unpack them first, then choose the folder with the unpacked stages."
                    : "No stages were found in this folder.");
                return;
            }

            Index ??= index;
            stagesKnown.TrySetResult();
            Publish(isLoading: true, "Listing models…");
            var progress = new Progress<double>(value =>
            {
                if (!token.IsCancellationRequested && IsLoading)
                {
                    Publish(isLoading: true, $"Listing models… {value:P0}");
                }
            });
            var cacheFile = GetCacheFile(index.Root, endianness);
            var (complete, prefabs) = await Task.Run(() =>
            {
                var read = index.ReadContents(
                    GameIndex.Load(index.Root, cacheFile), endianness, SettingsStore.Current.IsMgs3, progress, token);
                read.Save(cacheFile);
                return (read, GamePrefab.FindAll(read));
            }, token);
            token.ThrowIfCancellationRequested();
            Index = complete;
            Prefabs = prefabs;
            Publish(isLoading: false, Describe(complete.Stages.Count, "stage") + ", " + Describe(prefabs.Count, "model"));
            await FindShapesAsync(complete, endianness, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer call shows its own state.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error(exception, "Failed to read the game folder");
            Publish(isLoading: false, $"The game folder could not be read: {exception.Message}");
        }
    }

    /// <summary>Adds the shapes to the models. Everything else can be used in the meantime.</summary>
    private async Task FindShapesAsync(GameIndex index, Endianness endianness, CancellationToken token)
    {
        if (SettingsStore.Current.IsMgs3)
        {
            // Its scripts and collision are different.
            return;
        }
        var cacheFile = Path.ChangeExtension(GetCacheFile(index.Root, endianness), null) + ".shapes.gz";
        var shapes = await Task.Run(async () =>
        {
            var read = await GameShapes.ReadAsync(index, GameShapes.Load(cacheFile), endianness, token);
            read.Save(cacheFile);
            return read.Choose();
        }, token);
        token.ThrowIfCancellationRequested();
        if (shapes.Count > 0)
        {
            Prefabs = Prefabs
                .Select(prefab => shapes.TryGetValue(prefab.Hash, out var shape) ? prefab with { Shape = shape } : prefab)
                .ToArray();
            Publish(isLoading: false, StatusText);
        }
    }

    /// <summary>The stage that a file or folder belongs to.</summary>
    public GameStage? FindStage(string path) =>
        Index?.FindStage(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));

    /// <summary>
    /// Reads a collision mesh from the first stage where that works. Returns null when it is damaged in all of them.
    /// </summary>
    public Task<(GeoReferenceMesh Mesh, GameStage Stage)?> ReadMeshAsync(
        GameMesh mesh,
        Endianness endianness,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return Task.Run<(GeoReferenceMesh, GameStage)?>(() =>
        {
            foreach (var source in mesh.Sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var stream = new StageFiles().OpenRead(source.Path);
                    if (GeomFile.ReadReferenceMesh(stream, endianness, mesh.Hash) is { } copy)
                    {
                        return (copy, source.Stage);
                    }
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Log.Warning(exception, "Failed to read collision mesh {Mesh:X6} from {GeomPath}", mesh.Hash, source.Path);
                }
            }
            return null;
        }, cancellationToken);
    }

    /// <summary>
    /// Opens the stage whose files every other stage can use. Waits until the stages of the game are known. Returns
    /// null without a game, and when the stage cannot be read.
    /// </summary>
    public async Task<IWorkspaceCatalog?> OpenSharedAsync(
        Endianness endianness,
        CancellationToken cancellationToken = default)
    {
        TaskCompletionSource known;
        do
        {
            known = _stagesKnown;
            await known.Task.WaitAsync(cancellationToken);
        }
        while (known != _stagesKnown);

        if (Index?.SharedStage is not { } stage)
        {
            return null;
        }
        try
        {
            return await OpenAsync(stage, endianness, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to open the shared stage {Stage}", stage.Name);
            return null;
        }
    }

    /// <summary>
    /// Opens a stage to read from it. The last few stay open, because one stage often lends several models. The
    /// shared stage always stays open.
    /// </summary>
    public async Task<IWorkspaceCatalog> OpenAsync(
        GameStage stage,
        Endianness endianness,
        CancellationToken cancellationToken = default)
    {
        var catalog = _openStages.Find(open => open.RootPath == stage.Folder && open.Endianness == endianness);
        catalog ??= new WorkspaceCatalog(stage.Folder, endianness, () => Originals);
        // Files may have changed since the stage was last used. Archives that did not are not read again.
        await catalog.ScanAsync(cancellationToken);
        _openStages.RemoveAll(open => open.RootPath == stage.Folder && open.Endianness == endianness);
        _openStages.Insert(0, catalog);
        foreach (var unused in _openStages
                     .Where(open => open.RootPath != Index?.SharedStage?.Folder)
                     .Skip(OpenStageLimit)
                     .ToArray())
        {
            _openStages.Remove(unused);
        }
        return catalog;
    }

    private string GetCacheFile(string root, Endianness endianness)
    {
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{endianness}:{root}")))[..16];
        return Path.Combine(_indexFolder, $"{id}.json.gz");
    }

    private static TaskCompletionSource CreateCompleted()
    {
        var source = new TaskCompletionSource();
        source.SetResult();
        return source;
    }

    private static string Describe(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count:N0} {noun}s";

    private void Publish(bool isLoading, string status)
    {
        IsLoading = isLoading;
        StatusText = status;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Dispose()
    {
        _loading?.Cancel();
        _openStages.Clear();
    }
}
