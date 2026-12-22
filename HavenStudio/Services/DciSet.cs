using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HavenStudio.Formats.Dci;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services;

/// <summary>
/// The .dci files of a stage. Every file is read once, so that all texture data is edited with the same copies.
/// </summary>
public sealed class DciSet(IWorkspaceCatalog workspace)
{
    private readonly Dictionary<WorkspacePath, (DciFile File, byte[] Saved)> _files = [];
    private readonly Dictionary<WorkspacePath, DciIndex> _indexes = [];

    /// <summary>What the .dci files beside a .dld or .dlz file say. Null when there are none.</summary>
    public DciIndex? For(WorkspacePath container)
    {
        var beside = workspace.Snapshot?.Files
            .Where(file => file.Path.IsSameDirectoryAs(container))
            .ToArray() ?? [];
        var paths = InGameOrder(beside).ToArray();
        if (paths.Length == 0)
        {
            return null;
        }
        if (!_indexes.TryGetValue(paths[0], out var index))
        {
            index = new DciIndex(paths.Select(Read).ToArray());
            _indexes.Add(paths[0], index);
        }
        return index;
    }

    /// <summary>What has to be written for the .dci files that were changed.</summary>
    public IEnumerable<WorkspaceChange> BuildChanges() => _files
        .Select(file => (Path: file.Key, file.Value.Saved, Data: Write(file.Value.File)))
        .Where(file => !file.Data.AsSpan().SequenceEqual(file.Saved))
        .Select(file => new WorkspaceChange(file.Path, file.Data))
        .ToArray();

    /// <summary>The changes were written.</summary>
    public void MarkSaved()
    {
        foreach (var (path, (file, _)) in _files.ToArray())
        {
            _files[path] = (file, Write(file));
        }
    }

    /// <summary>The game reads them in the order of data.cnf.</summary>
    private IEnumerable<WorkspacePath> InGameOrder(IReadOnlyList<WorkspaceFile> folder)
    {
        var files = folder.Where(file => file.Extension.Equals(".dci", StringComparison.OrdinalIgnoreCase)).ToArray();
        var manifest = folder.FirstOrDefault(file =>
            file.Path.FileName.Equals(ModelImporter.ManifestName, StringComparison.OrdinalIgnoreCase));
        var listed = files.Length < 2 || manifest == null
            ? []
            : Encoding.Latin1.GetString(workspace.ReadAllBytes(manifest.Path)).Split('\n').Select(line => line.Trim()).ToList();
        return files
            .OrderBy(file => listed.FindIndex(line => line.Equals(file.Path.FileName, StringComparison.OrdinalIgnoreCase))
                is >= 0 and var place ? place : int.MaxValue)
            .ThenBy(file => file.Path.FileName, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.Path);
    }

    private DciFile Read(WorkspacePath path)
    {
        if (!_files.TryGetValue(path, out var file))
        {
            var data = workspace.ReadAllBytes(path);
            using var stream = new MemoryStream(data, writable: false);
            file = (DciFile.Read(stream, workspace.Endianness), data);
            _files.Add(path, file);
        }
        return file.File;
    }

    private byte[] Write(DciFile file)
    {
        using var output = new MemoryStream();
        file.Save(output, workspace.Endianness);
        return output.ToArray();
    }
}
