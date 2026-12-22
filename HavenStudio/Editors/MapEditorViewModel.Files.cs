using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors;

/// <summary>Files of the stage that no editor has open, such as models and textures.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>The files of the open stage.</summary>
    public IWorkspaceCatalog? Files { get; set; }

    /// <summary>Raised when files of the stage were changed, added or deleted here.</summary>
    public event Action? FilesChanged;

    /// <summary>
    /// Whether the user is dragging something in the viewport. An edit from elsewhere would cancel that.
    /// </summary>
    public bool IsManipulating =>
        _history.IsCoalescing || _manipulationController.IsPointerPressed || _boxStart != null;

    /// <summary>Changes files as one undoable edit. They are written when the map is saved.</summary>
    public async Task EditFilesAsync(
        string description, IReadOnlyList<WorkspaceChange> changes, CancellationToken cancellationToken = default)
    {
        var files = Files ?? throw new InvalidOperationException("No stage is open.");
        var before = await Task.Run(() => changes
            .Select(change => change with
            {
                Data = files.Snapshot!.TryGetFile(change.Path, out _) ? files.ReadAllBytes(change.Path) : null
            })
            .Reverse()
            .ToArray(), cancellationToken);
        if (!ReferenceEquals(files, Files))
        {
            throw new InvalidOperationException("Another stage was opened in the meantime.");
        }
        _history.Execute(description, () => ApplyFiles(files, changes), () => ApplyFiles(files, before));
    }

    /// <summary>Edits navigation with the undo history of the map.</summary>
    public void EditNavigation(Action<EditHistory> edit) => edit(_history);

    /// <summary>Clears the undo history, because its steps belong to documents that were read again.</summary>
    public void ForgetEdits() => _history.Clear();

    private void ApplyFiles(IWorkspaceCatalog files, IReadOnlyList<WorkspaceChange> changes)
    {
        files.Edit(changes);
        _gcxEditor.SetWorkspace(files, files.Snapshot!);
        FilesChanged?.Invoke();
        _ = _gcxEditor.RefreshModelsAsync();
    }
}
