using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Formats.Gcx;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.GcxEditing;

public sealed class GcxDocumentSession
{
    private IWorkspaceCatalog? _workspace;
    private long _loadGeneration;

    public Gcx? Document { get; private set; }
    public WorkspacePath? CurrentPath { get; private set; }
    public bool IsDirty { get; private set; }
    /// <summary>The hash of the file's contents when it was read or saved here last.</summary>
    public byte[]? SavedHash { get; private set; }
    public bool HasDocument => Document != null && CurrentPath != null;
    /// <summary>Changes with every load and edit, so other views of the document know when to refresh.</summary>
    public int Revision { get; private set; }

    public void SetWorkspace(IWorkspaceCatalog workspace)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
    }

    public async Task<bool> LoadAsync(WorkspacePath? path, CancellationToken cancellationToken = default)
    {
        var generation = Interlocked.Increment(ref _loadGeneration);
        Document = null;
        CurrentPath = null;
        IsDirty = false;
        Revision++;

        if (path == null || (!path.IsArchiveEntry && !IsInWorkspace(path) && !File.Exists(path.PhysicalPath)))
        {
            return false;
        }

        var (document, hash) = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = OpenRead(path);
            var hash = SHA256.HashData(stream);
            stream.Position = 0;
            var loaded = GcxFile.Read(stream);
            cancellationToken.ThrowIfCancellationRequested();
            return (loaded, hash);
        }, cancellationToken);

        if (generation != Volatile.Read(ref _loadGeneration) || cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        Document = document;
        CurrentPath = path;
        SavedHash = hash;
        IsDirty = false;
        Revision++;
        return true;
    }

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        var document = Document;
        var path = CurrentPath;
        if (document == null || path == null)
        {
            return false;
        }

        var hash = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var data = ToBytes(document);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsInWorkspace(path))
            {
                _workspace!.Replace(path, data);
                return SHA256.HashData(data);
            }

            if (path.IsArchiveEntry)
            {
                throw new InvalidOperationException("Archived GCX files require an open workspace.");
            }

            File.WriteAllBytes(path.PhysicalPath, new StageFiles().Encode(path.PhysicalPath, data));
            return SHA256.HashData(data);
        }, cancellationToken);

        if (ReferenceEquals(Document, document) && Equals(CurrentPath, path))
        {
            SavedHash = hash;
            IsDirty = false;
        }

        return true;
    }

    public void MarkDirty()
    {
        if (Document != null)
        {
            IsDirty = true;
            Revision++;
        }
    }

    /// <summary>The document as a GCX file, or null when none is open.</summary>
    public byte[]? ToBytes() => Document == null ? null : ToBytes(Document);

    /// <summary>Replaces the whole document with a compiled GCX file.</summary>
    /// <exception cref="InvalidDataException">The file does not survive the editor's own GCX model.</exception>
    public void Replace(byte[] bytes)
    {
        if (Document == null)
        {
            throw new InvalidOperationException("No GCX file is open.");
        }
        using var stream = new MemoryStream(bytes);
        var document = GcxFile.Read(stream);
        if (!ToBytes(document).AsSpan().SequenceEqual(bytes))
        {
            throw new InvalidDataException("The compiled script cannot be stored without changes.");
        }
        Document = document;
        MarkDirty();
    }

    private static byte[] ToBytes(Gcx document)
    {
        using var stream = new MemoryStream();
        GcxFile.Write(stream, document);
        return stream.ToArray();
    }

    public void Unload()
    {
        Interlocked.Increment(ref _loadGeneration);
        Document = null;
        CurrentPath = null;
        IsDirty = false;
        Revision++;
    }

    private Stream OpenRead(WorkspacePath path)
    {
        if (IsInWorkspace(path))
        {
            return _workspace!.OpenRead(path);
        }

        if (path.IsArchiveEntry)
        {
            throw new InvalidOperationException("Archived GCX files require an open workspace.");
        }

        return new StageFiles().OpenRead(path.PhysicalPath);
    }

    private bool IsInWorkspace(WorkspacePath path)
    {
        return _workspace?.Snapshot?.TryGetFile(path, out _) == true;
    }
}
