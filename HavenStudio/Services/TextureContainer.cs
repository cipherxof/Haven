using System;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Dlz;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Services;

/// <summary>Reads and builds the files that hold texture data: DLD, and DLZ, which is a compressed DLD.</summary>
public static class TextureContainer
{
    private const int ChunkSize = 60000;
    private const int MinimumChunkSize = 1024;
    private const string CompressedExtension = ".dlz";

    public static bool IsContainer(string extension) => extension is ".dld" or CompressedExtension;

    public static DldFile Read(IWorkspaceCatalog workspace, WorkspacePath path)
    {
        using var input = workspace.OpenRead(path);
        if (path.Extension != CompressedExtension)
        {
            return new DldFile(input, workspace.Endianness);
        }
        using var unpacked = new MemoryStream();
        new DlzFile(input, workspace.Endianness).Unpack(unpacked);
        unpacked.Position = 0;
        return new DldFile(unpacked, workspace.Endianness);
    }

    public static byte[] Build(DldFile dld, WorkspacePath path, Endianness endianness)
    {
        using var output = new MemoryStream();
        dld.Save(output, endianness);
        if (path.Extension != CompressedExtension)
        {
            return output.ToArray();
        }
        var dlz = new DlzFile(BuildChunks(output.ToArray()));
        dlz.Save(output, endianness);
        return output.ToArray();
    }

    private static List<DlzDataContainer> BuildChunks(byte[] data)
    {
        var chunks = new List<DlzDataContainer>();
        for (var offset = 0; offset < data.Length;)
        {
            var size = Math.Min(ChunkSize, data.Length - offset);
            byte[] compressed;
            while ((compressed = Compression.DeflateBuffer(data.AsSpan(offset, size).ToArray())).Length > ushort.MaxValue)
            {
                size /= 2;
                if (size <= MinimumChunkSize)
                {
                    throw new InvalidOperationException("Unable to pack DLZ data: compressed chunk too large.");
                }
            }
            chunks.Add(new DlzDataContainer(compressed.Length, size, compressed));
            offset += size;
        }
        return chunks;
    }
}
