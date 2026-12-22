using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.Navigation;

public abstract class NavigationDocumentSession<T> where T : class
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private byte[] _current;
    private byte[] _saved;
    private T _document;
    private long _revision;

    protected NavigationDocumentSession(IWorkspaceCatalog workspace, WorkspacePath path, byte[] bytes, T document)
    {
        Workspace = workspace; Path = path;
        _current = _saved = (byte[])bytes.Clone();
        _document = document;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public IWorkspaceCatalog Workspace { get; private set; }
    public WorkspacePath Path { get; private set; }
    public T Document { get { lock (_sync) return _document; } }
    public long Revision { get { lock (_sync) return _revision; } }
    public bool IsDirty { get { lock (_sync) return !_current.AsSpan().SequenceEqual(_saved); } }
    public event Action? Changed;
    public byte[] Snapshot() { lock (_sync) return (byte[])_current.Clone(); }
    protected abstract T Parse(byte[] bytes);

    protected void Commit(string description, byte[] bytes, EditHistory history)
    {
        T parsed = Parse(bytes); // prepare everything before adding history or changing the session
        byte[] before;
        T beforeDocument;
        lock (_sync) { before = _current; beforeDocument = _document; }
        if (before.AsSpan().SequenceEqual(bytes)) return;
        void Apply(byte[] state, T document)
        {
            lock (_sync) { _current = state; _document = document; _revision++; }
            Changed?.Invoke();
        }
        history.Execute(description, () => Apply(bytes, parsed), () => Apply(before, beforeDocument), Id);
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await _saveLock.WaitAsync(cancellationToken);
        try
        {
            byte[] snapshot, expected;
            lock (_sync) { snapshot = (byte[])_current.Clone(); expected = (byte[])_saved.Clone(); }
            _ = Parse(snapshot);
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Workspace.ReplaceChecked(Path, snapshot, expected);
            }, cancellationToken);
            // Newer edits are compared to the saved snapshot, never marked clean by revision alone.
            lock (_sync) _saved = snapshot;
            Changed?.Invoke();
        }
        finally { _saveLock.Release(); }
    }

    public IWorkspaceCatalog WorkspaceForDestination(WorkspacePath destination)
    {
        if (destination.IsArchiveEntry) return Workspace;
        string relative = System.IO.Path.GetRelativePath(Workspace.RootPath, destination.PhysicalPath);
        if (!System.IO.Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)) return Workspace;
        return new WorkspaceCatalog(System.IO.Path.GetDirectoryName(destination.PhysicalPath)!, Workspace.Endianness);
    }

    public async Task SaveAsAsync(WorkspacePath destination, CancellationToken cancellationToken = default)
    {
        if (destination == Path) { await SaveAsync(cancellationToken); return; }
        if (destination.Extension != Path.Extension)
            throw new InvalidDataException("Save As must retain the navigation format extension.");
        await _saveLock.WaitAsync(cancellationToken);
        try
        {
            byte[] snapshot = Snapshot();
            _ = Parse(snapshot);
            var destinationWorkspace = WorkspaceForDestination(destination);
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                destinationWorkspace.Create(destination, snapshot);
            }, cancellationToken);
            lock (_sync) { Path = destination; Workspace = destinationWorkspace; _saved = snapshot; }
            Changed?.Invoke();
        }
        finally { _saveLock.Release(); }
    }
}
