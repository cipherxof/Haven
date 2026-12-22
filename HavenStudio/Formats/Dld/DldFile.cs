using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dci;

namespace HavenStudio.Formats.Dld;

public enum DldPriority
{
    Main = 0,
    Mipmaps = 3,
}

public class DldFile
{
    public List<DldTexture> Textures = new List<DldTexture>();
    /// <summary>Whether an empty entry follows the textures. All compressed files of the game have one.</summary>
    public bool HasEndEntry;
    public readonly string Name = "";
    public readonly string Filename = "";
    /// <summary>Says which entries hold which images. Null when an entry has the number of its image.</summary>
    public DciIndex? Dci { get; set; }

    public DldFile()
    {
    }

    public DldFile(string path)
        : this(path, EndianBinaryReader.DefaultEndianness)
    {
    }

    public DldFile(string path, Endianness endianness)
    {
        Name = Path.GetFileName(path);
        Filename = path;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        ReadFromStream(stream, endianness);
    }

    public DldFile(Stream stream, Endianness endianness)
    {
        ReadFromStream(stream, endianness);
    }

    public void Save(string path, Endianness endianness)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Save(stream, endianness);
    }

    public void Save(Stream stream, Endianness endianness)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        if (!stream.CanWrite || !stream.CanSeek)
            throw new ArgumentException("DLD writing requires a writable, seekable stream.", nameof(stream));

        stream.SetLength(0);
        stream.Position = 0;
        using var writer = new EndianBinaryWriter(stream, endianness, leaveOpen: true);
        foreach (var texture in Textures)
        {
            texture.WriteTo(writer);
        }
        if (HasEndEntry)
        {
            writer.Write(new byte[DldTexture.HeaderSize]);
        }

        writer.Flush();
    }

    private void ReadFromStream(Stream stream, Endianness endianness)
    {
        if (!stream.CanSeek)
        {
            throw new ArgumentException("DLD reading requires a seekable stream.", nameof(stream));
        }

        using var reader = new EndianBinaryReader(stream, endianness, leaveOpen: true);
        while (stream.Position < stream.Length)
        {
            var alignedPosition = checked((stream.Position + 0xF) & ~0xFL);
            if (alignedPosition > stream.Length || stream.Length - alignedPosition < 0x20)
            {
                break;
            }

            stream.Position = alignedPosition;
            var texture = new DldTexture(reader);
            HasEndEntry = texture.Type == 0;
            if (!HasEndEntry)
            {
                Textures.Add(texture);
            }
        }
    }

    /// <returns>The place of the image that the data belongs to, or -1 when the game does not use it.</returns>
    public int ImageOf(DldTexture texture) =>
        Dci?.Find(texture.HashId, (DldPriority)texture.Priority)?.ImageOf(texture.EntryNumber) ?? (int)texture.EntryNumber;

    /// <param name="imageIndex">The place of the image in the texture list.</param>
    public DldTexture? FindTexture(uint objectId, int imageIndex, DldPriority prio)
    {
        var entry = Dci?.Find(objectId, prio);
        for (int i = 0; i < Textures.Count; i++)
        {
            var texture = Textures[i];

            if (texture.HashId == objectId && texture.Priority == (byte)prio &&
                (entry?.ImageOf(texture.EntryNumber) ?? (int)texture.EntryNumber) == imageIndex)
            {
                return texture;
            }
        }

        return null;
    }

    /// <summary>All data of an image, with every priority that it has.</summary>
    public IEnumerable<DldTexture> FindTextures(uint objectId, int imageIndex) =>
        Textures.Where(texture => texture.HashId == objectId && ImageOf(texture) == imageIndex);

    public bool RemoveTexture(DldTexture texture)
    {
        for (int i = 0; i < Textures.Count; i++)
        {
            if (Textures[i] == texture)
            {
                for (int n = 0; n < Textures.Count; n++)
                {
                    if (Textures[n].HashId == texture.HashId && Textures[n].EntryNumber > texture.EntryNumber)
                    {
                        Textures[n].EntryNumber -= 1;
                    }
                }
            }
        }

        return Textures.Remove(texture);
    }
}
