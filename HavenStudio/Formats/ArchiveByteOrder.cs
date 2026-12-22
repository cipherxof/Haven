using System;
using System.IO;
using HavenStudio.Extensions;

namespace HavenStudio.Formats;

/// <summary>
/// Finds the byte order of a QAR or DAR table. It can differ from the files inside: the Arcade stages
/// hold little-endian files in archives whose own tables are still big-endian.
/// </summary>
public static class ArchiveByteOrder
{
    private const int MinimumDarEntrySize = 5;

    public static Endianness Detect(string archivePath, Endianness preferred)
    {
        using var stream = File.OpenRead(archivePath);
        return Detect(stream, Path.GetExtension(archivePath), preferred);
    }

    /// <summary>
    /// Returns <paramref name="preferred"/> unless the table only makes sense in the other order.
    /// The stream position is left unchanged.
    /// </summary>
    public static Endianness Detect(Stream stream, string extension, Endianness preferred)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Func<EndianBinaryReader, bool>? isReadable = extension.ToLowerInvariant() switch
        {
            ".qar" => IsReadableQar,
            ".dar" => IsReadableDar,
            _ => null
        };
        if (isReadable == null)
        {
            return preferred;
        }

        var other = preferred == Endianness.Big ? Endianness.Little : Endianness.Big;
        return !Matches(stream, preferred, isReadable) && Matches(stream, other, isReadable) ? other : preferred;
    }

    private static bool Matches(Stream stream, Endianness endianness, Func<EndianBinaryReader, bool> isReadable)
    {
        var position = stream.Position;
        try
        {
            using var reader = new EndianBinaryReader(stream, endianness, leaveOpen: true);
            return isReadable(reader);
        }
        catch (EndOfStreamException)
        {
            return false;
        }
        finally
        {
            stream.Position = position;
        }
    }

    private static bool IsReadableQar(EndianBinaryReader reader)
    {
        var stream = reader.BaseStream;
        if (stream.Length < 8)
        {
            return false;
        }

        stream.Position = stream.Length - 4;
        var table = reader.ReadInt32();
        if (table < 0 || table > stream.Length - 8)
        {
            return false;
        }

        stream.Position = table;
        int count = reader.ReadInt16();
        if (count < 0 || table + 4L + count * 8L > stream.Length - 4)
        {
            return false;
        }

        reader.Skip(2);
        long dataSize = 0;
        for (var index = 0; index < count; index++)
        {
            reader.Skip(4);
            var size = reader.ReadInt32();
            dataSize += size;
            if (size < 0 || dataSize > table)
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsReadableDar(EndianBinaryReader reader)
    {
        var stream = reader.BaseStream;
        stream.Position = 0;
        var count = reader.ReadInt32();
        if (count < 0 || count > stream.Length / MinimumDarEntrySize)
        {
            return false;
        }

        for (var index = 0; index < count; index++)
        {
            while (reader.ReadByte() != 0)
            {
            }
            stream.Position = Align(stream.Position, 4);
            var size = reader.ReadInt32();
            var end = Align(stream.Position, 16) + size + 1;
            if (size < 0 || end > stream.Length)
            {
                return false;
            }
            stream.Position = end;
        }
        return true;
    }

    private static long Align(long position, int alignment) => (position + alignment - 1) / alignment * alignment;
}
