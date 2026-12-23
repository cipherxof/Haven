using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using OpenTK.Mathematics;
using Serilog;

namespace HavenStudio.Editors.GcxEditing;

public sealed record ProjectModelLoadProgress(double Value, string Text);

public enum ProjectModelLoadStatus
{
    Completed,
    Cancelled,
    NoModels
}

public sealed class ProjectModelLoader : IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<ProjectModelLoader>();

    /// <summary>The textures of the stage and the shared one stay in memory, because objects are added one by one.</summary>
    private readonly Dictionary<string, MdnTextureResolver> _textures = [];
    private readonly SemaphoreSlim _texturesInUse = new(1, 1);
    /// <summary>What was loaded for the markers of the stage. Null for models that are missing.</summary>
    private readonly Dictionary<EffectModel, MdnSceneBatch?> _effectModels = [];
    private (WorkspaceSnapshot? Stage, IWorkspaceCatalog? Shared) _effectModelOrigin;
    private CancellationTokenSource? _activeLoad;
    private long _generation;
    private bool _disposed;

    /// <summary>Opens the stage whose files every other stage can use, or returns null when there is none.</summary>
    public Func<CancellationToken, Task<IWorkspaceCatalog?>>? OpenShared { get; set; }

    /// <summary>Models of the script that are neither in the stage nor in the shared one.</summary>
    public IReadOnlyCollection<uint> MissingModels { get; private set; } = [];

    /// <param name="isPartial">The references are only some of those that the script has.</param>
    /// <param name="geometry">The collision of the stage, which says where grass grows.</param>
    public async Task<ProjectModelLoadStatus> LoadAsync(
        GcxModelReferences references,
        IWorkspaceCatalog workspace,
        WorkspaceSnapshot snapshot,
        Func<IReadOnlyList<MdnSceneBatch>, CancellationToken, Task> publishAsync,
        IProgress<ProjectModelLoadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool isPartial = false,
        GeomFile? geometry = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(publishAsync);

        Cancel();
        var generation = Interlocked.Increment(ref _generation);
        var loadCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeLoad = loadCancellation;
        var token = loadCancellation.Token;

        try
        {
            var requiredHashes = references.RequiredModelHashes().ToHashSet();
            var stillMissing = isPartial ? MissingModels.Where(hash => !requiredHashes.Contains(hash)).ToArray() : [];
            if (requiredHashes.Count == 0)
            {
                MissingModels = stillMissing;
                return ProjectModelLoadStatus.NoModels;
            }

            var shared = OpenShared == null ? null : await OpenShared(token);
            // A load that was cancelled can still be busy with its last model.
            await _texturesInUse.WaitAsync(token);
            List<MdnSceneBatch> batches;
            IReadOnlyCollection<uint> missing;
            try
            {
                (batches, missing) = await Task.Run(
                    () => PrepareBatches(references, requiredHashes, workspace, snapshot, shared, geometry, progress, token),
                    token);
            }
            finally
            {
                _texturesInUse.Release();
            }
            token.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _generation))
            {
                return ProjectModelLoadStatus.Cancelled;
            }

            MissingModels = [.. stillMissing, .. missing];
            await publishAsync(batches, token);
            token.ThrowIfCancellationRequested();
            return generation == Volatile.Read(ref _generation)
                ? ProjectModelLoadStatus.Completed
                : ProjectModelLoadStatus.Cancelled;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return ProjectModelLoadStatus.Cancelled;
        }
        finally
        {
            if (ReferenceEquals(_activeLoad, loadCancellation))
            {
                _activeLoad = null;
            }

            loadCancellation.Dispose();
        }
    }

    /// <summary>Loads what the game shows at the markers of a stage, unless it was loaded before.</summary>
    public async Task<EffectModelSet> LoadEffectModelsAsync(
        EffectModels effects,
        IWorkspaceCatalog workspace,
        WorkspaceSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!effects.All.Any())
        {
            return EffectModelSet.Empty;
        }

        var shared = OpenShared == null ? null : await OpenShared(cancellationToken);
        await _texturesInUse.WaitAsync(cancellationToken);
        try
        {
            if (_effectModelOrigin != (snapshot, shared))
            {
                _effectModelOrigin = (snapshot, shared);
                _effectModels.Clear();
            }
            var unknown = effects.All.Where(model => !_effectModels.ContainsKey(model)).ToArray();
            if (unknown.Length == 0)
            {
                return new EffectModelSet(effects, _effectModels.ToDictionary());
            }
            return await Task.Run(
                () =>
                {
                    var hashes = unknown.Select(model => model.Hash).ToHashSet();
                    // Every stage has copies of the Kerotan and the Ga-Ko, but only the shared one has their textures.
                    var sources = OpenSources(hashes, workspace, snapshot, shared, null, cancellationToken);
                    sources.Reverse();
                    var assets = new Dictionary<uint, ModelAsset?>();
                    foreach (var model in unknown)
                    {
                        var place = Matrix4.CreateScale(model.Width, 1, model.Width) *
                                    Matrix4.CreateTranslation(0, model.Height, 0);
                        if (!TryGetAsset(model.Hash, sources, assets, cancellationToken, out var asset))
                        {
                            _effectModels[model] = null;
                            continue;
                        }
                        var models = BuildModels(asset, model.Hash, copies: [place]);
                        _effectModels[model] = model.Glow is { } color
                            ? new MdnSceneBatch(asset.Document, Paint(models, color), new Dictionary<uint, ResolvedTexture>())
                            : new MdnSceneBatch(asset.Document, models, asset.Textures);
                    }
                    return new EffectModelSet(effects, _effectModels.ToDictionary());
                },
                cancellationToken);
        }
        finally
        {
            _texturesInUse.Release();
        }
    }

    public void Cancel()
    {
        Interlocked.Increment(ref _generation);
        _activeLoad?.Cancel();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Cancel();
        _activeLoad?.Dispose();
        _activeLoad = null;
    }

    private (List<MdnSceneBatch> Batches, IReadOnlyCollection<uint> Missing) PrepareBatches(
        GcxModelReferences references,
        IReadOnlySet<uint> requiredHashes,
        IWorkspaceCatalog workspace,
        WorkspaceSnapshot snapshot,
        IWorkspaceCatalog? shared,
        GeomFile? geometry,
        IProgress<ProjectModelLoadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sources = OpenSources(requiredHashes, workspace, snapshot, shared, progress, cancellationToken);
        var assets = new Dictionary<uint, ModelAsset?>();
        var batches = new List<MdnSceneBatch>();
        var total = references.StageModelHashes.Count + references.PlacedModels.Count;
        var processed = 0;

        var stageModels = references.Script.StageModels.ToDictionary(model => model.Hash);
        var grass = PlantGrass(references.Script.Grass, workspace, snapshot, geometry);
        foreach (var hash in references.StageModelHashes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ProjectModelLoadProgress(
                total > 0 ? (double)processed / total : 1,
                $"Loading stage models {processed + 1}/{total}"));
            processed++;

            if (!TryGetAsset(
                    hash,
                    sources,
                    assets,
                    cancellationToken,
                    out var asset))
            {
                continue;
            }

            stageModels.TryGetValue(hash, out var stageModel);
            var models = stageModel?.IsGrass == true
                ? grass[hash].SelectMany(plants => BuildModels(asset, hash, copies: plants)).ToList()
                : BuildModels(asset, hash);
            if (stageModel != null)
            {
                foreach (var model in models)
                {
                    model.IsSky = stageModel.IsSky;
                    model.IsDecoration = !stageModel.IsSolid;
                    if (stageModel.IsLight)
                    {
                        model.BlendEnabled = true;
                        model.BlendMode = ModelBlendMode.Additive;
                        model.WriteDepth = false;
                    }
                }
            }
            batches.Add(new MdnSceneBatch(asset.Document, models, asset.Textures, Placement: null));
        }

        foreach (var placed in references.PlacedModels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ProjectModelLoadProgress(
                total > 0 ? (double)processed / total : 1,
                $"Loading placed objects {processed + 1}/{total}"));
            processed++;

            AddPlacedBatch(placed.ModelHash, "_placed");
            foreach (var additionalHash in placed.AdditionalModelHashes)
            {
                AddPlacedBatch(additionalHash, "_placed_add");
            }

            void AddPlacedBatch(uint hash, string suffix)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryGetAsset(
                        hash,
                        sources,
                        assets,
                        cancellationToken,
                        out var asset))
                {
                    return;
                }

                batches.Add(new MdnSceneBatch(
                    asset.Document,
                    BuildModels(asset, hash, suffix, placed.Position, placed.Rotation),
                    asset.Textures,
                    placed));
            }
        }

        progress?.Report(new ProjectModelLoadProgress(1, $"Prepared {batches.Count} model group(s)"));
        var missing = requiredHashes
            .Where(hash => hash != 0 && !sources.Any(source => source.Paths.ContainsKey(hash)))
            .ToArray();
        return (batches, missing);
    }

    /// <returns>The stage and the shared one. The stage's own files come first, as in the game.</returns>
    private List<ModelSource> OpenSources(
        IReadOnlySet<uint> requiredHashes,
        IWorkspaceCatalog workspace,
        WorkspaceSnapshot snapshot,
        IWorkspaceCatalog? shared,
        IProgress<ProjectModelLoadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sources = new List<ModelSource> { Open(workspace, snapshot) };
        if (shared?.Snapshot is { } sharedSnapshot && shared.RootPath != workspace.RootPath)
        {
            sources.Add(Open(shared, sharedSnapshot));
        }
        foreach (var unused in _textures.Keys.Except(sources.Select(source => source.Workspace.RootPath)).ToArray())
        {
            _textures.Remove(unused);
        }
        return sources;

        ModelSource Open(IWorkspaceCatalog catalog, WorkspaceSnapshot files)
        {
            if (!_textures.TryGetValue(catalog.RootPath, out var textures))
            {
                _textures[catalog.RootPath] = textures = new MdnTextureResolver();
            }
            textures.CheckFiles();
            return new(catalog, BuildPathLookup(requiredHashes, files, progress, cancellationToken), textures);
        }
    }

    /// <summary>The plants of each model, in groups that are near each other.</summary>
    private static ILookup<uint, IReadOnlyList<Matrix4>> PlantGrass(
        IReadOnlyList<GrassCommand> commands,
        IWorkspaceCatalog workspace,
        WorkspaceSnapshot snapshot,
        GeomFile? geometry)
    {
        var ground = geometry == null || !commands.Any(command => command.Boxes.Count + command.MarkerBoxes.Count > 0)
            ? null
            : new GrassGround(geometry, commands.Select(command => command.Ground).ToHashSet());
        var groups = new List<(uint Model, IReadOnlyList<Matrix4> Plants)>();
        foreach (var command in commands)
        {
            try
            {
                var list = command.PlaceList == 0
                    ? null
                    : snapshot.WithExtension(".pdl").FirstOrDefault(file =>
                        Utils.String.HashFileName(Path.GetFileNameWithoutExtension(file.Name)) == command.PlaceList);
                if (command.PlaceList != 0 && list == null)
                {
                    Log.Warning("The stage has no list {PlaceList:X6} of plants", command.PlaceList);
                }
                foreach (var plants in GrassPlanter.Plant(
                             command,
                             ground,
                             geometry?.GeoEffects ?? [],
                             list == null ? null : workspace.ReadAllBytes(list.Path)))
                {
                    // Some stages have a second command with the same plants, which the game shows further away.
                    if (!groups.Any(group => group.Model == command.Model && group.Plants[0].Row3 == plants[0].Row3))
                    {
                        groups.Add((command.Model, plants));
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                Log.Error(exception, "Failed to plant the grass {Model:X6}", command.Model);
            }
        }
        return groups.ToLookup(group => group.Model, group => group.Plants);
    }

    private static Dictionary<uint, WorkspacePath> BuildPathLookup(
        IReadOnlySet<uint> requiredHashes,
        WorkspaceSnapshot snapshot,
        IProgress<ProjectModelLoadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var paths = new Dictionary<uint, WorkspacePath>();
        var modelFiles = snapshot.WithExtension(".mdn").ToList();
        for (var index = 0; index < modelFiles.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var workspaceFile = modelFiles[index];
            var name = Path.GetFileNameWithoutExtension(workspaceFile.Name);
            if (!string.IsNullOrWhiteSpace(name))
            {
                var hash = Utils.String.HashFileName(name);
                if (requiredHashes.Contains(hash))
                {
                    paths.TryAdd(hash, workspaceFile.Path);
                }
            }

            if (index % 200 == 0)
            {
                progress?.Report(new ProjectModelLoadProgress(
                    modelFiles.Count > 0 ? (double)index / modelFiles.Count : 1,
                    $"Scanning {index}/{modelFiles.Count}"));
            }
        }

        return paths;
    }

    public static IReadOnlyDictionary<uint, WorkspacePath> BuildPathLookup(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var paths = new Dictionary<uint, WorkspacePath>();
        foreach (var workspaceFile in snapshot.WithExtension(".mdn"))
        {
            var name = Path.GetFileNameWithoutExtension(workspaceFile.Name);
            if (!string.IsNullOrWhiteSpace(name))
            {
                paths.TryAdd(Utils.String.HashFileName(name), workspaceFile.Path);
            }
        }
        return paths;
    }

    private static bool TryGetAsset(
        uint hash,
        IReadOnlyList<ModelSource> sources,
        IDictionary<uint, ModelAsset?> assets,
        CancellationToken cancellationToken,
        out ModelAsset asset)
    {
        if (!assets.TryGetValue(hash, out var known))
        {
            known = sources
                .Where(source => source.Paths.ContainsKey(hash))
                .Select(source => ReadAsset(source.Workspace, source.Paths[hash], sources, cancellationToken))
                .FirstOrDefault(read => read != null);
            assets[hash] = known;
        }
        asset = known!;
        return known != null;
    }

    private static ModelAsset? ReadAsset(
        IWorkspaceCatalog workspace,
        WorkspacePath path,
        IReadOnlyList<ModelSource> sources,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = workspace.OpenRead(path);
            var document = MdnFile.Read(stream);
            cancellationToken.ThrowIfCancellationRequested();
            return new ModelAsset(
                document,
                ResolveTextures(document, path, sources),
                BuildMaterials(document, path, sources));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to load project model {ModelPath}", path);
            return null;
        }
    }

    private static IReadOnlyList<StageMaterial> BuildMaterials(
        Mdn document,
        WorkspacePath path,
        IReadOnlyList<ModelSource> sources)
    {
        try
        {
            return StageMaterialBuilder.Build(document, hash => sources
                .Select(source => source.Textures.FindStageTexture(source.Workspace, hash))
                .FirstOrDefault(texture => texture != null));
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to read materials for project model {ModelPath}", path);
            return [];
        }
    }

    private static List<Model3D> BuildModels(
        ModelAsset asset,
        uint hash,
        string? nameSuffix = null,
        Vector3? position = null,
        Vector3? rotation = null,
        IReadOnlyList<Matrix4>? copies = null)
    {
        var models = MdnSceneRenderer.BuildModels(asset.Document, nameSuffix, position, rotation, copies);
        StageMaterialBuilder.Apply(asset.Materials, models);
        foreach (var model in models)
        {
            model.NameHash = hash;
        }
        return models;
    }

    /// <summary>Gives models one colour, a little darker where they do not face up or to the front.</summary>
    private static List<Model3D> Paint(List<Model3D> models, Vector3 color)
    {
        var light = Vector3.Normalize(new Vector3(0.3f, 0.7f, 0.6f));
        foreach (var model in models)
        {
            var normals = model.StageMesh?.Normals ?? [];
            var colors = new float[model.Positions.Length / 3 * 4];
            for (var vertex = 0; vertex < colors.Length / 4; vertex++)
            {
                var shade = vertex * 3 + 2 < normals.Length
                    ? 0.7f + 0.3f * Vector3.Dot(light, new Vector3(normals[vertex * 3], normals[vertex * 3 + 1], normals[vertex * 3 + 2]))
                    : 1;
                (colors[vertex * 4], colors[vertex * 4 + 1], colors[vertex * 4 + 2], colors[vertex * 4 + 3]) =
                    (color.X * shade, color.Y * shade, color.Z * shade, 1);
            }
            model.Colors = colors;
            model.UVs = [];
            // The look of the game would draw the material of the file.
            model.StageMesh = null;
            model.StageMaterial = null;
        }
        return models;
    }

    /// <summary>Models of a stage can use textures that only the shared stage has.</summary>
    private static Dictionary<uint, ResolvedTexture> ResolveTextures(
        Mdn document,
        WorkspacePath path,
        IReadOnlyList<ModelSource> sources)
    {
        var textures = new Dictionary<uint, ResolvedTexture>();
        foreach (var source in sources)
        {
            if (document.Textures.All(texture => textures.ContainsKey(unchecked((uint)texture.NameHash))))
            {
                break;
            }
            try
            {
                source.Textures.TryResolveAll(document, source.Workspace, out var found);
                foreach (var (hash, texture) in found)
                {
                    textures.TryAdd(hash, texture);
                }
            }
            catch (Exception exception)
            {
                Log.Error(exception, "Failed to resolve textures for project model {ModelPath}", path);
            }
        }
        return textures;
    }

    /// <summary>A stage to take models and their textures from.</summary>
    private sealed record ModelSource(
        IWorkspaceCatalog Workspace,
        IReadOnlyDictionary<uint, WorkspacePath> Paths,
        MdnTextureResolver Textures);

    private sealed record ModelAsset(
        Mdn Document,
        IReadOnlyDictionary<uint, ResolvedTexture> Textures,
        IReadOnlyList<StageMaterial> Materials);
}
