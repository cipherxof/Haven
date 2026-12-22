using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace HavenStudio.Services.Workspace;

/// <summary>Keeps a copy of every game file before its first change, so a stage can be put back as it was.</summary>
public sealed class OriginalFileStore
{
    /// <summary>The folders with game files, and where the copies of each go.</summary>
    private readonly IReadOnlyList<(string Root, string Copies)> _places;

    /// <param name="root">
    /// The game folder. Files outside it are not kept, except for the other halves of the stages in it.
    /// </param>
    /// <param name="backupFolder">Where the copies of all games go.</param>
    public OriginalFileStore(string root, string backupFolder)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _places = new[] { root, StageFolders.FindOtherHalf(root) }
            .OfType<string>()
            .Select(place => (place, Path.Combine(
                backupFolder,
                $"{Path.GetFileName(place)}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(place)))[..8]}")))
            .ToArray();
    }

    /// <summary>Whether the originals of files at this path are kept when they change.</summary>
    public bool Covers(string path) => GetCopyPath(path) != null;

    public void Keep(string path)
    {
        if (GetCopyPath(path) is not { } copy || File.Exists(copy) || !File.Exists(path))
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        // A copy that was cut off by a full disk must not count as the original.
        var temporary = copy + ".tmp";
        try
        {
            File.Copy(path, temporary, overwrite: true);
            File.Move(temporary, copy);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Reads the kept original of a file, or returns null.</summary>
    public byte[]? Read(string path) =>
        GetCopyPath(path) is { } copy && File.Exists(copy) ? File.ReadAllBytes(copy) : null;

    /// <summary>The files below a folder that have a kept original.</summary>
    public IReadOnlyList<string> GetChangedFiles(string folder)
    {
        return GetCopyPath(folder) is { } copies && Directory.Exists(copies)
            ? Directory.EnumerateFiles(copies, "*", SearchOption.AllDirectories)
                .Where(copy => !copy.EndsWith(".tmp", StringComparison.Ordinal))
                .Select(copy => Path.GetFullPath(Path.GetRelativePath(copies, copy), Path.GetFullPath(folder)))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [];
    }

    /// <summary>Puts the kept originals of a folder back.</summary>
    public void Restore(string folder)
    {
        foreach (var path in GetChangedFiles(folder))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(GetCopyPath(path)!, path, overwrite: true);
        }
    }

    private string? GetCopyPath(string path)
    {
        path = Path.GetFullPath(path);
        return _places
            .Where(place => StageFolders.IsInside(path, place.Root))
            .Select(place => Path.GetFullPath(Path.GetRelativePath(place.Root, path), place.Copies))
            .FirstOrDefault();
    }
}
