using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Services.FileExplorer;

/// <summary>Collision that was edited in Blender.</summary>
public sealed partial class FileExplorerOperations
{
    private const int ShownWarnings = 5;

    private bool _isImportingCollision;

    public Task ImportGeomGltfPositionsAsync(FileNode fileNode) =>
        ImportGeomGltfAsync(fileNode.WorkspacePath, CollisionImportKind.Positions);

    public Task ImportGeomGltfTopologyAsync(FileNode fileNode) =>
        ImportGeomGltfAsync(fileNode.WorkspacePath, CollisionImportKind.Mesh);

    public Task BuildGeomFromGltfAsync(FileNode fileNode) =>
        ImportGeomGltfAsync(fileNode.WorkspacePath, CollisionImportKind.Everything);

    /// <summary>Imports the last glTF file into the open GEOM again, in the same way as before.</summary>
    public async Task ReimportGeomGltfAsync()
    {
        if (_viewModel.Reimport.Source is not { } source || _viewModel.CollisionEditor.GeomWorkspacePath is not { } path)
        {
            return;
        }
        if (File.Exists(source.File))
        {
            await ImportGeomGltfAsync(path, source.Kind, source.File);
        }
        else if (await MessageDialog.ConfirmAsync(
                     _owner,
                     $"{Path.GetFileName(source.File)} was not found",
                     $"The last import came from {source.File}. Choose the file again if it is somewhere else now.",
                     "Choose file…",
                     MessageType.Warning))
        {
            await ImportGeomGltfAsync(path, source.Kind);
        }
    }

    /// <param name="gltf">Null asks for the file.</param>
    private Task ImportGeomGltfAsync(WorkspacePath path, CollisionImportKind kind, string? gltf = null)
    {
        var (title, question) = kind switch
        {
            CollisionImportKind.Positions => ("Import GEOM glTF Positions", "Import Position-Only GEOM glTF"),
            CollisionImportKind.Mesh => ("Import GEOM glTF Mesh", "Import Edited GEOM glTF Mesh"),
            _ => ("Build GEOM from glTF", "Select Blender glTF With All Collision and Markers of the Stage")
        };
        return ExecuteAsync(title, async () =>
        {
            // The shortcut can be pressed again before an import is done.
            if (_isImportingCollision)
            {
                return;
            }
            _isImportingCollision = true;
            try
            {
                if ((gltf ?? await PickGltfAsync(question)) is { } file)
                {
                    await ImportGeomGltfAsync(path, kind, file, title, isRepeated: gltf != null);
                }
            }
            finally
            {
                _isImportingCollision = false;
            }
        });
    }

    private async Task ImportGeomGltfAsync(
        WorkspacePath path, CollisionImportKind kind, string gltf, string title, bool isRepeated)
    {
        var workspace = RequireWorkspace();
        if (_viewModel.MapEditor.HasUnsavedNavigation && !await MessageDialog.ConfirmAsync(
                _owner,
                "The navigation is not saved yet",
                "It is read again after an import, so your edits of the navigation would be lost. Save the map first to keep them.",
                "Import anyway",
                MessageType.Warning))
        {
            return;
        }
        var source = CollisionSource.Of(gltf, kind);
        var before = ReadGeom(workspace, path);
        var import = await Task.Run(
            () => GltfCollisionImport.Prepare(workspace, path, before, gltf, kind), _cancellationToken);
        _cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(workspace, _viewModel.Workspace))
        {
            return;
        }
        if (!ReadGeom(workspace, path).AsSpan().SequenceEqual(before))
        {
            throw new IOException($"{path.FileName} was edited during the import. Nothing was changed. Import the file again.");
        }
        workspace.Apply(import.Changes);
        var view = _viewModel.SceneHost.View;
        await _viewModel.LoadGeomFromWorkspacePathAsync(path);
        _viewModel.Reimport.Remember(path, source);
        if (isRepeated && view != null)
        {
            // Opening collision shows all of it, but here the user wants to see what is different now.
            _viewModel.SceneHost.GoTo(view);
        }

        Log.Information(
            "[GEOM] Imported '{SourcePath}' into '{TargetPath}' as {Kind}: {Text} {Notice} {WarningCount} warnings.",
            gltf,
            path,
            kind,
            import.Text,
            import.Notice,
            import.Warnings.Count);
        // Somebody who goes back and forth between Blender and Haven does not want to close a dialog every time.
        if (isRepeated && import.Warnings.Count == 0)
        {
            _viewModel.MapEditor.ReportAddObjectStatus(
                string.Join(' ', new[] { $"{Path.GetFileName(gltf)}:", import.Text, import.Notice }.Where(text => text != null)));
            return;
        }
        var warnings = import.Warnings.Count == 0
            ? null
            : $"Warnings:\n{string.Join("\n", import.Warnings.Take(ShownWarnings))}";
        MessageDialog.Info(
            title, string.Join("\n\n", new[] { import.Text, import.Notice, warnings }.Where(text => text != null)));
    }

    /// <summary>The GEOM with its edits. Those that are not saved yet would be lost otherwise.</summary>
    private byte[] ReadGeom(IWorkspaceCatalog workspace, WorkspacePath path)
    {
        var editor = _viewModel.CollisionEditor;
        return editor.IsDirty && editor.GeomWorkspacePath == path ? editor.CopyDocument() : workspace.ReadAllBytes(path);
    }

    private async Task<string?> PickGltfAsync(string title)
    {
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("glTF 2.0") { Patterns = ["*.gltf"] }
            ]
        });
        return _cancellationToken.IsCancellationRequested ? null : files.FirstOrDefault()?.Path.LocalPath;
    }
}
