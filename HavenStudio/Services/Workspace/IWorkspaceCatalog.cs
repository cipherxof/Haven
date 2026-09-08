using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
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
    ArchiveDumpService.ExtractSummary ExtractArchive(WorkspacePath archivePath, string outputFolder);
}
