using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Serilog;

namespace HavenStudio.Services.Workspace;

/// <summary>
/// Reads and writes the files of a stage folder. Files of the PSN releases are encrypted with a key made of the
/// stage's name. They are decrypted when read and stay encrypted when written.
/// </summary>
public sealed class StageFiles
{
    private static readonly ILogger Log = Serilog.Log.ForContext<StageFiles>();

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
        var samples = folders.Select(ReadSamples).FirstOrDefault(found => found.Count > 0) ?? [];
        return KeyCandidates(directory, folders.SelectMany(files => files)).FirstOrDefault(key =>
            samples.Any(sample => _crypto.TryDecrypt(sample, key) != null));
    }

    /// <summary>Reads the smallest files of a folder.</summary>
    /// <exception cref="IOException">The folder has files, but none of them can be read.</exception>
    private static List<byte[]> ReadSamples(FileInfo[] files)
    {
        var samples = new List<byte[]>();
        Exception? error = null;
        foreach (var file in files.Where(file => file.Length > 0).OrderBy(file => file.Length))
        {
            try
            {
                samples.Add(File.ReadAllBytes(file.FullName));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A file that is opened alone can lie between files of other programs, such as sockets in /tmp.
                Log.Debug(exception, "Skipped {Path} in the search for a key", file.FullName);
                error = exception;
            }
            if (samples.Count == SampleCount)
            {
                break;
            }
        }
        // Without a sample, an encrypted stage would look like one that is not and lose its encryption.
        return samples.Count > 0 || error == null
            ? samples
            : throw new IOException($"No file in {files[0].DirectoryName} can be read: {error.Message}", error);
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
