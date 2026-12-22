using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Txn;
using HavenStudio.Services;

namespace HavenStudio.Formats.Octocamo;

/// <summary>Reads the pictures of the muscle suit patterns from the pattern list of the game.</summary>
public static class OctocamoPatternFile
{
    public const string FileName = "slot_oct_list_online.slot";

    /// <summary>The width and height of a picture. The pictures of the game are scaled to it.</summary>
    public const int Size = 128;

    private const int PageSize = 0x800;
    private const int EntrySize = 16;
    private const int PatternType = 0x26;
    private const int DataType = 0x21;
    private const int TextureListType = 0x03;
    private const int CompressedType = 0x7E;
    private const int SectionType = 0x7F;

    private sealed record Resource(int Type, uint Hash, int Offset, int Length);

    /// <summary>The pictures as RGBA, by pattern.</summary>
    /// <exception cref="InvalidDataException">The file is not a list of patterns.</exception>
    public static IReadOnlyDictionary<uint, byte[]> Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < PageSize)
        {
            throw new InvalidDataException("The pattern list is too short.");
        }
        var pictures = new Dictionary<uint, byte[]>();
        var position = PageSize;
        for (var page = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(8)); page > 0; page--)
        {
            var resources = ReadPage(data, ref position);
            if (resources.Any(resource => resource.Type == PatternType))
            {
                ReadPictures(data, resources, pictures);
            }
        }
        return pictures;
    }

    private static List<Resource> ReadPage(byte[] data, ref int position)
    {
        var count = checked((int)ReadUInt32(data, position));
        if (count < 1 || position + 8L + count * (long)EntrySize > data.Length)
        {
            throw new InvalidDataException("The pattern list has a damaged page.");
        }
        var cursor = Align(position + 8 + count * EntrySize);
        var section = 0;
        var resources = new List<Resource>();
        for (var index = 0; index < count; index++)
        {
            var entry = position + 8 + index * EntrySize;
            var id = ReadUInt32(data, entry);
            var type = (int)(id >> 24);
            var hash = id & 0xFFFFFF;
            var offset = ReadOffset(data, entry + 8);
            if (type == SectionType)
            {
                if (hash != 0)
                {
                    section = cursor = Align(cursor);
                }
                else
                {
                    cursor = checked(section + offset);
                }
            }
            else if (type == CompressedType)
            {
                throw new InvalidDataException("Compressed pattern lists are not supported.");
            }
            else if (id != 0 && index + 1 < count)
            {
                // A resource ends where the next one starts.
                var length = ReadOffset(data, entry + EntrySize + 8) - offset;
                var start = checked(section + offset);
                if (length < 0 || start < 0 || start + (long)length > data.Length)
                {
                    throw new InvalidDataException("The pattern list has a resource outside of the file.");
                }
                resources.Add(new Resource(type, hash, start, length));
            }
        }
        position = Align(cursor);
        return resources;
    }

    private static void ReadPictures(byte[] data, List<Resource> resources, Dictionary<uint, byte[]> pictures)
    {
        var textureData = resources.Where(resource => resource.Type == DataType).Select(resource =>
        {
            using var stream = Open(data, resource);
            return TextureContainer.Read(stream, ".dlz", Endianness.Big);
        }).ToArray();

        foreach (var pattern in resources.Where(resource => resource.Type == PatternType))
        {
            if (pattern.Length < 0x14 || ReadUInt32(data, pattern.Offset) != pattern.Hash)
            {
                throw new InvalidDataException("The pattern list has a damaged pattern.");
            }
            var listHash = ReadUInt32(data, pattern.Offset + 4);
            var texture = ReadUInt32(data, pattern.Offset + 0x10);
            if (resources.FirstOrDefault(r => r.Type == TextureListType && r.Hash == listHash) is not { } list)
            {
                continue;
            }
            using var stream = Open(data, list);
            var textures = new TxnFile(stream, Endianness.Big);
            if (textures.ImageInfo.FirstOrDefault(info => info.TexId == texture) is not { } info)
            {
                continue;
            }
            var index = textures.GetIndex(info);
            if (index < 0 || index >= textures.Images.Count)
            {
                continue;
            }
            var image = textures.Images[index];
            var format = image.FourCC switch { 9 => "DXT1", 10 => "DXT3", 11 => "DXT5", _ => null };
            var payload = textureData.Select(file => file.FindTexture(info.TriId, index, DldPriority.Main))
                .FirstOrDefault(found => found != null);
            if (format != null && payload != null && image.Width > 0 && image.Height > 0)
            {
                pictures[pattern.Hash] = Scale(
                    DxtDecoder.DecodeToRgba(image.Width, image.Height, format, payload.Data),
                    image.Width, image.Height);
            }
        }
    }

    private static byte[] Scale(byte[] rgba, int width, int height)
    {
        var scaled = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var source = (y * height / Size * width + x * width / Size) * 4;
                var target = (y * Size + x) * 4;
                rgba.AsSpan(source, 3).CopyTo(scaled.AsSpan(target));
                // Alpha is not coverage here.
                scaled[target + 3] = 255;
            }
        }
        return scaled;
    }

    private static MemoryStream Open(byte[] data, Resource resource) =>
        new(data, resource.Offset, resource.Length, writable: false);

    private static uint ReadUInt32(byte[] data, int offset) =>
        offset >= 0 && offset + 4L <= data.Length
            ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset))
            : throw new InvalidDataException("The pattern list is cut off.");

    private static int ReadOffset(byte[] data, int offset) =>
        offset >= 0 && offset + 8L <= data.Length
            ? checked((int)BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(offset)))
            : throw new InvalidDataException("The pattern list is cut off.");

    private static int Align(int value) => checked(value + PageSize - 1) & ~(PageSize - 1);
}
