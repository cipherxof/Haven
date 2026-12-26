using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Slot;
using HavenStudio.Formats.Txn;
using HavenStudio.Services;

namespace HavenStudio.Formats.Octocamo;

/// <summary>Reads the pictures of the muscle suit patterns from the pattern list of the game.</summary>
public static class OctocamoPatternFile
{
    public const string FileName = "slot_oct_list_online.slot";

    /// <summary>The width and height of a picture. The pictures of the game are scaled to it.</summary>
    public const int Size = 128;

    private const int PatternType = 0x26;

    /// <summary>The pictures as RGBA, by pattern.</summary>
    /// <exception cref="InvalidDataException">The file is not a list of patterns.</exception>
    public static IReadOnlyDictionary<uint, byte[]> Read(byte[] data)
    {
        var file = SlotFile.Read(data);
        var pictures = new Dictionary<uint, byte[]>();
        foreach (var page in file.Pages.Where(page => page.Resources.Any(resource => resource.Type == PatternType)))
        {
            ReadPictures(data, file, page.Resources, pictures);
        }
        return pictures;
    }

    private static void ReadPictures(
        byte[] data, SlotFile file, IReadOnlyList<SlotResource> resources, Dictionary<uint, byte[]> pictures)
    {
        var textureData = resources.Where(resource => resource.Type == SlotFile.TextureDataType).Select(resource =>
        {
            using var stream = file.Open(resource);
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
            if (resources.FirstOrDefault(r => r.Type == SlotFile.TextureListType && r.Hash == listHash) is not { } list)
            {
                continue;
            }
            using var stream = file.Open(list);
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
            var payload = textureData.Select(container => container.FindTexture(info.TriId, index, DldPriority.Main))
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

    private static uint ReadUInt32(byte[] data, int offset) =>
        offset >= 0 && offset + 4L <= data.Length
            ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset))
            : throw new InvalidDataException("The pattern list is cut off.");
}
