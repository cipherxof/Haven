using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.MapChanges;

/// <summary>Opens what the open stage is compared with.</summary>
internal static class OriginalStage
{
    /// <summary>
    /// The stage as it was before Haven changed it for the first time. It has the same files as the open one, with the
    /// kept originals in memory. It is never saved.
    /// </summary>
    public static async Task<IWorkspaceCatalog> OpenAsync(
        IWorkspaceCatalog stage, OriginalFileStore originals, CancellationToken cancellationToken)
    {
        var before = new WorkspaceCatalog(stage.RootPath, stage.Endianness, () => originals);
        await before.ScanAsync(cancellationToken);
        await Task.Run(() => PutBack(before, originals), cancellationToken);
        return before;
    }

    /// <summary>Another copy of the stage.</summary>
    /// <exception cref="InvalidDataException">The folder has no files of a stage.</exception>
    public static async Task<IWorkspaceCatalog> OpenAsync(
        string folder, IWorkspaceCatalog stage, CancellationToken cancellationToken)
    {
        var before = new WorkspaceCatalog(folder, stage.Endianness);
        var files = await before.ScanAsync(cancellationToken);
        return files.WithExtension(".gcx").Concat(files.WithExtension(".geom")).Any()
            ? before
            : throw new InvalidDataException($"{folder} has no script and no GEOM, so it is not the folder of a stage.");
    }

    private static void PutBack(WorkspaceCatalog stage, OriginalFileStore originals)
    {
        var manifest = FindManifest(stage);
        var listedNow = manifest == null ? [] : ReadManifest(stage, manifest);
        var kept = stage.Folders.SelectMany(originals.GetChangedFiles).Distinct(StringComparer.Ordinal).ToArray();
        stage.Edit(kept
            .Select(path => new WorkspaceChange(WorkspacePath.Physical(path), stage.ReadOriginal(path)))
            .ToArray());

        // A file that Haven added has no original, or only one of a later change. The old list of files does not name it.
        if (manifest == null || !kept.Contains(manifest.PhysicalPath, StringComparer.Ordinal))
        {
            return;
        }
        var added = listedNow
            .Except(ReadManifest(stage, manifest), StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        stage.Edit(stage.Snapshot!.Files
            .Where(file => !file.IsArchiveEntry && added.Contains(file.RelativePath))
            .Select(file => new WorkspaceChange(file.Path, null))
            .ToArray());
    }

    private static WorkspacePath? FindManifest(WorkspaceCatalog stage) => stage.Snapshot!.Files
        .FirstOrDefault(file => !file.IsArchiveEntry &&
            file.RelativePath.Equals(ModelImporter.ManifestName, StringComparison.OrdinalIgnoreCase))?.Path;

    private static string[] ReadManifest(WorkspaceCatalog stage, WorkspacePath manifest) =>
        StageExporter.Lines(stage.ReadAllBytes(manifest)).Select(StageExporter.FileOf).OfType<string>().ToArray();
}
