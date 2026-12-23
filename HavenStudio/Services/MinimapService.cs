using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Txn;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;
using Serilog;

namespace HavenStudio.Services;

/// <summary>
/// Decodes the level textures stored in a stage's <c>online_map.txn</c> for the minimap
/// panel. The grid texture is skipped; the remaining textures become one decoded RGBA
/// image per level and carry the game's stage-specific world-to-map projection.
/// </summary>
public static class MinimapService
{
    private const string OnlineMapFileName = "online_map.txn";

    /// <summary>What the minimaps of the game have in this field. Other textures have 6. Its meaning is not known.</summary>
    private const uint MinimapFlag = 4;

    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(MinimapService));

    /// <summary>The names of the pictures of the maps from the disc. Not all of them are in the dictionary.</summary>
    private static readonly Dictionary<uint, string> FloorNames = (
            from stage in Enumerable.Range(1, 18).Select(number => $"n{number:000}a").Append("moses")
            from floor in new[] { "", "_B1F", "_1F", "_2F", "_2F2", "_3F" }
            from kind in new[] { "", "_mini", "_grid" }
            select $"map_{stage}{floor}{kind}_alp")
        .ToDictionary(name => Utils.String.HashString(name));

    /// <param name="Id">The number of the texture in the list.</param>
    public sealed record MinimapTexture(
        uint Id,
        string Label,
        int Width,
        int Height,
        byte[] Rgba,
        MinimapProjection? Projection);

    /// <param name="withEmpty">Also gives textures of the list that have no data. They are transparent.</param>
    /// <exception cref="InvalidDataException">The list cannot be read. That is not the same as having none.</exception>
    public static IReadOnlyList<MinimapTexture> Load(IWorkspaceCatalog workspace, bool withEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var snapshot = workspace.Snapshot;
        if (snapshot is null)
        {
            return [];
        }

        if (FindList(snapshot) is not { } txnFile)
        {
            return [];
        }

        TxnFile txn;
        using (var stream = workspace.OpenRead(txnFile.Path))
        {
            txn = new TxnFile(stream, workspace.Endianness);
        }

        var containers = new LazyContainerSet(workspace, txnFile.Path);
        var textures = new List<MinimapTexture>();
        MinimapProjection? drawnScale = null;
        var workspaceStage = GetStageName(workspace);

        for (int index = 0; index < txn.ImageInfo.Count; index++)
        {
            var info = txn.ImageInfo[index];
            var label = ResolveName(info.TexId);
            if (IsGrid(label))
            {
                continue;
            }

            var imageIndex = txn.GetIndex(info);
            if (imageIndex < 0 || imageIndex >= txn.Images.Count)
            {
                continue;
            }

            var image = txn.Images[imageIndex];
            var format = GetDxtFormat(image.FourCC);
            if (format is null)
            {
                continue;
            }

            int width = info.Width > 0 ? info.Width : image.Width;
            int height = info.Height > 0 ? info.Height : image.Height;
            if (width <= 0 || height <= 0)
            {
                continue;
            }

            var hasData = containers.TryFindMainTexture(info.TriId, imageIndex, out var data);
            if (!hasData && !withEmpty)
            {
                continue;
            }

            byte[] rgba;
            try
            {
                rgba = hasData ? DxtDecoder.DecodeToRgba(width, height, format, data) : new byte[width * height * 4];
            }
            catch (Exception exception)
            {
                Log.Warning(exception, "Failed to decode minimap texture '{Label}'.", label);
                continue;
            }

            textures.Add(new MinimapTexture(
                info.TexId,
                label,
                width,
                height,
                rgba,
                ResolveProjection(label, workspaceStage)));
            drawnScale ??= hasData ? SettingsStore.Current.GetMinimapScale(GetKey(data)) : null;
        }

        // All pictures of a map have the same scale.
        return drawnScale is { } scale ? textures.ConvertAll(texture => texture with { Projection = scale }) : textures;
    }

    public static string GetStageName(IWorkspaceCatalog workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(workspace.RootPath));
    }

    /// <summary>The values that the game or the plugin of SaveMGO has for a stage, or null.</summary>
    public static MinimapProjection? FindGameScale(string stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return ResolveStageProjection(stage);
    }

    /// <summary>
    /// Remembers with which scale pictures were drawn, so that the map shows the camera at the right place when the game
    /// has other values for the stage.
    /// </summary>
    public static void RememberScale(IEnumerable<byte[]> pictures, int width, int height, MinimapProjection scale)
    {
        ArgumentNullException.ThrowIfNull(pictures);
        // A floor without anything looks the same on every map.
        foreach (var picture in pictures.Where(picture => picture.Any(alpha => alpha != 0)))
        {
            SettingsStore.Current.SetMinimapScale(GetKey(Dxt5Encoder.EncodeWhite(width, height, picture).MainData), scale);
        }
    }

    /// <summary>Stands for a picture, by the data of its texture.</summary>
    public static string GetKey(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)[..8]);

    /// <summary>Transparent pictures for a stage that has none.</summary>
    public static IReadOnlyList<MinimapTexture> CreateEmpty(string stage, MinimapSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.Names
            .Select(name => new MinimapTexture(
                Utils.String.HashString(name),
                name,
                set.Width,
                set.Height,
                new byte[set.Width * set.Height * 4],
                ResolveStageProjection(stage)))
            .ToArray();
    }

    /// <summary>
    /// Builds the files for new pictures. The pictures keep their size. What the stage does not have yet is added: the
    /// list, the pictures in it and the grid over them.
    /// </summary>
    /// <param name="pictures">How opaque every pixel is, by the number of the texture.</param>
    /// <param name="newSet">The set that the pictures are from if the stage does not have them.</param>
    /// <exception cref="InvalidOperationException">The stage has no place for a minimap.</exception>
    public static IReadOnlyList<WorkspaceChange> BuildChanges(
        IWorkspaceCatalog workspace, IReadOnlyDictionary<uint, byte[]> pictures, MinimapSet? newSet = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(pictures);
        var snapshot = workspace.Snapshot ?? throw new InvalidOperationException("The stage was not read yet.");
        var path = FindList(snapshot)?.Path;
        var isNew = path == null;
        if (isNew && newSet == null)
        {
            throw new InvalidOperationException($"The stage has no {OnlineMapFileName}.");
        }
        path ??= ModelImporter.ChoosePlace(workspace, OnlineMapFileName) ??
            throw new InvalidOperationException("The stage has no texture lists, so there is no archive or folder to add one to.");
        var textures = isNew
            ? TxnTextureEditorService.CreateList(path, workspace)
            : new TxnTextureEditorService(path, workspace);
        var container = ChooseContainer(textures);

        foreach (var name in newSet?.Names ?? [])
        {
            var id = Utils.String.HashString(name);
            if (textures.Entries.All(entry => entry.Info.TexId != id) && pictures.TryGetValue(id, out var alpha))
            {
                Add(id, Dxt5Encoder.EncodeWhite(newSet!.Width, newSet.Height, alpha));
            }
        }
        if (newSet != null && !textures.Entries.Any(IsGridEntry))
        {
            Add(
                Utils.String.HashString(newSet.GridName),
                Dxt5Encoder.EncodeWhite(
                    newSet.Width, newSet.Height, MinimapGrid.Paint(newSet.Width, newSet.Height, pictures.Values.ToArray())));
        }

        for (var index = 0; index < textures.Entries.Count; index++)
        {
            var entry = textures.Entries[index];
            if (IsGridEntry(entry) && entry is { MainTexture: null, MipTexture: null })
            {
                var floors = pictures.Values.Where(floor => floor.Length == entry.Image.Width * entry.Image.Height).ToArray();
                textures.ReplaceTexture(
                    index,
                    Dxt5Encoder.EncodeWhite(
                        entry.Image.Width, entry.Image.Height, MinimapGrid.Paint(entry.Image.Width, entry.Image.Height, floors)),
                    container);
                continue;
            }
            if (pictures.TryGetValue(entry.Info.TexId, out var alpha))
            {
                if (alpha.Length != entry.Image.Width * entry.Image.Height)
                {
                    throw new InvalidDataException("The new minimap does not have the size of the one before.");
                }
                textures.ReplaceTexture(index, Dxt5Encoder.EncodeWhite(entry.Image.Width, entry.Image.Height, alpha), container);
            }
        }

        var changes = textures.BuildChanges();
        // The game only loads loose files that are listed.
        return isNew && StageManifest.Change(workspace, [path], [], []) is { } manifest ? [.. changes, manifest] : changes;

        void Add(uint id, DdsTextureData data) => textures.AddTexture(data, id, container, container).Info.Flag = MinimapFlag;

        static bool IsGridEntry(TxnTextureEditorService.TxnTextureEntry entry) => IsGrid(ResolveName(entry.Info.TexId));
    }

    /// <summary>The stages of the game have their minimap in cache_nodld.dlz, or in a version of it from an update.</summary>
    private static TxnTextureEditorService.ContainerRef ChooseContainer(TxnTextureEditorService textures) =>
        textures.Containers
            .OrderByDescending(container => container.Name.StartsWith("cache_nodld", StringComparison.OrdinalIgnoreCase))
            .ThenBy(container => container.Name.Length)
            .FirstOrDefault() ??
        throw new InvalidOperationException("The stage has no files with texture data (.dlz), so there is no place for the pictures.");

    private static WorkspaceFile? FindList(WorkspaceSnapshot snapshot) => snapshot.Files.FirstOrDefault(file =>
        string.Equals(file.Name, OnlineMapFileName, StringComparison.OrdinalIgnoreCase));

    private static MinimapProjection? ResolveProjection(string label, string workspaceStage)
    {
        if (ResolveStageProjection(workspaceStage) is { } workspaceProjection)
        {
            return workspaceProjection;
        }

        var mapPrefix = label.IndexOf("map_", StringComparison.OrdinalIgnoreCase);
        if (mapPrefix < 0 || label.Length < mapPrefix + 9)
        {
            return null;
        }

        // A new map can have the pictures of another one, but it lies somewhere else.
        var map = label.Substring(mapPrefix + 4, 5);
        return MinimapSet.IsMap(workspaceStage) && !workspaceStage.StartsWith(map[..4], StringComparison.OrdinalIgnoreCase)
            ? null
            : ResolveStageProjection(map);
    }

    private static MinimapProjection? ResolveStageProjection(string stage)
    {
        if (stage.Length < 5)
        {
            return null;
        }

        // The values that the game has for its full map. They are part of the program.
        return stage[..5].ToLowerInvariant() switch
        {
            "n001a" => new MinimapProjection(0.079, 0.080, 500, -5000, 8192, 8192),
            "n002a" => new MinimapProjection(0.085, 0.088, 1500, 98500, 9638, 9638),
            "n003a" => new MinimapProjection(0.090, 0.090, -1420, -12700, 8192, 8192),
            "n004a" => new MinimapProjection(0.060, 0.060, -17500, 63000, 8192, 8192),
            "n005a" => new MinimapProjection(0.078, 0.080, 5500, 5500, 8192, 8192),
            "n006a" => new MinimapProjection(0.092, 0.096, 1300, -3800, 8192, 8192),
            "n007a" => new MinimapProjection(0.118, 0.118, 200, -1600, 8192, 8192),
            "n008a" => new MinimapProjection(0.078, 0.078, 1800, -1000, 8192, 8192),
            "n009a" => new MinimapProjection(0.081, 0.080, 40, 34500, 8192, 8192),
            "n010a" => new MinimapProjection(0.096, 0.099, -23800, 3500, 8192, 8192),
            "n012a" => new MinimapProjection(0.068, 0.068, 7000, 88500, 16384, 8192),
            "n013a" => new MinimapProjection(0.059, 0.059, -11000, 8500, 8192, 8192),
            "n014a" => new MinimapProjection(0.048, 0.048, 2000, -39000, 8192, 8192),
            "n015a" => new MinimapProjection(0.070, 0.068, 5800, 8500, 8192, 8192),
            "n018a" => new MinimapProjection(0.047, 0.047, -40050, -83520, 8192, 8192),
            // The maps of SaveMGO, whose plugin sets the values.
            "sm_ll" => new MinimapProjection(0.060, 0.060, 0, -8000, 8192, 8192),
            "sm_dd" => new MinimapProjection(0.065, 0.064, -105000, -100000, 8192, 8192),
            "n020a" => new MinimapProjection(0.048, 0.044, -1800, 108000, 8192, 8192),
            "n022a" => new MinimapProjection(0.075, 0.075, 45000, -59500, 8192, 8192),
            "n024a" => new MinimapProjection(0.077, 0.077, 102000, 205000, 8192, 8192),
            _ => null
        };
    }

    private static bool IsGrid(string label) =>
        label.Contains("grid", StringComparison.OrdinalIgnoreCase);

    private static string ResolveName(uint hash) =>
        DictionaryFile.TryGetLookupName(hash, out var name) || FloorNames.TryGetValue(hash, out name)
            ? name
            : hash.ToString("X8");

    private static string? GetDxtFormat(ushort fourCc) => fourCc switch
    {
        9 => "DXT1",
        10 => "DXT3",
        11 => "DXT5",
        _ => null
    };

    /// <summary>
    /// Loads DLD/DLZ containers on demand while searching for texture data, trying the
    /// containers beside the TXN first so a co-located minimap never has to unpack the
    /// stage's large caches.
    /// </summary>
    private sealed class LazyContainerSet
    {
        private readonly IWorkspaceCatalog _workspace;
        private readonly List<WorkspaceFile> _orderedContainers;
        private readonly Dictionary<WorkspacePath, DldFile?> _loaded = new();
        private readonly DciSet _dci;

        public LazyContainerSet(IWorkspaceCatalog workspace, WorkspacePath txnPath)
        {
            _workspace = workspace;
            _dci = new DciSet(workspace);
            var snapshot = workspace.Snapshot;
            var containers = snapshot is null
                ? Enumerable.Empty<WorkspaceFile>()
                : snapshot.WithExtension(".dld").Concat(snapshot.WithExtension(".dlz"));
            _orderedContainers = containers
                .OrderByDescending(container => container.Path.IsSameDirectoryAs(txnPath))
                .ToList();
        }

        public bool TryFindMainTexture(uint triId, int imageIndex, out byte[] data)
        {
            foreach (var container in _orderedContainers)
            {
                var dld = EnsureLoaded(container);
                var texture = dld?.FindTexture(triId, imageIndex, DldPriority.Main);
                if (texture != null)
                {
                    data = texture.Data;
                    return true;
                }
            }

            data = [];
            return false;
        }

        private DldFile? EnsureLoaded(WorkspaceFile container)
        {
            if (_loaded.TryGetValue(container.Path, out var cached))
            {
                return cached;
            }

            DldFile? dld = null;
            try
            {
                dld = TextureContainer.Read(_workspace, container.Path, _dci);
            }
            catch (Exception exception)
            {
                Log.Warning(exception, "Failed to load minimap container '{ContainerPath}'.", container.Path);
            }

            _loaded[container.Path] = dld;
            return dld;
        }
    }
}
