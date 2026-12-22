using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HavenStudio.Services.Workspace;

/// <summary>
/// Reads and writes the files of a stage folder. Files of the PSN releases are encrypted with a key made of the
/// stage's name. They are decrypted when read and stay encrypted when written.
/// </summary>
public sealed class StageFiles
{
    private const int SampleCount = 3;
    private const string StageFolderName = "stage";
    private const string GeometryExtension = ".geom";

    private readonly CryptoService _crypto = new();
    private readonly ConcurrentDictionary<string, string?> _keys = new(StringComparer.Ordinal);

    public Stream OpenRead(string path)
    {
        if (GetKey(path) is { } key && ReadDecrypted(path, key) is { } data)
        {
            return new MemoryStream(data, writable: false);
        }
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    /// <summary>Turns bytes that were stored at this path into file contents.</summary>
    public byte[] Decode(string path, byte[] data) =>
        GetKey(path) is { } key ? _crypto.TryDecrypt(data, key) ?? data : data;

    /// <summary>Turns file contents into the bytes to store at this path.</summary>
    public byte[] Encode(string path, ReadOnlySpan<byte> data)
    {
        // A decrypted file that somebody left between encrypted ones stays as it is.
        return GetKey(path) is { } key && (!File.Exists(path) || ReadDecrypted(path, key) != null)
            ? _crypto.Encrypt(data, key)
            : data.ToArray();
    }

    private byte[]? ReadDecrypted(string path, string key) => _crypto.TryDecrypt(File.ReadAllBytes(path), key);

    /// <summary>The key of the folder's encrypted files, or null when a sample of them is not encrypted.</summary>
    private string? GetKey(string path) =>
        _keys.GetOrAdd(Path.GetDirectoryName(Path.GetFullPath(path))!, FindKey);

    private string? FindKey(string directory)
    {
        // The other folder of the stage helps when this one has no files yet, or no GEOM that is named after the stage.
        var folders = StageFolders.Find(directory).All.Prepend(directory).Distinct()
            .Where(Directory.Exists)
            .Select(folder => new DirectoryInfo(folder).GetFiles())
            .ToArray();
        var samples = folders
            .Select(files => files.Where(file => file.Length > 0).OrderBy(file => file.Length).Take(SampleCount).ToArray())
            .FirstOrDefault(files => files.Length > 0)?
            .Select(file => File.ReadAllBytes(file.FullName))
            .ToArray() ?? [];
        return KeyCandidates(directory, folders.SelectMany(files => files)).FirstOrDefault(key =>
            samples.Any(sample => _crypto.TryDecrypt(sample, key) != null));
    }

    private static IEnumerable<string> KeyCandidates(string directory, IEnumerable<FileInfo> files)
    {
        var parts = directory.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var names = new List<string>();
        var stage = Array.FindLastIndex(parts, part => part.Equals(StageFolderName, StringComparison.OrdinalIgnoreCase));
        if (stage >= 0 && stage + 1 < parts.Length)
        {
            names.Add(parts[stage + 1]);
        }
        // A stage copied out of the game keeps the key of its own name.
        names.AddRange(parts.Reverse().Take(2));
        // The folder may have been renamed. The collision is named after the stage too.
        names.AddRange(files
            .Where(file => file.Extension.Equals(GeometryExtension, StringComparison.OrdinalIgnoreCase))
            .Select(file => Path.GetFileNameWithoutExtension(file.Name)));
        return names.Distinct().Select(name => $"{StageFolderName}/{name}");
    }
}
