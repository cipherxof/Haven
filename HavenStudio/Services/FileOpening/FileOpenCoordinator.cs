using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Services.FileOpening;

public sealed class FileOpenCoordinator
{
    private static readonly ILogger Log = Serilog.Log.ForContext<FileOpenCoordinator>();

    private static readonly IReadOnlyDictionary<string, FileOpenKind> FileKinds =
        new Dictionary<string, FileOpenKind>(StringComparer.OrdinalIgnoreCase)
        {
            [".gcx"] = FileOpenKind.Gcx,
            [".geom"] = FileOpenKind.Geom,
            [".txn"] = FileOpenKind.Txn,
            [".dds"] = FileOpenKind.Dds,
            [".mdn"] = FileOpenKind.Mdn,
            [".lt2"] = FileOpenKind.Lit,
            [".lt3"] = FileOpenKind.Lit,
            [".zon"] = FileOpenKind.Zon,
            [".nv2"] = FileOpenKind.Nv2,
            [".txt"] = FileOpenKind.Text,
            [".cnf"] = FileOpenKind.Text,
            [".nni"] = FileOpenKind.Text
        };

    private readonly IFileOpenActions _actions;

    public FileOpenCoordinator(IFileOpenActions actions)
    {
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
    }

    public async Task<FileOpenResult> OpenAsync(
        WorkspacePath path,
        IWorkspaceCatalog? workspace = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!FileKinds.TryGetValue(path.Extension, out var kind))
        {
            return FileOpenResult.Unsupported(
                $"HavenStudio does not have an editor or viewer for '{path.Extension}'.");
        }

        if (!path.IsArchiveEntry && !File.Exists(path.PhysicalPath))
        {
            var exception = new FileNotFoundException("The selected file was not found.", path.PhysicalPath);
            return FileOpenResult.Failed(exception.Message, exception);
        }

        var used = FindUsed(path, workspace);
        if (used != path && !workspace!.Snapshot!.TryGetFile(used, out _))
        {
            var exception = new FileNotFoundException(
                $"The game uses another {Path.GetFileName(path.PhysicalPath)} for this stage, and there is no {path.FileName} in it.");
            return FileOpenResult.Failed(exception.Message, exception);
        }
        path = used;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _actions.OpenAsync(kind, path, workspace, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return FileOpenResult.Opened();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return FileOpenResult.Cancelled();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to open {FileKind} file {FilePath}", kind, path);
            return FileOpenResult.Failed($"Failed to open '{path.FileName}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// A stage can have a file twice, see <see cref="StageFolders"/>. Changes to the one that the game does not use would
    /// do nothing, so the other one is opened.
    /// </summary>
    public static WorkspacePath FindUsed(WorkspacePath path, IWorkspaceCatalog? workspace)
    {
        if (workspace?.Snapshot is not { } snapshot || snapshot.TryGetFile(path, out _) || !workspace.Contains(path.PhysicalPath))
        {
            return path;
        }
        var file = workspace.GetPhysicalPath(workspace.GetRelativePath(path.PhysicalPath));
        return file == path.PhysicalPath ? path
            : path.IsArchiveEntry ? WorkspacePath.ArchiveEntry(file, path.ArchiveEntryName!)
            : WorkspacePath.Physical(file);
    }
}
