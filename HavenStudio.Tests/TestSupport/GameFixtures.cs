using HavenStudio.Extensions;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Qar;
using HavenStudio.Formats.Txn;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Builds small stages in the layout of the game.</summary>
internal static class GameFixtures
{
    public static uint Hash(string name) => HavenStudio.Utils.String.HashString(name);

    public static byte[] Model(string textureList, params string[] textures)
    {
        var model = new Mdn { TxnFilenameHash = (int)Hash(textureList), Bounds = new MdnBounds() };
        model.Textures.AddRange(textures.Select(name => new MdnTexture { NameHash = (int)Hash(name) }));
        using var stream = new MemoryStream();
        MdnFile.Write(stream, model, Endianness.Big);
        return stream.ToArray();
    }

    /// <summary>An upright square of 200 units with one texture.</summary>
    public static Mdn Square(int textureHash)
    {
        var model = new Mdn { Bounds = new MdnBounds() };
        var vertices = new MdnVertexBuffer();
        var positions = vertices.GetElementByType(MdnVertexBuffer.TypePositions);
        positions.Format = MdnVertexBuffer.FormatFloat;
        positions.GetFloatData().AddRange([-100, 0, 0, 100, 0, 0, 100, 200, 0, -100, 200, 0]);
        vertices.Elements.Add(positions);
        var faces = new MdnFaceBuffer();
        faces.Indices.AddRange([0, 1, 2, 0, 2, 3]);
        model.Faces.Add(new MdnFace { Type = unchecked((short)0x8000), Count = 6, Offset = 0, Group = 0 });
        model.VertexBuffers.Add(vertices);
        model.VertexIndices.Add(new MdnVertexIndex { FaceSectionStart = 0, FaceSectionCount = 1, VertexCount = 4 });
        model.FaceBuffers.Add(faces);
        model.Materials.Add(new MdnMaterial { DiffuseIndex = 0 });
        model.Textures.Add(new MdnTexture { NameHash = textureHash });
        return model;
    }

    /// <summary>A texture list whose entries share one object ID, as the lists of the game do.</summary>
    public static byte[] TextureList(string name, params string[] textures)
    {
        var list = new TxnFile();
        foreach (var texture in textures)
        {
            var info = new TxnInfo(Hash(texture), Hash(name), 4, 4, 0, 0, 0, 1, 1, 0, 0);
            list.Images.Add(new TxnImage(4, 4, 9, 1, 0, 0));
            list.ImageInfo.Add(info);
            list.IndexLookup[info] = list.Images.Count - 1;
        }
        using var stream = new MemoryStream();
        list.Save(stream, Endianness.Big);
        return stream.ToArray();
    }

    public static byte[] TextureData(string extension, params (string List, int Row, DldPriority Priority, byte Fill)[] textures)
    {
        var data = new DldFile();
        data.Textures.AddRange(textures.Select(texture => new DldTexture(
            0x91, texture.Priority, Hash(texture.List), 8, 8, 1, (uint)texture.Row,
            Enumerable.Repeat(texture.Fill, 8).ToArray())));
        return TextureContainer.Build(data, WorkspacePath.Physical("/cache" + extension), Endianness.Big);
    }

    public static byte[] Dar(params (string Name, byte[] Data)[] files)
    {
        var dar = new Dar();
        dar.Entries.AddRange(files.Select(file => new DarEntry(file.Name, file.Data)));
        using var stream = new MemoryStream();
        DarFile.Write(stream, dar, Endianness.Big);
        return stream.ToArray();
    }

    public static byte[] Qar(params (string Name, byte[] Data)[] files)
    {
        var qar = new Qar();
        foreach (var (name, data) in files)
        {
            qar.Add(name, data);
        }
        using var stream = new MemoryStream();
        QarFile.Write(stream, qar, Endianness.Big);
        return stream.ToArray();
    }

    /// <summary>The list o/dl/.p of MGO2, with a header that has the name of one package.</summary>
    public static byte[] BuildUpdateList(params string[] paths)
    {
        var folders = new List<string>();
        using var stream = new MemoryStream();
        stream.Write("DLT2"u8);
        stream.Write(Enumerable.Repeat((byte)0xCC, 24).ToArray());
        stream.Write([0, .. ".p"u8, 0, 0, .. "p"u8, 0, 0]);
        foreach (var path in paths)
        {
            var parts = path.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                var folder = string.Join('/', parts[..i]);
                if (!folders.Contains(folder))
                {
                    WriteEntry(folder, isFolder: true);
                    folders.Add(folder);
                }
            }
            WriteEntry(path, isFolder: false);
            // Files have numbers too.
            folders.Add(string.Empty);
        }
        return stream.ToArray();

        void WriteEntry(string path, bool isFolder)
        {
            var parent = path.Contains('/') ? folders.IndexOf(path[..path.LastIndexOf('/')]) : 0xFFFF;
            stream.Write([.. System.Text.Encoding.Latin1.GetBytes(path[(path.LastIndexOf('/') + 1)..]), 0]);
            stream.Write([(byte)(parent >> 8), (byte)parent, (byte)(isFolder ? 1 : 0)]);
            if (!isFolder)
            {
                stream.Write(Enumerable.Repeat((byte)0xDD, 24).ToArray());
            }
        }
    }

    public static string WriteStage(TempDirectory temp, string folder, params (string Name, byte[] Data)[] files)
    {
        var path = Directory.CreateDirectory(temp.GetPath(folder)).FullName;
        foreach (var (name, data) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(path, name))!);
            File.WriteAllBytes(Path.Combine(path, name), data);
        }
        return path;
    }

    public static async Task<WorkspaceCatalog> OpenAsync(string folder)
    {
        var catalog = new WorkspaceCatalog(folder, Endianness.Big);
        await catalog.ScanAsync();
        return catalog;
    }
}
