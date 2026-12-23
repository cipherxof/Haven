using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Txn;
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

    public static IReadOnlyList<MinimapTexture> Load(IWorkspaceCatalog workspace)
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
        try
        {
            using var stream = workspace.OpenRead(txnFile.Path);
            txn = new TxnFile(stream, workspace.Endianness);
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Failed to read minimap TXN '{TxnPath}'.", txnFile.Path);
            return [];
        }

        var containers = new LazyContainerSet(workspace, txnFile.Path);
        var textures = new List<MinimapTexture>();
        var workspaceStage = Path.GetFileName(Path.TrimEndingDirectorySeparator(workspace.RootPath));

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

            if (!containers.TryFindMainTexture(info.TriId, imageIndex, out var data))
            {
                continue;
            }

            byte[] rgba;
            try
            {
                rgba = DxtDecoder.DecodeToRgba(width, height, format, data);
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
        }

        return textures;
    }

    /// <summary>Builds the files for new pictures. The pictures keep their size.</summary>
    /// <param name="pictures">How opaque every pixel is, by the number of the texture.</param>
    /// <exception cref="InvalidOperationException">The stage has no minimap.</exception>
    public static IReadOnlyList<WorkspaceChange> BuildChanges(
        IWorkspaceCatalog workspace, IReadOnlyDictionary<uint, byte[]> pictures)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(pictures);
        if (workspace.Snapshot is not { } snapshot || FindList(snapshot) is not { } list)
        {
            throw new InvalidOperationException($"The stage has no {OnlineMapFileName}.");
        }
        var textures = new TxnTextureEditorService(list.Path, workspace);
        for (var index = 0; index < textures.Entries.Count; index++)
        {
            var entry = textures.Entries[index];
            if (pictures.TryGetValue(entry.Info.TexId, out var alpha))
            {
                if (alpha.Length != entry.Image.Width * entry.Image.Height)
                {
                    throw new InvalidDataException("The new minimap does not have the size of the one before.");
                }
                textures.ReplaceTexture(index, Dxt5Encoder.EncodeWhite(entry.Image.Width, entry.Image.Height, alpha));
            }
        }
        return textures.BuildChanges();
    }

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

        return ResolveStageProjection(label.Substring(mapPrefix + 4, 5));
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
