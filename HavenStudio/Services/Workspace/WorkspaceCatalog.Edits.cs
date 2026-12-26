using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace HavenStudio.Services.Workspace;

/// <summary>Files that were changed in memory. Everybody who reads from the workspace gets them already.</summary>
public sealed partial class WorkspaceCatalog
{
    private readonly object _editLock = new();
    private ImmutableDictionary<WorkspacePath, FileEdit> _edits = ImmutableDictionary<WorkspacePath, FileEdit>.Empty;
    private int _lastRevision;

    /// <param name="Data">Null when the file is deleted.</param>
    /// <param name="Saved">The hash of what is on the disk. Null when there is no such file.</param>
    private sealed record FileEdit(byte[]? Data, byte[]? Saved, int Revision)
    {
        /// <summary>The contents of a new archive.</summary>
        public CachedArchive? Archive { get; set; }
    }

    public IReadOnlyList<WorkspacePath> UnsavedFiles =>
        _edits.OrderBy(edit => edit.Value.Revision).Select(edit => edit.Key).ToArray();

    public IReadOnlyList<UnsavedFile> GetEdits() => _edits
        .OrderBy(edit => edit.Value.Revision)
        .Select(edit => new UnsavedFile(edit.Key, edit.Value.Data, edit.Value.Saved))
        .ToArray();

    public void Edit(IReadOnlyList<WorkspaceChange> changes)
    {
        lock (_editLock)
        {
            var edits = _edits;
            foreach (var (path, data) in changes)
            {
                EnsureBelongsToWorkspace(path);
                if (!path.IsArchiveEntry)
                {
                    // The new contents of an archive are complete.
                    edits = edits.RemoveRange(edits.Keys.Where(key => key.IsArchiveEntry && key.PhysicalPath == path.PhysicalPath));
                }
                var saved = edits.TryGetValue(path, out var known) ? known.Saved : Hash(ReadSaved(path, edits));
                edits = AreEqual(Hash(data), saved)
                    ? edits.Remove(path)
                    : edits.SetItem(path, new FileEdit(data, saved, ++_lastRevision));
            }
            _edits = edits;
        }
        RefreshInSnapshot(changes.Select(change => change.Path.PhysicalPath));
    }

    public void SaveEdits()
    {
        var edits = _edits;
        var physicalPaths = edits.Keys.Select(path => path.PhysicalPath).Distinct(StringComparer.Ordinal).ToArray();
        RunLocked(physicalPaths, () =>
        {
            foreach (var (path, edit) in edits)
            {
                // Entries of a new archive are not on the disk yet.
                if (path.IsArchiveEntry && edits.ContainsKey(WorkspacePath.Physical(path.PhysicalPath)))
                {
                    continue;
                }
                InvalidateArchive(path.PhysicalPath);
                if (!AreEqual(Hash(ReadSaved(path, ImmutableDictionary<WorkspacePath, FileEdit>.Empty)), edit.Saved))
                {
                    throw new IOException(
                        $"{path.FileName} was changed by another program since it was opened here. Nothing was saved. Undo the edits of this file, or open the stage again.");
                }
            }
            Write(physicalPaths.Select(path => (path, ReadEdited(path) is { } data ? _files.Encode(path, data) : null)).ToArray(), overwrite: true);
        });
        ForgetEdits(physicalPaths, edits);

        byte[]? ReadEdited(string path)
        {
            var physical = edits.GetValueOrDefault(WorkspacePath.Physical(path));
            if (physical is { Data: null })
            {
                return null;
            }
            var entries = GetEntryEdits(path, edits);
            return entries.Count > 0 ? BuildArchive(path, entries) : physical!.Data;
        }
    }

    public byte[]? ReadSaved(WorkspacePath path)
    {
        EnsureBelongsToWorkspace(path);
        if (path.IsArchiveEntry && !File.Exists(path.PhysicalPath))
        {
            return null;
        }
        InvalidateArchive(path.PhysicalPath);
        return ReadSaved(path, ImmutableDictionary<WorkspacePath, FileEdit>.Empty);
    }

    public byte[]? ReadOriginal(string physicalPath)
    {
        EnsureBelongsToWorkspace(WorkspacePath.Physical(physicalPath));
        return _originals?.Invoke()?.Read(physicalPath) is { } data ? _files.Decode(physicalPath, data) : null;
    }

    /// <summary>The files on the disk are new now.</summary>
    /// <param name="written">The edits that were written. Later ones are kept. Null forgets all of them.</param>
    private void ForgetEdits(IEnumerable<string> physicalPaths, ImmutableDictionary<WorkspacePath, FileEdit>? written = null)
    {
        var paths = physicalPaths.ToHashSet(StringComparer.Ordinal);
        lock (_editLock)
        {
            foreach (var (path, edit) in _edits.Where(edit => paths.Contains(edit.Key.PhysicalPath)))
            {
                if (written == null || ReferenceEquals(written.GetValueOrDefault(path), edit))
                {
                    _edits = _edits.Remove(path);
                }
                else if (written.TryGetValue(path, out var before))
                {
                    _edits = _edits.SetItem(path, edit with { Saved = Hash(before.Data) });
                }
            }
        }
        foreach (var path in paths)
        {
            InvalidateArchive(path);
        }
        RefreshInSnapshot(paths);
    }

    private IReadOnlyList<WorkspaceChange> GetEntryEdits(
        string archivePath, ImmutableDictionary<WorkspacePath, FileEdit>? edits = null) => (edits ?? _edits)
        .Where(edit => edit.Key.IsArchiveEntry && edit.Key.PhysicalPath == archivePath)
        .OrderBy(edit => edit.Value.Revision)
        .Select(edit => new WorkspaceChange(edit.Key, edit.Value.Data))
        .ToArray();

    private Stream OpenPhysical(string path)
    {
        var entries = GetEntryEdits(path);
        return entries.Count > 0
            ? new MemoryStream(BuildArchive(path, entries), writable: false)
            : OpenWithoutEntryEdits(path);
    }

    private Stream OpenWithoutEntryEdits(string path) => _edits.TryGetValue(WorkspacePath.Physical(path), out var edit)
        ? new MemoryStream(edit.Data ?? throw CreateDeleted(path), writable: false)
        : _files.OpenRead(path);

    private CachedArchive GetArchive(string archivePath)
    {
        archivePath = NormalizePath(archivePath);
        var edits = _edits;
        var archive = GetArchiveWithoutEntryEdits(archivePath, edits);
        var changes = GetEntryEdits(archivePath, edits);
        if (changes.Count == 0)
        {
            return archive;
        }
        var entries = archive.Entries.ToList();
        foreach (var (path, data) in changes)
        {
            var index = entries.FindIndex(entry => entry.Name == path.ArchiveEntryName);
            if (data == null)
            {
                entries.RemoveAt(index);
            }
            else if (index >= 0)
            {
                entries[index] = new CachedArchiveEntry(path.ArchiveEntryName!, data);
            }
            else
            {
                entries.Add(new CachedArchiveEntry(path.ArchiveEntryName!, data));
            }
        }
        return archive with { Entries = entries };
    }

    private CachedArchive GetArchiveWithoutEntryEdits(string archivePath, ImmutableDictionary<WorkspacePath, FileEdit> edits)
    {
        if (!edits.TryGetValue(WorkspacePath.Physical(archivePath), out var edit))
        {
            return GetSavedArchive(archivePath);
        }
        using var stream = new MemoryStream(edit.Data ?? throw CreateDeleted(archivePath), writable: false);
        return edit.Archive ??= ReadArchive(archivePath, stream, default, stream.Length);
    }

    /// <summary>What a file was before its edits. Null when it did not exist.</summary>
    private byte[]? ReadSaved(WorkspacePath path, ImmutableDictionary<WorkspacePath, FileEdit> edits)
    {
        if (path.IsArchiveEntry)
        {
            return GetArchiveWithoutEntryEdits(path.PhysicalPath, edits).Entries
                .FirstOrDefault(entry => entry.Name == path.ArchiveEntryName)?.Data;
        }
        if (!File.Exists(path.PhysicalPath))
        {
            return null;
        }
        using var stream = _files.OpenRead(path.PhysicalPath);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private IEnumerable<WorkspaceFile> Describe(string physicalPath)
    {
        var path = WorkspacePath.Physical(physicalPath);
        var edits = _edits;
        var edit = edits.GetValueOrDefault(path);
        if (edit is { Data: null } || edit == null && !File.Exists(physicalPath))
        {
            return [];
        }
        var relativePath = GetRelativePath(physicalPath);
        var length = edit?.Data?.LongLength ?? new FileInfo(physicalPath).Length;
        var file = new WorkspaceFile(path, relativePath, length, edit?.Revision ?? 0);
        return !file.IsArchiveContainer
            ? [file]
            : GetArchive(physicalPath).Entries
                .Select(entry => (Path: WorkspacePath.ArchiveEntry(physicalPath, entry.Name), entry.Data.LongLength))
                .Select(entry => new WorkspaceFile(
                    entry.Path, relativePath, entry.LongLength, (edits.GetValueOrDefault(entry.Path) ?? edit)?.Revision ?? 0))
                .Prepend(file);
    }

    private static FileNotFoundException CreateDeleted(string path) => new($"{Path.GetFileName(path)} was deleted.", path);

    private static byte[]? Hash(byte[]? data) => data == null ? null : SHA256.HashData(data);

    private static bool AreEqual(byte[]? left, byte[]? right) =>
        left == null || right == null ? left == right : left.AsSpan().SequenceEqual(right);
}
