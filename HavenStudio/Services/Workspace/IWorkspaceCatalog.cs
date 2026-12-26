using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Services;

namespace HavenStudio.Services.Workspace;

public interface IWorkspaceCatalog
{
    string RootPath { get; }
    Endianness Endianness { get; }
    WorkspaceSnapshot? Snapshot { get; }

    /// <summary>The folders with the files of the stage, <see cref="RootPath"/> first. See <see cref="StageFolders"/>.</summary>
    IReadOnlyList<string> Folders => [RootPath];
    bool Contains(string physicalPath) => StageFolders.IsInside(physicalPath, RootPath);
    /// <summary>The path of a file as if all files of the stage were in one folder.</summary>
    string GetRelativePath(string physicalPath) => Path.GetRelativePath(RootPath, physicalPath);
    /// <summary>Where the file with this relative path is. For a new file, where the game looks for it.</summary>
    string GetPhysicalPath(string relativePath) => Path.GetFullPath(relativePath, RootPath);

    Task<WorkspaceSnapshot> ScanAsync(
        CancellationToken cancellationToken = default,
        IProgress<WorkspaceScanProgress>? progress = null);

    Stream OpenRead(WorkspacePath path);
    byte[] ReadAllBytes(WorkspacePath path);
    /// <summary>Reads an archive from the disk again. Its time and length do not always tell that it was changed.</summary>
    void InvalidateArchive(string archivePath)
    {
    }
    void Replace(WorkspacePath path, ReadOnlySpan<byte> data);
    void ReplaceChecked(WorkspacePath path, ReadOnlySpan<byte> data, ReadOnlySpan<byte> expected)
    {
        if (!ReadAllBytes(path).AsSpan().SequenceEqual(expected))
            throw new IOException($"'{path}' changed externally. Save As or reload before overwriting.");
        if (!data.SequenceEqual(expected)) Replace(path, data);
    }
    void Create(WorkspacePath path, ReadOnlySpan<byte> data) =>
        throw new NotSupportedException("This workspace does not support creating navigation files.");
    void Apply(IReadOnlyList<WorkspaceChange> changes) =>
        throw new NotSupportedException("This workspace does not support adding files.");

    /// <summary>The files with edits that are not on the disk yet.</summary>
    IReadOnlyList<WorkspacePath> UnsavedFiles => [];
    /// <summary>The same files with their edits, in the order in which they were made.</summary>
    IReadOnlyList<UnsavedFile> GetEdits() => [];
    /// <summary>
    /// Changes files in memory until <see cref="SaveEdits"/>. Everybody who reads from the workspace sees the edits. A
    /// file that gets back what is on the disk has no edits any more.
    /// </summary>
    void Edit(IReadOnlyList<WorkspaceChange> changes) =>
        throw new NotSupportedException("This workspace does not support changing files in memory.");
    /// <summary>Writes all edits at once.</summary>
    /// <exception cref="IOException">Another program changed one of the files. Nothing was written.</exception>
    void SaveEdits()
    {
    }
    /// <summary>Reads what is on the disk, without edits. Null when the file is not there.</summary>
    byte[]? ReadSaved(WorkspacePath path) =>
        throw new NotSupportedException("This workspace does not support changing files in memory.");
    /// <summary>Reads a file as it was before Haven changed it for the first time. Null when no copy was kept.</summary>
    byte[]? ReadOriginal(string physicalPath) => null;

    Endianness GetArchiveByteOrder(WorkspacePath archivePath) =>
        ArchiveByteOrder.Detect(archivePath.PhysicalPath, Endianness);
    ArchiveDumpService.ExtractSummary ExtractArchive(WorkspacePath archivePath, string outputFolder);
}

/// <summary>New contents for a file, or for an entry of an archive that exists.</summary>
/// <param name="Data">Null deletes the file.</param>
public sealed record WorkspaceChange(WorkspacePath Path, byte[]? Data);
