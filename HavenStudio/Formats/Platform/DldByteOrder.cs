using System;
using System.Buffers.Binary;
using System.IO;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dci;
using HavenStudio.Formats.Dld;

namespace HavenStudio.Formats.Platform;

/// <summary>
/// Changes the byte order of texture data: the content of a .dld file or an unpacked .dlz file. Each texture has a
/// header of 0x20 bytes. The pixels are the same in both games.
/// </summary>
public static class DldByteOrder
{
    private const int HeaderSize = DldTexture.HeaderSize;

    /// <param name="dci">
    /// What the .dci files of the stage say. A game without them needs the number of the image in the header, and no
    /// data that the stage does not use.
    /// </param>
    public static byte[] Swap(byte[] data, Endianness from, DciIndex? dci = null)
    {
        var output = new MemoryStream(data.Length);
        var position = 0;
        while (position + HeaderSize <= data.Length)
        {
            var header = data.AsSpan(position, HeaderSize).ToArray();
            var size = Read(header, 0x10, from);
            var length = (HeaderSize + (long)size + 15) & ~15L;
            if (size < 0 || position + HeaderSize + (long)size > data.Length)
            {
                throw new InvalidDataException($"The texture data at 0x{position:X} is truncated.");
            }
            length = long.Min(length, data.Length - position);

            // The entry with type 0 ends the list.
            var isEnd = header[0] == 0;
            var image = Read(header, 0x18, from);
            if (dci != null && !isEnd)
            {
                image = dci.Find(unchecked((uint)Read(header, 0x08, from)), (DldPriority)header[1])
                    ?.ImageOf(unchecked((uint)image)) ?? image;
            }
            if (image >= 0 || isEnd)
            {
                for (var at = 4; at < HeaderSize; at += 4)
                {
                    header.AsSpan(at, 4).Reverse();
                }
                Write(header, 0x18, image, from == Endianness.Big ? Endianness.Little : Endianness.Big);
                output.Write(header);
                output.Write(data.AsSpan(position + HeaderSize, (int)length - HeaderSize));
            }
            position += (int)length;
            if (isEnd)
            {
                break;
            }
        }
        output.Write(data.AsSpan(position));
        return output.ToArray();
    }

    private static int Read(byte[] data, int offset, Endianness order) => order == Endianness.Big
        ? BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset))
        : BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));

    private static void Write(byte[] data, int offset, int value, Endianness order)
    {
        if (order == Endianness.Big)
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);
        }
    }
}
