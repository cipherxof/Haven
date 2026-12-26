using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Formats.Lit;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.Lighting;

public sealed class LitDocumentSession
{
    private LitDocumentSession(
        IWorkspaceCatalog workspace,
        WorkspacePath path,
        LitFile document,
        byte[] originalBytes)
    {
        Workspace = workspace;
        Path = path;
        Document = document;
        OriginalBytes = originalBytes;
    }

    public IWorkspaceCatalog Workspace { get; }
    public WorkspacePath Path { get; }
    public LitFile Document { get; }
    public byte[] OriginalBytes { get; private set; }
    /// <summary>The hash of the file's contents when it was read or saved here last.</summary>
    public byte[] SavedHash => SHA256.HashData(OriginalBytes);
    public bool IsDirty { get; private set; }
    public string DisplayName => Path.FileName;

    /// <summary>The file has the lights that the game puts into the vertices of a stage.</summary>
    public bool HasStageLights => Path.FileName.EndsWith(".lt3", StringComparison.OrdinalIgnoreCase);

    /// <summary>The name that the scripts of a stage have for the file.</summary>
    public uint NameHash => Utils.String.HashString(System.IO.Path.GetFileNameWithoutExtension(Path.FileName));

    public bool IsSkyPass => Path.FileName.Contains("sky", StringComparison.OrdinalIgnoreCase);

    public event Action? Changed;

    public static LitDocumentSession Load(IWorkspaceCatalog workspace, WorkspacePath path)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(path);
        var bytes = workspace.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes, writable: false);
        var document = LitFile.Read(stream);
        return new LitDocumentSession(workspace, path, document, bytes);
    }

    public void MarkDirty()
    {
        IsDirty = true;
        Changed?.Invoke();
    }

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>Only the file is written on another thread, because <see cref="Changed"/> updates the scene.</summary>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        var bytes = Document.ToArray();
        await Task.Run(() => Workspace.Replace(Path, bytes), cancellationToken);
        OriginalBytes = bytes;
        // A light can be edited while the file is written.
        IsDirty = !Document.ToArray().AsSpan().SequenceEqual(bytes);
        Changed?.Invoke();
    }
}
