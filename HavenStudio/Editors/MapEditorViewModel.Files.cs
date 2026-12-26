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
    private const string OtherStage = "Another stage was opened in the meantime.";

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
            throw new InvalidOperationException(OtherStage);
        }
        _history.Execute(description, () => ApplyFiles(files, changes), () => ApplyFiles(files, before));
    }

    /// <summary>Changes files and adds what needs them, such as an object with a new model, as one undo step.</summary>
    /// <param name="files">Can be empty.</param>
    /// <param name="add">Runs when the files are there. When it adds nothing, the files are taken back.</param>
    public async Task AddWithFilesAsync(
        string description,
        IReadOnlyList<WorkspaceChange> files,
        Func<Task> add,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(add);
        await PrepareForFilesAsync(cancellationToken);
        using var group = _history.BeginGroup(description);
        await AddFilesAsync(description, files, cancellationToken);
        var steps = group.Entries.Count;
        await add();
        if (files.Count == 0 || group.Entries.Count != steps)
        {
            group.Complete();
        }
    }

    /// <summary>
    /// Finishes what would clear the undo history. It has to run before a group of edits that calls
    /// <see cref="AddFilesAsync"/>, because the group would lose its first steps.
    /// </summary>
    public async Task PrepareForFilesAsync(CancellationToken cancellationToken = default)
    {
        await _gcxEditor.ApplyTextAsync(cancellationToken);
        await WaitUntilLoadedAsync();
        await _gcxEditor.LoadChangedSceneAsync();
    }

    /// <summary>Changes files inside a group of edits, and waits until the next edit can use them.</summary>
    /// <param name="files">Can be empty.</param>
    public async Task AddFilesAsync(
        string description, IReadOnlyList<WorkspaceChange> files, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            return;
        }
        var stage = Files;
        await EditFilesAsync(description, files, cancellationToken);
        await WaitUntilLoadedAsync();
        if (!ReferenceEquals(stage, Files))
        {
            throw new InvalidOperationException(OtherStage);
        }
    }

    /// <summary>Waits for the models that an edit loads in the background.</summary>
    public async Task WaitUntilLoadedAsync()
    {
        while (_gcxEditor.IsBusy)
        {
            await Task.Delay(5);
        }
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
