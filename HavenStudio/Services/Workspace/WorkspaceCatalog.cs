using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Qar;
using HavenStudio.Services;
using Serilog;

namespace HavenStudio.Services.Workspace;

/// <summary>
/// An instance-scoped index and I/O boundary for one opened workspace.
/// </summary>
public sealed class WorkspaceCatalog : IWorkspaceCatalog
{
    private static readonly ILogger Log = Serilog.Log.ForContext<WorkspaceCatalog>();

    private static readonly ConcurrentDictionary<string, object> WriteLocks = new(StringComparer.Ordinal);
    private static object WriteLock(WorkspacePath path) => WriteLocks.GetOrAdd(path.PhysicalPath, _ => new object());

    private readonly StageFiles _files = new();
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, CachedArchive> _archiveCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _snapshotLock = new();
    private WorkspaceSnapshot? _snapshot;
    private readonly Func<OriginalFileStore?>? _originals;

    /// <param name="originals">Keeps the files of a game before their first change. The game can be chosen while a stage is open.</param>
    public WorkspaceCatalog(string rootPath, Endianness endianness, Func<OriginalFileStore?>? originals = null)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("A workspace root is required.", nameof(rootPath));
        }

        RootPath = Path.GetFullPath(rootPath);
        Endianness = endianness;
        _originals = originals;
    }

    public string RootPath { get; }
    public Endianness Endianness { get; }

    public WorkspaceSnapshot? Snapshot
    {
        get
        {
            lock (_snapshotLock)
            {
                return _snapshot;
            }
        }
    }

    public Task<WorkspaceSnapshot> ScanAsync(
        CancellationToken cancellationToken = default,
        IProgress<WorkspaceScanProgress>? progress = null)
    {
        return Task.Run(() => Scan(cancellationToken, progress), cancellationToken);
    }

    public Stream OpenRead(WorkspacePath path)
    {
        EnsureBelongsToWorkspace(path);
        if (!path.IsArchiveEntry)
        {
            return _files.OpenRead(path.PhysicalPath);
        }

        var archive = GetArchive(path.PhysicalPath);
        var entry = archive.Entries.FirstOrDefault(candidate =>
            candidate.Name.Equals(path.ArchiveEntryName, StringComparison.Ordinal));
        if (entry is null)
        {
            throw new FileNotFoundException(
                $"Entry '{path.ArchiveEntryName}' was not found in '{path.PhysicalPath}'.",
                path.ToString());
        }

        return new MemoryStream(entry.Data, writable: false);
    }

    public byte[] ReadAllBytes(WorkspacePath path)
    {
        using var stream = OpenRead(path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    public void Replace(WorkspacePath path, ReadOnlySpan<byte> data)
    {
        lock (WriteLock(path)) ReplaceCore(path, data);
    }

    public void ReplaceChecked(WorkspacePath path, ReadOnlySpan<byte> data, ReadOnlySpan<byte> expected)
    {
        lock (WriteLock(path))
        {
            // Do not trust timestamp/length caching for optimistic concurrency checks.
            InvalidateArchive(path.PhysicalPath);
            if (!ReadAllBytes(path).AsSpan().SequenceEqual(expected))
                throw new IOException($"'{path}' changed externally. Save As or reload before overwriting.");
            if (!data.SequenceEqual(expected)) ReplaceCore(path, data);
        }
    }

    public void Create(WorkspacePath path, ReadOnlySpan<byte> data)
    {
        EnsureBelongsToWorkspace(path);
        if (path.IsArchiveEntry) throw new NotSupportedException("Save As to a new archive entry is not yet supported. Choose a loose workspace file.");
        lock (WriteLock(path))
        {
            Write([(path.PhysicalPath, _files.Encode(path.PhysicalPath, data))], overwrite: false);
            RefreshPhysicalFileInSnapshot(path, data.Length);
        }
    }

    private void ReplaceCore(WorkspacePath path, ReadOnlySpan<byte> data)
    {
        EnsureBelongsToWorkspace(path);
        if (path.IsArchiveEntry && !GetArchive(path.PhysicalPath).Entries.Any(entry => entry.Name == path.ArchiveEntryName))
        {
            throw new FileNotFoundException(
                $"Entry '{path.ArchiveEntryName}' was not found in '{path.PhysicalPath}'.");
        }
        Store([new WorkspaceChange(path, data.ToArray())]);
    }

    /// <summary>
    /// Writes several files at once, adding those that do not exist. Either all of them are changed or none.
    /// </summary>
    public void Apply(IReadOnlyList<WorkspaceChange> changes)
    {
        var physicalPaths = changes.Select(change => change.Path.PhysicalPath)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        ApplyLocked(0);

        void ApplyLocked(int index)
        {
            if (index == physicalPaths.Length)
            {
                Store(changes);
                return;
            }
            // Everybody takes the locks in the same order.
            lock (WriteLocks.GetOrAdd(physicalPaths[index], _ => new object()))
            {
                ApplyLocked(index + 1);
            }
        }
    }

    private void Store(IReadOnlyList<WorkspaceChange> changes)
    {
        var outputs = new List<(string Path, byte[] Data)>();
        foreach (var group in changes.GroupBy(change => change.Path.PhysicalPath, StringComparer.Ordinal))
        {
            foreach (var change in group)
            {
                EnsureBelongsToWorkspace(change.Path);
            }
            var contents = group.Last().Path.IsArchiveEntry
                ? BuildArchive(group.Key, group.ToArray())
                : group.Last().Data;
            outputs.Add((group.Key, _files.Encode(group.Key, contents)));
        }

        Write(outputs, overwrite: true);
        foreach (var group in changes.GroupBy(change => change.Path.PhysicalPath, StringComparer.Ordinal))
        {
            InvalidateArchive(group.Key);
            if (ArchiveDirectory.IsArchive(Path.GetExtension(group.Key)))
            {
                RefreshArchiveInSnapshot(group.Key);
            }
            else
            {
                RefreshPhysicalFileInSnapshot(group.Last().Path, group.Last().Data.LongLength);
            }
        }
    }

    public Endianness GetArchiveByteOrder(WorkspacePath archivePath)
    {
        EnsureBelongsToWorkspace(archivePath);
        using var stream = _files.OpenRead(archivePath.PhysicalPath);
        return ArchiveByteOrder.Detect(stream, archivePath.Extension, Endianness);
    }

    public ArchiveDumpService.ExtractSummary ExtractArchive(WorkspacePath archivePath, string outputFolder)
    {
        EnsureBelongsToWorkspace(archivePath);
        return ArchiveDumpService.ExtractEntries(
            archivePath.FileName,
            GetArchive(archivePath.PhysicalPath).Entries.Select(entry => (entry.Name, entry.Data)),
            outputFolder);
    }

    public void InvalidateArchive(string archivePath)
    {
        var normalized = NormalizePath(archivePath);
        lock (_cacheLock)
        {
            _archiveCache.Remove(normalized);
        }
    }

    private WorkspaceSnapshot Scan(
        CancellationToken cancellationToken,
        IProgress<WorkspaceScanProgress>? progress)
    {
        if (!Directory.Exists(RootPath))
        {
            throw new DirectoryNotFoundException($"Workspace root '{RootPath}' was not found.");
        }

        var directories = new List<string>();
        var files = new List<WorkspaceFile>();
        var discoveredArchives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(RootPath);
        var physicalFilesScanned = 0;
        var archiveEntriesIndexed = 0;

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pendingDirectories.Pop();
            foreach (var entryPath in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Directory.Exists(entryPath))
                {
                    var relativeDirectory = Path.GetRelativePath(RootPath, entryPath);
                    directories.Add(relativeDirectory);
                    pendingDirectories.Push(entryPath);
                    continue;
                }

                if (!File.Exists(entryPath))
                {
                    continue;
                }

                var info = new FileInfo(entryPath);
                var physicalPath = WorkspacePath.Physical(info.FullName);
                var relativePath = Path.GetRelativePath(RootPath, info.FullName);
                files.Add(new WorkspaceFile(physicalPath, relativePath, info.Length));
                physicalFilesScanned++;

                if (physicalPath.Extension is ".qar" or ".dar")
                {
                    discoveredArchives.Add(physicalPath.PhysicalPath);
                    try
                    {
                        var archive = GetArchive(physicalPath.PhysicalPath);
                        foreach (var archiveEntry in archive.Entries)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            files.Add(new WorkspaceFile(
                                WorkspacePath.ArchiveEntry(physicalPath.PhysicalPath, archiveEntry.Name),
                                relativePath,
                                archiveEntry.Data.LongLength));
                            archiveEntriesIndexed++;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Log.Error(ex, "Failed to index archive {ArchivePath}", physicalPath.PhysicalPath);
                    }
                }

                progress?.Report(new WorkspaceScanProgress(
                    physicalFilesScanned,
                    archiveEntriesIndexed,
                    relativePath));
            }
        }

        RemoveUndiscoveredArchives(discoveredArchives);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshot = new WorkspaceSnapshot(RootPath, directories, files);
        lock (_snapshotLock)
        {
            _snapshot = snapshot;
        }

        return snapshot;
    }

    private CachedArchive GetArchive(string archivePath)
    {
        var normalized = NormalizePath(archivePath);
        var info = new FileInfo(normalized);
        if (!info.Exists)
        {
            throw new FileNotFoundException("Archive was not found.", normalized);
        }

        lock (_cacheLock)
        {
            if (_archiveCache.TryGetValue(normalized, out var cached) &&
                cached.LastWriteTimeUtc == info.LastWriteTimeUtc &&
                cached.Length == info.Length)
            {
                return cached;
            }

            var loaded = LoadArchive(normalized, info.LastWriteTimeUtc, info.Length);
            _archiveCache[normalized] = loaded;
            return loaded;
        }
    }

    private CachedArchive LoadArchive(string archivePath, DateTime lastWriteTimeUtc, long length)
    {
        using var stream = _files.OpenRead(archivePath);
        var extension = Path.GetExtension(archivePath).ToLowerInvariant();
        var endianness = ArchiveByteOrder.Detect(stream, extension, Endianness);
        IReadOnlyList<CachedArchiveEntry> entries = extension switch
        {
            ".qar" => QarFile.Read(stream, endianness).Entries
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Filename))
                .Select(entry => new CachedArchiveEntry(entry.Filename!, entry.Data ?? []))
                .ToList(),
            ".dar" => DarFile.Read(stream, endianness).Entries
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Filename))
                .Select(entry => new CachedArchiveEntry(entry.Filename, entry.Bytes ?? []))
                .ToList(),
            _ => throw new NotSupportedException($"Archive type '{extension}' is not supported.")
        };

        return new CachedArchive(lastWriteTimeUtc, length, entries);
    }

    private byte[] BuildArchive(string archivePath, IReadOnlyList<WorkspaceChange> changes)
    {
        using var input = _files.OpenRead(archivePath);
        var extension = Path.GetExtension(archivePath).ToLowerInvariant();
        var endianness = ArchiveByteOrder.Detect(input, extension, Endianness);
        using var output = new MemoryStream();
        switch (extension)
        {
            case ".qar":
                var qar = QarFile.Read(input, endianness);
                foreach (var change in changes)
                {
                    if (qar.Entries.FirstOrDefault(entry => entry.Filename == change.Path.ArchiveEntryName) is { } entry)
                    {
                        entry.Data = change.Data;
                    }
                    else
                    {
                        qar.Add(change.Path.ArchiveEntryName!, change.Data);
                    }
                }
                QarFile.Write(output, qar, endianness);
                break;
            case ".dar":
                var dar = DarFile.Read(input, endianness);
                foreach (var change in changes)
                {
                    if (dar.Entries.FirstOrDefault(entry => entry.Filename == change.Path.ArchiveEntryName) is { } entry)
                    {
                        entry.Bytes = change.Data;
                    }
                    else
                    {
                        dar.Entries.Add(new DarEntry(change.Path.ArchiveEntryName!, change.Data));
                    }
                }
                DarFile.Write(output, dar, endianness);
                break;
            default:
                throw new NotSupportedException($"Archive type '{extension}' is not supported.");
        }
        return output.ToArray();
    }

    /// <summary>Writes everything next to its destination first, so a full disk changes nothing.</summary>
    private void Write(IReadOnlyList<(string Path, byte[] Data)> outputs, bool overwrite)
    {
        var id = Guid.NewGuid().ToString("N");
        var written = new List<string>();
        try
        {
            foreach (var (path, data) in outputs)
            {
                _originals?.Invoke()?.Keep(path);
                using var stream = new FileStream(Temporary(path, "tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            if (outputs is [var single])
            {
                File.Move(Temporary(single.Path, "tmp"), single.Path, overwrite);
                return;
            }
            foreach (var (path, _) in outputs)
            {
                if (File.Exists(path))
                {
                    File.Move(path, Temporary(path, "old"));
                }
                File.Move(Temporary(path, "tmp"), path);
                written.Add(path);
            }
            foreach (var (path, _) in outputs)
            {
                File.Delete(Temporary(path, "old"));
            }
        }
        catch
        {
            written.ForEach(File.Delete);
            foreach (var (path, _) in outputs.Where(output => File.Exists(Temporary(output.Path, "old"))))
            {
                File.Move(Temporary(path, "old"), path);
            }
            throw;
        }
        finally
        {
            foreach (var (path, _) in outputs)
            {
                File.Delete(Temporary(path, "tmp"));
            }
        }

        string Temporary(string path, string kind) =>
            Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{id}.{kind}");
    }

    private void RefreshPhysicalFileInSnapshot(WorkspacePath path, long length)
    {
        lock (_snapshotLock)
        {
            if (_snapshot is null)
            {
                return;
            }

            var found = false;
            var files = _snapshot.Files.Select(file =>
            {
                if (file.Path != path)
                {
                    return file;
                }
                found = true;
                return file with { Length = length };
            }).ToList();
            if (!found)
            {
                files.Add(new WorkspaceFile(
                    path,
                    Path.GetRelativePath(RootPath, path.PhysicalPath),
                    length));
            }
            _snapshot = new WorkspaceSnapshot(RootPath, _snapshot.Directories, files);
        }
    }

    private void RefreshArchiveInSnapshot(string archivePath)
    {
        var normalized = NormalizePath(archivePath);
        lock (_snapshotLock)
        {
            if (_snapshot is null)
            {
                return;
            }

            var archive = GetArchive(normalized);
            var info = new FileInfo(normalized);
            var relativePath = Path.GetRelativePath(RootPath, normalized);
            var files = _snapshot.Files
                .Where(file => !file.Path.IsArchiveEntry ||
                    !file.Path.PhysicalPath.Equals(normalized, StringComparison.OrdinalIgnoreCase))
                .Select(file =>
                    !file.Path.IsArchiveEntry && file.Path.PhysicalPath.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                        ? file with { Length = info.Length }
                        : file)
                .ToList();

            files.AddRange(archive.Entries.Select(entry => new WorkspaceFile(
                WorkspacePath.ArchiveEntry(normalized, entry.Name),
                relativePath,
                entry.Data.LongLength)));
            _snapshot = new WorkspaceSnapshot(RootPath, _snapshot.Directories, files);
        }
    }

    private void RemoveUndiscoveredArchives(HashSet<string> discoveredArchives)
    {
        lock (_cacheLock)
        {
            foreach (var cachedPath in _archiveCache.Keys
                         .Where(path => !discoveredArchives.Contains(path))
                         .ToList())
            {
                _archiveCache.Remove(cachedPath);
            }
        }
    }

    private void EnsureBelongsToWorkspace(WorkspacePath path)
    {
        var relative = Path.GetRelativePath(RootPath, path.PhysicalPath);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Path '{path.PhysicalPath}' is outside workspace '{RootPath}'.",
                nameof(path));
        }
    }

    private static string NormalizePath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private sealed record CachedArchive(
        DateTime LastWriteTimeUtc,
        long Length,
        IReadOnlyList<CachedArchiveEntry> Entries);

    private sealed record CachedArchiveEntry(string Name, byte[] Data);
}
