using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace HavenStudio.Formats.Dlt;

/// <summary>
/// The list o/dl/.p of MGO2. The game takes a file from o/dl/p only when this list names it, even when there is a copy.
/// </summary>
/// <remarks>
/// The layout follows savemgo (tools/stage/formats/dlt2.py). The header has a digest, two numbers and the names of
/// packages. Its length is not stored, so the entries start where they fill the rest of the file. Every entry has a
/// name, the number of its folder and a kind. Files also have a version, a size and a digest, which are not needed here.
/// </remarks>
public static class UpdateList
{
    private const int MinimumHeader = 0x1C;
    private const int MaximumHeader = 0x100;
    private const int FileDetails = 2 + 6 + 16;
    private const int NoFolder = 0xFFFF;
    private const byte FolderKind = 1;

    /// <returns>The paths of the files relative to o/dl/p, such as stage/n002a/data.cnf.</returns>
    public static IReadOnlySet<string> Read(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("DLT2"u8))
        {
            throw new InvalidDataException("The list of updated files does not start with DLT2.");
        }
        for (var start = MinimumHeader; start < Math.Min(data.Length, MaximumHeader); start++)
        {
            if (TryReadEntries(data, start) is { } entries)
            {
                return entries.Where(entry => !entry.IsFolder).Select(entry => entry.Path)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }
        throw new InvalidDataException("The list of updated files has no entries that can be read.");
    }

    private static List<(string Path, bool IsFolder)>? TryReadEntries(ReadOnlySpan<byte> data, int position)
    {
        var entries = new List<(string Path, bool IsFolder)>();
        while (position < data.Length)
        {
            var length = data[position..].IndexOf((byte)0);
            var details = position + length + 1;
            if (length <= 0 || details + 3 > data.Length)
            {
                return null;
            }
            var name = Encoding.Latin1.GetString(data.Slice(position, length));
            var folder = BinaryPrimitives.ReadUInt16BigEndian(data[details..]);
            var isFolder = data[details + 2] == FolderKind;
            if (folder != NoFolder && (folder >= entries.Count || !entries[folder].IsFolder))
            {
                return null;
            }
            entries.Add((folder == NoFolder ? name : $"{entries[folder].Path}/{name}", isFolder));
            position = details + 3 + (isFolder ? 0 : FileDetails);
        }
        return position == data.Length && entries.Count > 0 ? entries : null;
    }
}
