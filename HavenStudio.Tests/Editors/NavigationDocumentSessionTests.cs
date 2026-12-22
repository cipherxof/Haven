using HavenStudio.Editors.Navigation;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Qar;
using HavenStudio.Formats.Zon;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Editors;

public sealed class NavigationDocumentSessionTests
{
    [Theory]
    [InlineData(Endianness.Little)]
    [InlineData(Endianness.Big)]
    public async Task Property_edits_save_reopen_undo_and_checkpoint_preserve_source_bytes(Endianness endian)
    {
        using var temp = new TempDirectory();
        var bytes = NavigationFixtures.Zon(endian);
        var path = WorkspacePath.Physical(temp.GetPath("test.zon"));
        File.WriteAllBytes(path.PhysicalPath, bytes);
        var workspace = new WorkspaceCatalog(temp.Path, endian);
        var session = ZonDocumentSession.Load(workspace, path);
        var history = new EditHistory();
        await session.SaveAsync();
        Assert.Equal(bytes, workspace.ReadAllBytes(path));
        var old = session.Document.Zones[0].Nodes[0];
        session.EditNode(0, 0, old.Position with { X = 42 }, old.Size, history);
        Assert.True(session.IsDirty);
        var changed = session.Snapshot();
        Assert.All(Enumerable.Range(0, bytes.Length).Where(i => bytes[i] != changed[i]), i => Assert.InRange(i, 0x90, 0x93));
        history.Undo(); Assert.False(session.IsDirty); Assert.Equal(bytes, session.Snapshot());
        history.Redo(); await session.SaveAsync(); Assert.False(session.IsDirty);
        Assert.Equal(42, ZonDocumentSession.Load(workspace, path).Document.Zones[0].Nodes[0].Position.X);
        history.Undo(); Assert.True(session.IsDirty);
        history.Redo(); Assert.False(session.IsDirty);
    }

    [Fact]
    public async Task Link_edits_rebuild_all_pairs_and_rejected_edits_leave_history_and_document_unchanged()
    {
        var catalog = new MemoryNavigationCatalog();
        var path = catalog.Add("test.zon", NavigationFixtures.Zon());
        var session = ZonDocumentSession.Load(catalog, path);
        var history = new EditHistory();
        session.SetLink(0, 0, 1, null, true, history);
        Assert.Equal(new[] { 60, 40, 20 }, session.Document.Zones[0].MapCosts);
        Assert.Equal(new[] { 0, 2, 1 }, ZonCostBuilder.PreviewRoute(session.Document.Zones[0], 0, 1));
        byte[] after = session.Snapshot();
        Assert.Throws<InvalidDataException>(() => session.SetLink(0, 0, 2, null, true, history));
        Assert.Equal(after, session.Snapshot()); Assert.Equal(1, history.Count);
        await session.SaveAsync(); Assert.False(session.IsDirty);
        history.Undo(); Assert.True(session.IsDirty);
        history.Redo(); Assert.False(session.IsDirty);
    }

    [Fact]
    public async Task Save_failure_external_change_and_newer_edits_never_mark_unsaved_content_clean()
    {
        var catalog = new MemoryNavigationCatalog();
        var original = NavigationFixtures.Zon();
        var path = catalog.Add("test.zon", original);
        var session = ZonDocumentSession.Load(catalog, path);
        var history = new EditHistory();
        var node = session.Document.Zones[0].Nodes[0];
        session.EditNode(0, 0, node.Position with { X = 1 }, node.Size, history);
        catalog.OnReplace = () => throw new IOException("Injected save failure");
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync());
        Assert.True(session.IsDirty); Assert.Equal(original, catalog.ReadAllBytes(path));
        catalog.OnReplace = () => session.EditNode(0, 0, node.Position with { X = 2 }, node.Size, history);
        await session.SaveAsync(); Assert.True(session.IsDirty);
        Assert.Equal(1, ZonDocumentSession.Load(catalog, path).Document.Zones[0].Nodes[0].Position.X);
        Assert.Equal(2, session.Document.Zones[0].Nodes[0].Position.X);
        catalog.OnReplace = null;
        catalog.Replace(path, original);
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync());
        Assert.True(session.IsDirty); Assert.Equal(original, catalog.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(".qar")]
    [InlineData(".dar")]
    public async Task Navigation_archive_saves_preserve_companion_and_unrelated_entries(string extension)
    {
        using var temp = new TempDirectory();
        string archivePath = temp.GetPath("stage" + extension);
        byte[] zon = NavigationFixtures.Zon(), nv2 = NavigationFixtures.Nv2(), other = [1, 2, 3, 4];
        using (var output = File.Create(archivePath))
        {
            if (extension == ".qar")
            {
                var archive = new Qar();
                archive.Entries.Add(new QarEntry { Filename = "test.zon", Data = zon });
                archive.Entries.Add(new QarEntry { Filename = "test.nv2", Data = nv2 });
                archive.Entries.Add(new QarEntry { Filename = "second.zon", Data = zon });
                archive.Entries.Add(new QarEntry { Filename = "other.bin", Data = other });
                QarFile.Write(output, archive, Endianness.Little);
            }
            else
            {
                var archive = new Dar();
                archive.Entries.Add(new DarEntry("test.zon", zon));
                archive.Entries.Add(new DarEntry("test.nv2", nv2));
                archive.Entries.Add(new DarEntry("second.zon", zon));
                archive.Entries.Add(new DarEntry("other.bin", other));
                DarFile.Write(output, archive, Endianness.Little);
            }
        }
        var catalog = new WorkspaceCatalog(temp.Path, Endianness.Little);
        await catalog.ScanAsync();
        var zpath = WorkspacePath.ArchiveEntry(archivePath, "test.zon");
        var npath = WorkspacePath.ArchiveEntry(archivePath, "test.nv2");
        var zsession = ZonDocumentSession.Load(catalog, zpath);
        var nsession = Nv2DocumentSession.Load(catalog, npath);
        byte[] archiveBefore = File.ReadAllBytes(archivePath);
        await zsession.SaveAsync(); await nsession.SaveAsync();
        Assert.Equal(archiveBefore, File.ReadAllBytes(archivePath));
        var node = zsession.Document.Zones[0].Nodes[0];
        zsession.EditNode(0, 0, node.Position with { X = 90 }, node.Size, new EditHistory());
        var secondPath = WorkspacePath.ArchiveEntry(archivePath, "second.zon");
        var second = ZonDocumentSession.Load(new WorkspaceCatalog(temp.Path, Endianness.Little), secondPath);
        second.EditNode(0, 0, node.Position with { X = 180 }, node.Size, new EditHistory());
        await Task.WhenAll(zsession.SaveAsync(), nsession.SaveAsync(), second.SaveAsync());
        Assert.Equal(180, ZonDocumentSession.Load(catalog, secondPath).Document.Zones[0].Nodes[0].Position.X);
        Assert.Equal(nv2, catalog.ReadAllBytes(npath));
        Assert.Equal(other, catalog.ReadAllBytes(WorkspacePath.ArchiveEntry(archivePath, "other.bin")));
        Assert.Equal(90, ZonDocumentSession.Load(catalog, zpath).Document.Zones[0].Nodes[0].Position.X);
    }

    [Fact]
    public async Task Save_as_to_external_staging_directory_retargets_without_changing_source()
    {
        using var sourceRoot = new TempDirectory();
        using var staging = new TempDirectory();
        var path = WorkspacePath.Physical(sourceRoot.GetPath("test.zon"));
        byte[] source = NavigationFixtures.Zon();
        File.WriteAllBytes(path.PhysicalPath, source);
        var session = ZonDocumentSession.Load(new WorkspaceCatalog(sourceRoot.Path, Endianness.Little), path);
        var node = session.Document.Zones[0].Nodes[0];
        session.EditNode(0, 0, node.Position with { X = 456 }, node.Size, new EditHistory());
        var destination = WorkspacePath.Physical(staging.GetPath("edited.zon"));
        await session.SaveAsAsync(destination);
        Assert.Equal(source, File.ReadAllBytes(path.PhysicalPath));
        Assert.Equal(456, ZonDocumentSession.Load(session.Workspace, destination).Document.Zones[0].Nodes[0].Position.X);
        Assert.False(session.IsDirty);
        await session.SaveAsync();
    }

    [Fact]
    public async Task Save_as_keeps_edits_and_will_not_overwrite_an_existing_target()
    {
        using var temp = new TempDirectory();
        var catalog = new WorkspaceCatalog(temp.Path, Endianness.Little);
        var path = WorkspacePath.Physical(temp.GetPath("test.zon"));
        File.WriteAllBytes(path.PhysicalPath, NavigationFixtures.Zon());
        var session = ZonDocumentSession.Load(catalog, path);
        var destination = WorkspacePath.Physical(temp.GetPath("edited.zon"));
        File.WriteAllBytes(destination.PhysicalPath, [1, 2, 3]);
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsAsync(destination));
        Assert.Equal(path, session.Path);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(destination.PhysicalPath));
        var newPath = WorkspacePath.Physical(temp.GetPath("new.zon"));
        await session.SaveAsAsync(newPath);
        Assert.Equal(newPath, session.Path); Assert.False(session.IsDirty);
        Assert.Equal(NavigationFixtures.Zon(), File.ReadAllBytes(newPath.PhysicalPath));
    }
}

internal sealed class MemoryNavigationCatalog : IWorkspaceCatalog
{
    private readonly Dictionary<WorkspacePath, byte[]> _files = [];
    public string RootPath => "/tmp/navigation-tests";
    public Endianness Endianness => Endianness.Little;
    public WorkspaceSnapshot? Snapshot { get; private set; }
    public Action? OnReplace { get; set; }
    public Action<WorkspacePath>? OnRead { get; set; }
    public WorkspacePath Add(string name, byte[] bytes)
    {
        var path = WorkspacePath.Physical(System.IO.Path.Combine(RootPath, name));
        _files[path] = bytes;
        Snapshot = new WorkspaceSnapshot(RootPath, [], _files.Select(p => new WorkspaceFile(p.Key, p.Key.FileName, p.Value.Length)).ToArray());
        return path;
    }
    public byte[] ReadAllBytes(WorkspacePath path) { OnRead?.Invoke(path); return (byte[])_files[path].Clone(); }
    public Stream OpenRead(WorkspacePath path) => new MemoryStream(ReadAllBytes(path));
    public void Replace(WorkspacePath path, ReadOnlySpan<byte> data) { OnReplace?.Invoke(); _files[path] = data.ToArray(); }
    public Task<WorkspaceSnapshot> ScanAsync(CancellationToken cancellationToken = default, IProgress<WorkspaceScanProgress>? progress = null) => Task.FromResult(Snapshot!);
    public ArchiveDumpService.ExtractSummary ExtractArchive(WorkspacePath path, string output) => throw new NotSupportedException();
}
