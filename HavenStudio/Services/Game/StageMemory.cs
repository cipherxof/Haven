using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using HavenStudio.Formats.Dld;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services.Game;

public enum MemoryLevel
{
    Good,
    /// <summary>Close to the limit.</summary>
    Caution,
    /// <summary>Over the limit.</summary>
    Danger
}

/// <summary>What the files of a stage need of one of the two memories of the PS3, in bytes.</summary>
public sealed record MemoryUse(long Used, long Limit)
{
    private const double CautionShare = 0.93;

    public double Share => (double)Used / Limit;

    public MemoryLevel Level =>
        Used > Limit ? MemoryLevel.Danger : Share > CautionShare ? MemoryLevel.Caution : MemoryLevel.Good;
}

/// <summary>What the files of an MGO2 stage need of the memory of the PS3.</summary>
/// <remarks>
/// The limits are the largest maps that came with the game: n006a for the textures and n004a for the other files. The
/// stage that is always loaded, the players and the screen need the same on every map, so they are left out. The sum of
/// the textures was compared with the video memory of 13 maps in training mode. The difference was the same on all of
/// them, to within 1 MB.
/// </remarks>
public sealed record StageMemory(MemoryUse Video, MemoryUse Main)
{
    public const long Megabyte = 1 << 20;

    internal const long VideoLimit = 718 * Megabyte / 10;
    internal const long MainLimit = 282 * Megabyte / 10;
}

/// <summary>Adds up the files that the game loads for a stage. Edits that are not saved yet count, too.</summary>
public sealed class StageMemoryReader
{
    /// <summary>Unpacking the textures takes a second or more, so files that did not change are not read again.</summary>
    private IReadOnlyDictionary<(WorkspaceFile File, DateTime Changed), DldFile> _textures =
        new Dictionary<(WorkspaceFile, DateTime), DldFile>();

    /// <returns>Null when the stage has no list of the files that the game loads.</returns>
    public StageMemory? Read(IWorkspaceCatalog stage, CancellationToken cancellationToken = default)
    {
        var snapshot = stage.Snapshot!;
        var files = snapshot.Files
            .Where(file => !file.IsArchiveEntry)
            .DistinctBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
        if (!files.TryGetValue(ModelImporter.ManifestName, out var manifest))
        {
            return null;
        }

        var textures = new Dictionary<(WorkspaceFile, DateTime), DldFile>();
        var dci = new DciSet(stage);
        var images = new HashSet<(uint List, byte Priority, uint Levels, int Image)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long video = 0, main = 0;
        foreach (var name in StageExporter.Lines(stage.ReadAllBytes(manifest.Path)).Select(StageExporter.FileOf).OfType<string>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!files.TryGetValue(name, out var file))
            {
                continue;
            }
            if (TextureContainer.IsContainer(file.Extension))
            {
                var data = ReadTextures(stage, file, textures);
                data.Dci = dci.For(file.Path);
                // Updates replace images of other files. The game uses the first one. MipmapCount has a bit for every
                // level, because an image can be in several pieces.
                video += data.Textures
                    .Where(texture => data.ImageOf(texture) is >= 0 and var image &&
                                      images.Add((texture.HashId, texture.Priority, texture.MipmapCount, image)))
                    .Sum(texture => (long)texture.DataSize);
            }
            else
            {
                main += (file.IsArchiveContainer ? snapshot.InArchive(file.Path.PhysicalPath) : [file])
                    .Where(loaded => names.Add(loaded.Name))
                    .Sum(loaded => loaded.Length);
            }
        }
        _textures = textures;
        return new StageMemory(new MemoryUse(video, StageMemory.VideoLimit), new MemoryUse(main, StageMemory.MainLimit));
    }

    private DldFile ReadTextures(
        IWorkspaceCatalog stage,
        WorkspaceFile file,
        Dictionary<(WorkspaceFile, DateTime), DldFile> textures)
    {
        var key = (file, File.GetLastWriteTimeUtc(file.Path.PhysicalPath));
        if (!textures.TryGetValue(key, out var data) && !_textures.TryGetValue(key, out data))
        {
            using var input = stage.OpenRead(file.Path);
            data = TextureContainer.Read(input, file.Extension, stage.Endianness);
            foreach (var texture in data.Textures)
            {
                // Only the sizes are needed, and the images take a lot of memory.
                texture.Data = [];
            }
        }
        textures[key] = data;
        return data;
    }
}
