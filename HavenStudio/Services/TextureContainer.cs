using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Dlz;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services;

/// <summary>Reads and builds the files that hold texture data: DLD, and DLZ, which is a compressed DLD.</summary>
public static class TextureContainer
{
    private const string CompressedExtension = ".dlz";

    public static bool IsContainer(string extension) => extension is ".dld" or CompressedExtension;

    /// <param name="dci">Shared by those who change the data, so that they also save its .dci files.</param>
    public static DldFile Read(IWorkspaceCatalog workspace, WorkspacePath path, DciSet? dci = null)
    {
        using var input = workspace.OpenRead(path);
        var dld = Read(input, path.Extension, workspace.Endianness);
        dld.Dci = (dci ?? new DciSet(workspace)).For(path);
        return dld;
    }

    public static DldFile Read(Stream input, string extension, Endianness endianness)
    {
        if (extension != CompressedExtension)
        {
            return new DldFile(input, endianness);
        }
        using var unpacked = new MemoryStream();
        new DlzFile(input, endianness).Unpack(unpacked);
        unpacked.Position = 0;
        return new DldFile(unpacked, endianness);
    }

    public static byte[] Build(DldFile dld, WorkspacePath path, Endianness endianness)
    {
        using var output = new MemoryStream();
        dld.HasEndEntry |= path.Extension == CompressedExtension;
        dld.Save(output, endianness);
        if (path.Extension == CompressedExtension)
        {
            DlzFile.Pack(output.ToArray()).Save(output, endianness);
        }
        return output.ToArray();
    }

    /// <summary>
    /// Builds a file again after textures were added to the end. The others are copied as they are, because packing
    /// them takes seconds.
    /// </summary>
    /// <param name="dld">The textures that were read from the file, and behind them the new ones.</param>
    public static byte[] Append(IWorkspaceCatalog workspace, WorkspacePath path, DldFile dld, int addedCount)
    {
        var knownCount = dld.Textures.Count - addedCount;
        var knownSize = dld.Textures.Take(knownCount).Sum(texture => texture.SerializedSize);
        using var input = workspace.OpenRead(path);
        var archive = path.Extension == CompressedExtension ? new DlzFile(input, workspace.Endianness) : null;
        if ((archive?.UnpackedSize ?? input.Length) != knownSize + (dld.HasEndEntry ? DldTexture.HeaderSize : 0))
        {
            // There is something else between the textures.
            return Build(dld, path, workspace.Endianness);
        }

        using var end = new MemoryStream();
        new DldFile
        {
            Textures = dld.Textures.Skip(knownCount).ToList(),
            HasEndEntry = dld.HasEndEntry || archive != null
        }.Save(end, workspace.Endianness);
        using var output = new MemoryStream(checked((int)(input.Length + end.Length)));
        if (archive == null)
        {
            input.Position = 0;
            input.CopyTo(output);
            output.Position = knownSize;
            end.WriteTo(output);
        }
        else
        {
            archive.ReplaceEnd(knownSize, end.ToArray());
            archive.Save(output, workspace.Endianness);
        }
        return output.ToArray();
    }
}
