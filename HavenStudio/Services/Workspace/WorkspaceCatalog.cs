using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Qar;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using Serilog;

namespace HavenStudio.Services.Workspace;

/// <summary>
/// An instance-scoped index and I/O boundary for one opened workspace.
/// </summary>
public sealed partial class WorkspaceCatalog : IWorkspaceCatalog
{
    private static readonly ILogger Log = Serilog.Log.ForContext<WorkspaceCatalog>();

    private static readonly ConcurrentDictionary<string, object> WriteLocks = new(StringComparer.Ordinal);
    private static object WriteLock(WorkspacePath path) => WriteLocks.GetOrAdd(path.PhysicalPath, _ => new object());

    private readonly StageFiles _files = new();
    private readonly StageFolders _folders;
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

        _folders = StageFolders.Find(rootPath);
        Endianness = endianness;
        _originals = originals;
    }

    public string RootPath => _folders.Root;
    public IReadOnlyList<string> Folders => _folders.All;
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

    public bool Contains(string physicalPath) => _folders.Contains(physicalPath);

    public string GetRelativePath(string physicalPath) => _folders.GetRelativePath(physicalPath);

    public string GetPhysicalPath(string relativePath)
    {
        var edits = _edits;
        return _folders.GetCopies(relativePath).FirstOrDefault(copy =>
                   Path.Exists(copy) || edits.GetValueOrDefault(WorkspacePath.Physical(copy)) is { Data: not null })
               ?? Snapshot?.Files.FirstOrDefault(file => !file.IsArchiveEntry &&
                   file.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase))?.Path.PhysicalPath
               ?? _folders.GetNewPath(relativePath);
    }

    public Stream OpenRead(WorkspacePath path)
    {
        EnsureBelongsToWorkspace(path);
        if (!path.IsArchiveEntry)
        {
            return OpenPhysical(path.PhysicalPath);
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
            RefreshInSnapshot([path.PhysicalPath]);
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
    public void Apply(IReadOnlyList<WorkspaceChange> changes) =>
        RunLocked(changes.Select(change => change.Path.PhysicalPath), () => Store(changes));

    private static void RunLocked(IEnumerable<string> paths, Action run)
    {
        var physicalPaths = paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        RunNext(0);

        void RunNext(int index)
        {
            if (index == physicalPaths.Length)
            {
                run();
                return;
            }
            // Everybody takes the locks in the same order.
            lock (WriteLocks.GetOrAdd(physicalPaths[index], _ => new object()))
            {
                RunNext(index + 1);
            }
        }
    }

    private void Store(IReadOnlyList<WorkspaceChange> changes)
    {
        var outputs = new List<(string Path, byte[]? Data)>();
        foreach (var group in changes.GroupBy(change => change.Path.PhysicalPath, StringComparer.Ordinal))
        {
            foreach (var change in group)
            {
                EnsureBelongsToWorkspace(change.Path);
            }
            // An archive is written as a whole, so edits of its other entries are saved with it.
            var contents = group.Last().Path.IsArchiveEntry
                ? BuildArchive(group.Key, [.. GetEntryEdits(group.Key), .. group])
                : group.Last().Data;
            outputs.Add((group.Key, contents == null ? null : _files.Encode(group.Key, contents)));
        }

        Write(outputs, overwrite: true);
        ForgetEdits(outputs.Select(output => output.Path));
    }

    public Endianness GetArchiveByteOrder(WorkspacePath archivePath)
    {
        EnsureBelongsToWorkspace(archivePath);
        using var stream = OpenWithoutEntryEdits(archivePath.PhysicalPath);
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
        var looseFiles = new List<WorkspaceFile>();
        var pendingDirectories = new Stack<string>(_folders.All.Where(Directory.Exists).Reverse());

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pendingDirectories.Pop();
            foreach (var entryPath in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relativePath = _folders.GetRelativePath(entryPath);
                if (Directory.Exists(entryPath))
                {
                    directories.Add(relativePath);
                    pendingDirectories.Push(entryPath);
                    continue;
                }

                // An updated file hides the one of the release.
                if (File.Exists(entryPath) && _folders.GetCopies(relativePath).FirstOrDefault(File.Exists) == entryPath)
                {
                    looseFiles.Add(new WorkspaceFile(
                        WorkspacePath.Physical(entryPath), relativePath, new FileInfo(entryPath).Length));
                }
            }
        }

        var files = new List<WorkspaceFile>();
        var discoveredArchives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var physicalFilesScanned = 0;
        var archiveEntriesIndexed = 0;
        foreach (var file in InGameOrder(looseFiles))
        {
            cancellationToken.ThrowIfCancellationRequested();
            files.Add(file);
            physicalFilesScanned++;

            if (file.IsArchiveContainer)
            {
                discoveredArchives.Add(file.Path.PhysicalPath);
                try
                {
                    var archive = GetArchive(file.Path.PhysicalPath);
                    foreach (var archiveEntry in archive.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        files.Add(new WorkspaceFile(
                            WorkspacePath.ArchiveEntry(file.Path.PhysicalPath, archiveEntry.Name),
                            file.RelativePath,
                            archiveEntry.Data.LongLength));
                        archiveEntriesIndexed++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Error(ex, "Failed to index archive {ArchivePath}", file.Path.PhysicalPath);
                }
            }

            progress?.Report(new WorkspaceScanProgress(
                physicalFilesScanned,
                archiveEntriesIndexed,
                file.RelativePath));
        }

        RemoveUndiscoveredArchives(discoveredArchives);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshot = new WorkspaceSnapshot(RootPath, directories, files);
        lock (_snapshotLock)
        {
            _snapshot = snapshot;
        }

        RefreshInSnapshot(_edits.Keys.Select(path => path.PhysicalPath));
        return Snapshot!;
    }

    /// <summary>
    /// Puts the files in the order of data.cnf. Archives of updates come first there, and the game uses the first file
    /// of a name. Files that the game does not load, such as copies that somebody left in the folder, come last.
    /// </summary>
    private IEnumerable<WorkspaceFile> InGameOrder(IReadOnlyList<WorkspaceFile> files)
    {
        if (files.FirstOrDefault(file =>
                file.RelativePath.Equals(ModelImporter.ManifestName, StringComparison.OrdinalIgnoreCase)) is not { } manifest)
        {
            return files;
        }
        var places = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in Encoding.Latin1.GetString(ReadAllBytes(manifest.Path)).Split('\n'))
            {
                // Lines can have a mark or a folder in front of the name.
                places.TryAdd(line[(line.LastIndexOfAny(['@', '?', '/', '\\']) + 1)..].Trim(), places.Count);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to read {ManifestPath}, so the order of the files is not known", manifest.Path);
        }
        return files.OrderBy(file => places.GetValueOrDefault(file.RelativePath, int.MaxValue));
    }

    private CachedArchive GetSavedArchive(string archivePath)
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
        return ReadArchive(archivePath, stream, lastWriteTimeUtc, length);
    }

    private CachedArchive ReadArchive(string archivePath, Stream stream, DateTime lastWriteTimeUtc, long length)
    {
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
        using var input = OpenWithoutEntryEdits(archivePath);
        var extension = Path.GetExtension(archivePath).ToLowerInvariant();
        var endianness = ArchiveByteOrder.Detect(input, extension, Endianness);
        using var output = new MemoryStream();
        switch (extension)
        {
            case ".qar":
                var qar = QarFile.Read(input, endianness);
                foreach (var change in changes)
                {
                    var entry = qar.Entries.FirstOrDefault(entry => entry.Filename == change.Path.ArchiveEntryName);
                    if (change.Data == null)
                    {
                        qar.Entries.Remove(entry!);
                    }
                    else if (entry != null)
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
                    var entry = dar.Entries.FirstOrDefault(entry => entry.Filename == change.Path.ArchiveEntryName);
                    if (change.Data == null)
                    {
                        dar.Entries.Remove(entry!);
                    }
                    else if (entry != null)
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
    private void Write(IReadOnlyList<(string Path, byte[]? Data)> outputs, bool overwrite)
    {
        var id = Guid.NewGuid().ToString("N");
        var written = new List<string>();
        try
        {
            foreach (var (path, data) in outputs)
            {
                _originals?.Invoke()?.Keep(path);
                if (data == null)
                {
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var stream = new FileStream(Temporary(path, "tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            if (outputs is [{ Data: not null } single])
            {
                File.Move(Temporary(single.Path, "tmp"), single.Path, overwrite);
                return;
            }
            foreach (var (path, data) in outputs)
            {
                if (File.Exists(path))
                {
                    File.Move(path, Temporary(path, "old"));
                }
                if (data != null)
                {
                    File.Move(Temporary(path, "tmp"), path);
                    written.Add(path);
                }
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

    private void RefreshInSnapshot(IEnumerable<string> physicalPaths)
    {
        lock (_snapshotLock)
        {
            if (_snapshot is null)
            {
                return;
            }

            var files = _snapshot.Files.ToList();
            foreach (var relativePath in physicalPaths.Select(_folders.GetRelativePath).Distinct(StringComparer.Ordinal))
            {
                // The first file of a kind is the one that the stage uses, so files keep their place.
                var copies = _folders.GetCopies(relativePath);
                var index = files.FindIndex(IsPartOf);
                files.RemoveAll(IsPartOf);
                files.InsertRange(
                    index < 0 ? files.Count : index,
                    copies.Select(copy => Describe(copy).ToArray()).FirstOrDefault(found => found.Length > 0) ?? []);

                bool IsPartOf(WorkspaceFile file) =>
                    copies.Contains(file.Path.PhysicalPath, StringComparer.OrdinalIgnoreCase);
            }
            _snapshot = new WorkspaceSnapshot(RootPath, _snapshot.Directories.Concat(files.SelectMany(GetFolders)), files);
        }
    }

    private static IEnumerable<string> GetFolders(WorkspaceFile file)
    {
        for (var folder = Path.GetDirectoryName(file.RelativePath); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            yield return folder;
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
        if (!Contains(path.PhysicalPath))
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
