using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HavenStudio.Extensions;

namespace HavenStudio.Formats;

public sealed record ArchiveDirectoryEntry(string Name, long Length);

/// <summary>Lists the files of a QAR or DAR without reading their contents.</summary>
public static class ArchiveDirectory
{
    private const int MinimumDarEntrySize = 5;

    public static bool IsArchive(string extension) =>
        extension.Equals(".qar", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".dar", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns null when the data is not such an archive in this byte order. The stream position is left unchanged.
    /// </summary>
    public static IReadOnlyList<ArchiveDirectoryEntry>? TryRead(Stream stream, string extension, Endianness endianness)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var position = stream.Position;
        try
        {
            using var reader = new EndianBinaryReader(stream, endianness, leaveOpen: true);
            return extension.ToLowerInvariant() switch
            {
                ".qar" => ReadQar(reader),
                ".dar" => ReadDar(reader),
                _ => null
            };
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        finally
        {
            stream.Position = position;
        }
    }

    private static List<ArchiveDirectoryEntry>? ReadQar(EndianBinaryReader reader)
    {
        var stream = reader.BaseStream;
        if (stream.Length < 8)
        {
            return null;
        }

        stream.Position = stream.Length - 4;
        var table = reader.ReadInt32();
        if (table < 0 || table > stream.Length - 8)
        {
            return null;
        }

        stream.Position = table;
        int count = reader.ReadInt16();
        if (count < 0 || table + 4L + count * 8L > stream.Length - 4)
        {
            return null;
        }

        reader.Skip(2);
        var sizes = new int[count];
        long dataSize = 0;
        for (var index = 0; index < count; index++)
        {
            reader.Skip(4);
            sizes[index] = reader.ReadInt32();
            dataSize += sizes[index];
            if (sizes[index] < 0 || dataSize > table)
            {
                return null;
            }
        }

        var entries = new List<ArchiveDirectoryEntry>(count);
        foreach (var size in sizes)
        {
            entries.Add(new ArchiveDirectoryEntry(ReadName(reader), size));
        }
        return entries;
    }

    private static List<ArchiveDirectoryEntry>? ReadDar(EndianBinaryReader reader)
    {
        var stream = reader.BaseStream;
        stream.Position = 0;
        var count = reader.ReadInt32();
        if (count < 0 || count > stream.Length / MinimumDarEntrySize)
        {
            return null;
        }

        var entries = new List<ArchiveDirectoryEntry>(count);
        for (var index = 0; index < count; index++)
        {
            var name = ReadName(reader);
            stream.Position = Align(stream.Position, 4);
            var size = reader.ReadInt32();
            var end = Align(stream.Position, 16) + size + 1;
            if (size < 0 || end > stream.Length)
            {
                return null;
            }
            stream.Position = end;
            entries.Add(new ArchiveDirectoryEntry(name, size));
        }
        return entries;
    }

    private static string ReadName(EndianBinaryReader reader)
    {
        var name = new StringBuilder();
        while (reader.ReadByte() is var value and not 0)
        {
            // Entry names are Latin-1.
            name.Append((char)value);
        }
        return name.ToString();
    }

    private static long Align(long position, int alignment) => (position + alignment - 1) / alignment * alignment;
}
