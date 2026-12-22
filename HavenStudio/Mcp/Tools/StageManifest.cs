using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Mcp.Tools;

/// <summary>Keeps data.cnf up to date. The game only loads loose files that are listed there.</summary>
internal static class StageManifest
{
    /// <returns>The new data.cnf, or null when it stays as it is.</returns>
    public static WorkspaceChange? Change(
        OpenStage stage, IEnumerable<WorkspacePath> added, IEnumerable<WorkspacePath> removed, List<string> warnings)
    {
        var files = stage.Files.Snapshot!;
        if (files.Files.FirstOrDefault(file => !file.IsArchiveEntry &&
                file.Name.Equals(ModelImporter.ManifestName, StringComparison.OrdinalIgnoreCase)) is not { } manifest)
        {
            return null;
        }
        var before = Encoding.Latin1.GetString(stage.Files.ReadAllBytes(manifest.Path));
        var text = before;
        foreach (var path in removed.Where(path => !path.IsArchiveEntry))
        {
            text = ModelImporter.RemoveFromManifest(text, path.FileName);
        }
        foreach (var path in added.Where(path => !path.IsArchiveEntry && path != manifest.Path))
        {
            if (ModelImporter.RemoveFromManifest(text, path.FileName) != text)
            {
                continue;
            }
            // Files of the same kind are loaded at the same time.
            var siblings = files.WithExtension(path.Extension).Where(file => file.Path.IsSameDirectoryAs(path)).Select(file => file.Name);
            if (ModelImporter.AddToManifest(text, siblings, path.FileName) is { } longer)
            {
                text = longer;
            }
            else
            {
                warnings.Add($"{path.FileName} is not listed in {manifest.Name}, because the stage has no other {path.Extension} file there. The game may not load it until you add a line for it.");
            }
        }
        return text == before ? null : new WorkspaceChange(manifest.Path, Encoding.Latin1.GetBytes(text));
    }
}
