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
        var other = preferred == Endianness.Big ? Endianness.Little : Endianness.Big;
        return ArchiveDirectory.TryRead(stream, extension, preferred) == null &&
               ArchiveDirectory.TryRead(stream, extension, other) != null
            ? other
            : preferred;
    }
}
