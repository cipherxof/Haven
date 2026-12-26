using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Services;

/// <summary>
/// Copies of work that is not saved, which stay behind when Haven ends without saving or discarding it. Every running
/// Haven has a folder of its own and keeps a lock on it, so the work of another one that still runs is not offered.
/// The methods must not run at the same time.
/// </summary>
public sealed class RecoveryStore : IDisposable
{
    private const string ContentsName = "work.json";
    private const string LockName = "lock";

    private static readonly ILogger _log = Log.ForContext<RecoveryStore>();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _folder;
    private KeptWork? _current;

    public RecoveryStore(string folder)
    {
        _folder = folder;
    }

    /// <summary>Replaces the copies of this Haven. Nothing is written when the work is the same as last time.</summary>
    public void Keep(string stage, UnsavedWork work)
    {
        if (work.IsEmpty)
        {
            Clear();
            return;
        }
        var files = work.Files.Select(file => (Kept: KeptFile.Describe(file), file.Data)).ToArray();
        var script = work.Script is { } text
            ? new KeptScript(text.Path.PhysicalPath, text.Path.ArchiveEntryName, text.Script, text.Resources, text.IsConflict)
            : null;
        if (_current is { } last && last.Contents.Stage == stage && last.Contents.Script == script &&
            last.Contents.Files.SequenceEqual(files.Select(file => file.Kept)))
        {
            return;
        }
        var contents = new Contents(stage, DateTimeOffset.Now, files.Select(file => file.Kept).ToArray(), script);
        if (_current != null && _current.Contents.Stage != stage)
        {
            Clear();
        }

        var (folder, claim) = _current is { } current ? (current.Folder, current.Claim) : CreateFolder(stage);
        try
        {
            foreach (var (kept, data) in files)
            {
                if (kept.Copy != null && Path.Combine(folder, kept.Copy) is var path && !File.Exists(path))
                {
                    WriteWhole(path, data);
                }
            }
            // The list is written last, so it never names a copy that is not complete.
            WriteWhole(Path.Combine(folder, ContentsName), JsonSerializer.SerializeToUtf8Bytes(contents, JsonOptions));
        }
        catch
        {
            if (_current == null)
            {
                Delete(folder, claim);
            }
            throw;
        }
        _current = new KeptWork(folder, claim, contents);

        var names = contents.Files.Select(file => file.Copy).Append(ContentsName).Append(LockName).ToHashSet();
        foreach (var path in Directory.GetFiles(folder).Where(path => !names.Contains(Path.GetFileName(path))))
        {
            File.Delete(path);
        }
    }

    /// <summary>Deletes the copies of this Haven, because the work is saved or not wanted.</summary>
    public void Clear()
    {
        if (_current is { } current)
        {
            _current = null;
            Delete(current.Folder, current.Claim);
        }
    }

    /// <summary>
    /// The latest work on a stage that no running Haven has. It has to be given to <see cref="Continue"/> or
    /// <see cref="Delete(RecoveredWork)"/>, or disposed to find it again next time.
    /// </summary>
    public RecoveredWork? Find(string stage)
    {
        var parent = GetStageFolder(stage);
        if (!Directory.Exists(parent))
        {
            return null;
        }
        // The names start with the time.
        foreach (var folder in Directory.GetDirectories(parent).OrderDescending(StringComparer.Ordinal))
        {
            if (Claim(folder) is not { } claim)
            {
                continue;
            }
            if (!File.Exists(Path.Combine(folder, ContentsName)))
            {
                // Haven ended before the first copies were complete.
                Delete(folder, claim);
                continue;
            }
            try
            {
                return Read(folder, claim);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                                                  or InvalidDataException or ArgumentException)
            {
                claim.Dispose();
                _log.Error(exception, "The unsaved work in {Folder} cannot be read", folder);
            }
        }
        return null;
    }

    /// <summary>Goes on with recovered work as that of this Haven, so another crash does not lose it.</summary>
    public void Continue(RecoveredWork work)
    {
        Clear();
        _current = work.Kept;
    }

    public void Delete(RecoveredWork work) => Delete(work.Kept.Folder, work.Kept.Claim);

    /// <summary>Leaves the copies where they are.</summary>
    public void Dispose()
    {
        _current?.Claim.Dispose();
        _current = null;
    }

    private string GetStageFolder(string stage)
    {
        var name = OperatingSystem.IsWindows() ? stage.ToUpperInvariant() : stage;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8];
        return Path.Combine(_folder, $"{Path.GetFileName(stage)}-{hash}");
    }

    private (string Folder, FileStream Claim) CreateFolder(string stage)
    {
        var folder = Path.Combine(GetStageFolder(stage), $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(folder);
        return (folder, Claim(folder) ?? throw new IOException($"{folder} is in use."));
    }

    /// <summary>Null when a running Haven has the folder. The system ends a claim together with its program.</summary>
    private static FileStream? Claim(string folder)
    {
        try
        {
            return new FileStream(Path.Combine(folder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            _log.Debug(exception, "{Folder} is in use", folder);
            return null;
        }
    }

    private static RecoveredWork Read(string folder, FileStream claim)
    {
        var contents = JsonSerializer.Deserialize<Contents>(File.ReadAllBytes(Path.Combine(folder, ContentsName)));
        if (contents is not { Stage: not null, Files: not null })
        {
            throw new InvalidDataException("The list of the files is not complete.");
        }
        var files = contents.Files.Select(file =>
        {
            var data = file.Copy == null ? null : File.ReadAllBytes(Path.Combine(folder, file.Copy));
            var read = new UnsavedFile(
                ToPath(file.Path, file.Entry), data, file.Saved == null ? null : Convert.FromHexString(file.Saved));
            return KeptFile.Describe(read) == file ? read : throw new InvalidDataException($"{file.Copy} is damaged.");
        }).ToArray();
        var script = contents.Script is { } text
            ? new UnsavedScript(ToPath(text.Path, text.Entry), text.Script, text.Resources, text.IsConflict)
            : null;
        return new RecoveredWork(new KeptWork(folder, claim, contents), new UnsavedWork(files, script), contents.Time);

        static WorkspacePath ToPath(string path, string? entry) =>
            entry == null ? WorkspacePath.Physical(path) : WorkspacePath.ArchiveEntry(path, entry);
    }

    private static void Delete(string folder, FileStream claim)
    {
        using (claim)
        {
            // Without the list, a folder that cannot be deleted now is not offered later.
            File.Delete(Path.Combine(folder, ContentsName));
        }
        Directory.Delete(folder, recursive: true);
        var parent = Path.GetDirectoryName(folder)!;
        if (!Directory.EnumerateFileSystemEntries(parent).Any())
        {
            Directory.Delete(parent);
        }
    }

    /// <summary>A program that ends in between leaves the old file or the new one, and nothing in between.</summary>
    private static void WriteWhole(string path, ReadOnlySpan<byte> data)
    {
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(data);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <param name="Claim">The open lock of the folder.</param>
    internal sealed record KeptWork(string Folder, FileStream Claim, Contents Contents);

    internal sealed record Contents(
        string Stage, DateTimeOffset Time, IReadOnlyList<KeptFile> Files, KeptScript? Script);

    internal sealed record KeptScript(string Path, string? Entry, string Script, string Resources, bool IsConflict);

    /// <param name="Copy">The name of the copy, which starts with its hash. Null for a deleted file.</param>
    internal sealed record KeptFile(string Path, string? Entry, string? Copy, string? Saved)
    {
        public static KeptFile Describe(UnsavedFile file) => new(
            file.Path.PhysicalPath,
            file.Path.ArchiveEntryName,
            file.Data == null
                ? null
                : $"{Convert.ToHexStringLower(SHA256.HashData(file.Data))[..32]}-{MakeFileName(file.Path.FileName)}",
            file.SavedHash == null ? null : Convert.ToHexStringLower(file.SavedHash));

        /// <summary>Archives can have names that no folder can.</summary>
        private static string MakeFileName(string name) =>
            string.Join('_', name.Split(System.IO.Path.GetInvalidFileNameChars()));
    }
}

/// <summary>Work that an earlier Haven left behind.</summary>
public sealed class RecoveredWork : IDisposable
{
    internal RecoveredWork(RecoveryStore.KeptWork kept, UnsavedWork work, DateTimeOffset time)
    {
        Kept = kept;
        Work = work;
        Time = time;
    }

    internal RecoveryStore.KeptWork Kept { get; }
    public UnsavedWork Work { get; }
    /// <summary>When the last change was kept.</summary>
    public DateTimeOffset Time { get; }
    public string Folder => Kept.Folder;
    public string StageName => Path.GetFileName(Kept.Contents.Stage);

    public IReadOnlyList<string> FileNames => Work.Files.Select(file => file.Path)
        .Append(Work.Script?.Path)
        .OfType<WorkspacePath>()
        .Select(path => path.FileName)
        .Distinct()
        .ToArray();

    /// <summary>Whether all of it is on the disk, because Haven ended right after saving it.</summary>
    public bool IsSaved(IWorkspaceCatalog stage) => Work.Script == null &&
        Work.Files.All(file => stage.Contains(file.Path.PhysicalPath) && AreEqual(stage.ReadSaved(file.Path), file.Data));

    /// <summary>The files that are not what the work was based on any more. With any of them, it cannot be restored.</summary>
    public IReadOnlyList<string> FindChanged(IWorkspaceCatalog stage) => Work.Files
        .Where(file => !IsInReplacedArchive(file) && !IsCurrent(stage, file))
        .Select(file => file.Path.FileName)
        .Distinct()
        .ToArray();

    public void Dispose() => Kept.Claim.Dispose();

    private bool IsCurrent(IWorkspaceCatalog stage, UnsavedFile file)
    {
        if (!stage.Contains(file.Path.PhysicalPath))
        {
            return false;
        }
        var saved = Hash(stage.ReadSaved(file.Path));
        // Haven can end while it saves, and then some files are new already.
        return AreEqual(saved, file.SavedHash) || AreEqual(saved, Hash(file.Data));
    }

    /// <summary>The change was made to an entry of a new archive, so what the archive on the disk has does not matter.</summary>
    private bool IsInReplacedArchive(UnsavedFile file) =>
        file.Path.IsArchiveEntry && Work.Files.Any(other => other.Path == WorkspacePath.Physical(file.Path.PhysicalPath));

    private static byte[]? Hash(byte[]? data) => data == null ? null : SHA256.HashData(data);

    private static bool AreEqual(byte[]? left, byte[]? right) =>
        left == null || right == null ? left == right : left.AsSpan().SequenceEqual(right);
}
