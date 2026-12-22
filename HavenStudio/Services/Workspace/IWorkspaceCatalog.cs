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

    Task<WorkspaceSnapshot> ScanAsync(
        CancellationToken cancellationToken = default,
        IProgress<WorkspaceScanProgress>? progress = null);

    Stream OpenRead(WorkspacePath path);
    byte[] ReadAllBytes(WorkspacePath path);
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
    Endianness GetArchiveByteOrder(WorkspacePath archivePath) =>
        ArchiveByteOrder.Detect(archivePath.PhysicalPath, Endianness);
    ArchiveDumpService.ExtractSummary ExtractArchive(WorkspacePath archivePath, string outputFolder);
}

/// <summary>New contents for a file, or for an entry of an archive that exists.</summary>
public sealed record WorkspaceChange(WorkspacePath Path, byte[] Data);
