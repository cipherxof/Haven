using System;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Txn;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Services;

public static class TxnTextureDumpService
{
    public sealed record DumpSummary(int Total, int Dumped, int Skipped);

    /// <summary>
    /// Writes the textures of a list as DDS files with all their levels. Their names are the ones that
    /// <see cref="TxnTextureEditorService.AddOrReplace"/> expects.
    /// </summary>
    /// <param name="isWanted">Null writes all textures.</param>
    public static DumpSummary DumpAll(
        WorkspacePath txnPath,
        IWorkspaceCatalog workspace,
        string outputFolder,
        Func<TxnInfo, bool>? isWanted = null)
    {
        ArgumentNullException.ThrowIfNull(txnPath);
        ArgumentNullException.ThrowIfNull(workspace);
        if (string.IsNullOrWhiteSpace(outputFolder)) throw new ArgumentException("Output folder is required.", nameof(outputFolder));

        Directory.CreateDirectory(outputFolder);

        using var stream = workspace.OpenRead(txnPath);
        var txn = new TxnFile(stream, workspace.Endianness);
        var containers = workspace.Snapshot?.Files
            .Where(file => TextureContainer.IsContainer(file.Extension))
            .Select(file => TextureContainer.Read(workspace, file.Path))
            .ToArray() ?? [];

        var infos = txn.ImageInfo.Where(info => isWanted?.Invoke(info) ?? true).ToArray();
        int dumped = infos.Count(info => Dump(txn, info, containers, outputFolder));
        return new DumpSummary(infos.Length, dumped, infos.Length - dumped);
    }

    private static bool Dump(TxnFile txn, TxnInfo info, DldFile[] containers, string outputFolder)
    {
        var imageIndex = txn.GetIndex(info);
        if (imageIndex < 0 || imageIndex >= txn.Images.Count)
        {
            return false;
        }

        // The texture can be a part of the image, but the data is always that of the whole image.
        var image = txn.Images[imageIndex];
        var records = containers
            .SelectMany(container => container.Textures)
            .Where(texture => texture.HashId == info.TriId && texture.EntryNumber == imageIndex)
            .OrderBy(texture => texture.Priority)
            .Select(texture => (ReadOnlyMemory<byte>)texture.Data)
            .ToArray();
        var levels = StageTextureBuilder.SplitSizes(
            image.Width, image.Height, image.FourCC, records, out var width, out var height);
        if (levels.Length == 0 || GetDxtFormat(image.FourCC) is not { } format)
        {
            return false;
        }

        DdsFile.Create(
            Path.Combine(outputFolder, $"{GetName(info.TexId)}.dds"),
            height,
            width,
            format,
            levels.Length,
            levels.SelectMany(level => level.ToArray()).ToArray());
        return true;
    }

    private static string? GetDxtFormat(ushort fourCc)
    {
        return fourCc switch
        {
            9 => "DXT1",
            10 => "DXT3",
            11 => "DXT5",
            _ => null
        };
    }

    /// <summary>The name of a texture. Read as a name again, it always gives the same hash.</summary>
    public static string GetName(uint hash)
    {
        // Some names would be read as another hash.
        return DictionaryFile.TryGetLookupName(hash, out var name) &&
               name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
               TxnTextureEditorService.ResolveTextureId(name) == hash
            ? name
            : $"{hash:X8}";
    }
}
