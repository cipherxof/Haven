using System;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Dci;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Qar;
using HavenStudio.Formats.Txn;
using HavenStudio.Formats.Zon;
using HavenStudio.Services;

namespace HavenStudio.Mcp.Tools;

/// <summary>Finds files that the game could not read, before they get into a stage.</summary>
internal static class FileCheck
{
    /// <returns>Why the contents do not fit the name of the file. Null when they do, or when Haven does not know the format.</returns>
    public static string? FindError(string fileName, byte[] data, Endianness byteOrder)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        using var stream = new MemoryStream(data, writable: false);
        try
        {
            switch (extension)
            {
                case ".gcx":
                    GcxFile.Read(stream);
                    break;
                case ".geom":
                    new GeomFile(stream, byteOrder).CloseStream();
                    break;
                case ".mdn":
                    MdnFile.Read(stream);
                    break;
                case ".txn":
                    _ = new TxnFile(stream, byteOrder);
                    break;
                case ".dci":
                    DciFile.Read(stream, byteOrder);
                    break;
                case ".dld" or ".dlz":
                    // The format has no mark of its own, so anything short is read as a file without textures.
                    if (TextureContainer.Read(stream, extension, byteOrder).Textures.Count == 0 && data.Any(value => value != 0))
                    {
                        return "It has no texture data.";
                    }
                    break;
                case ".dar":
                    DarFile.Read(stream, ArchiveByteOrder.Detect(stream, extension, byteOrder));
                    break;
                case ".qar":
                    QarFile.Read(stream, ArchiveByteOrder.Detect(stream, extension, byteOrder));
                    break;
                case ".lt2" or ".lt3":
                    LitFile.Read(stream);
                    break;
                case ".zon":
                    ZonFile.Read(stream);
                    break;
                case ".nv2":
                    Nv2File.Read(stream);
                    break;
            }
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }
}
