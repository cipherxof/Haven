using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Platform;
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

/// <summary>What the files of a stage need of the memory of the PS3.</summary>
/// <remarks>
/// The limits are the largest maps that came with the game: n006a for the textures and n004a for the other files. The
/// stage that is always loaded, the players and the screen need the same on every map, so they are left out. The sum of
/// the textures was compared with the video memory of 13 maps in training mode. The difference was the same on all of
/// them, to within 1 MB.
/// The native PC version plays together with the PS3, so its maps have to fit there, too. Their files are larger than
/// those of the PS3, and are counted with the size that they have there. For 18 of the 21 maps that both versions have,
/// that is the size of the PS3 files, to within 0.2 MB. The other three do not have the same models in both.
/// </remarks>
public sealed record StageMemory(MemoryUse Video, MemoryUse Main)
{
    public const long Megabyte = 1 << 20;

    internal const long VideoLimit = 718 * Megabyte / 10;
    internal const long MainLimit = 282 * Megabyte / 10;
    /// <summary>The shaders that every stage has on the PS3 only. They need 1.7 to 1.84 MB.</summary>
    internal const long ShaderSize = 18 * Megabyte / 10;
}

/// <summary>Adds up the files that the game loads for a stage. Edits that are not saved yet count, too.</summary>
public sealed class StageMemoryReader
{
    /// <summary>Unpacking the textures takes a second or more, so files that did not change are not read again.</summary>
    private IReadOnlyDictionary<(WorkspaceFile File, DateTime Changed), DldFile> _textures =
        new Dictionary<(WorkspaceFile, DateTime), DldFile>();
    private IReadOnlyDictionary<(WorkspaceFile File, DateTime Changed), long> _modelSizes =
        new Dictionary<(WorkspaceFile, DateTime), long>();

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

        var isNative = stage.Endianness == Endianness.Little;
        var textures = new Dictionary<(WorkspaceFile, DateTime), DldFile>();
        var modelSizes = new Dictionary<(WorkspaceFile, DateTime), long>();
        var dci = new DciSet(stage);
        var images = new HashSet<(uint List, byte Priority, uint Levels, int Image)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long video = 0, main = isNative ? StageMemory.ShaderSize : 0;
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
                    .Sum(loaded => isNative ? GetPs3Size(stage, loaded, modelSizes, cancellationToken) : loaded.Length);
            }
        }
        _textures = textures;
        _modelSizes = modelSizes;
        return new StageMemory(new MemoryUse(video, StageMemory.VideoLimit), new MemoryUse(main, StageMemory.MainLimit));
    }

    private long GetPs3Size(
        IWorkspaceCatalog stage,
        WorkspaceFile file,
        Dictionary<(WorkspaceFile, DateTime), long> modelSizes,
        CancellationToken cancellationToken)
    {
        switch (file.Extension)
        {
            // The navigation of the bots, which MGO2 does not have.
            case ".nv2" or ".zon":
                return 0;
            case ".mdn":
                break;
            default:
                return file.Length;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var key = KeyOf(file);
        if (!_modelSizes.TryGetValue(key, out var size))
        {
            try
            {
                size = MdnByteOrder.Swap(stage.ReadAllBytes(file.Path), stage.Endianness).Length;
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException($"{file.Name}: {exception.Message}", exception);
            }
        }
        modelSizes[key] = size;
        return size;
    }

    private static (WorkspaceFile File, DateTime Changed) KeyOf(WorkspaceFile file) =>
        (file, File.GetLastWriteTimeUtc(file.Path.PhysicalPath));

    private DldFile ReadTextures(
        IWorkspaceCatalog stage,
        WorkspaceFile file,
        Dictionary<(WorkspaceFile, DateTime), DldFile> textures)
    {
        var key = KeyOf(file);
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
