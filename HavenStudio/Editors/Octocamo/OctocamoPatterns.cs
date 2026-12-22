using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using HavenStudio.Formats.Octocamo;
using HavenStudio.Services.Game;

namespace HavenStudio.Editors;

/// <summary>The pictures of the patterns of the game.</summary>
public sealed class OctocamoPatterns(IReadOnlyDictionary<uint, byte[]> pictures)
{
    private readonly Dictionary<uint, IImage> _images = [];

    /// <summary>
    /// Where the list of patterns is in the game folder. Updates of the game add a longer one next to the one of the
    /// first release.
    /// </summary>
    public static string? FindFile(GameIndex? index) => index?.Files
        .Where(file => Path.GetFileName(file.Path)
            .Equals(OctocamoPatternFile.FileName, StringComparison.OrdinalIgnoreCase))
        .MaxBy(file => file.Length) is { } list
        ? Path.Combine(index.Root, list.Path)
        : null;

    public IEnumerable<uint> Hashes => pictures.Keys;
    public byte[]? GetPixels(uint pattern) => pictures.GetValueOrDefault(pattern);

    public IImage? GetImage(uint pattern)
    {
        if (_images.TryGetValue(pattern, out var existing))
        {
            return existing;
        }
        if (GetPixels(pattern) is not { } pixels)
        {
            return null;
        }
        const int size = OctocamoPatternFile.Size;
        var bitmap = new WriteableBitmap(
            new PixelSize(size, size), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
        using (var frame = bitmap.Lock())
        {
            for (var row = 0; row < size; row++)
            {
                Marshal.Copy(pixels, row * size * 4, IntPtr.Add(frame.Address, row * frame.RowBytes), size * 4);
            }
        }
        return _images[pattern] = bitmap;
    }
}
