using HavenStudio.Editors.Navigation;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Editors;

public sealed class NavigationLifecycleTests
{
    [Fact]
    public async Task Explicit_load_keeps_compatible_companion_and_failure_keeps_valid_documents()
    {
        var catalog = new MemoryNavigationCatalog();
        var zon = catalog.Add("stage/test.zon", NavigationFixtures.Zon());
        var nv2 = catalog.Add("stage/test.nv2", NavigationFixtures.Nv2());
        var bad = catalog.Add("stage/bad.nv2", [1, 2, 3]);
        using var controller = new NavigationSceneController();
        await controller.LoadAsync(catalog, zon);
        var retained = controller.Zon;
        await controller.LoadAsync(catalog, nv2);
        Assert.Same(retained, controller.Zon);
        Assert.NotNull(controller.Nv2);
        var retainedNv2 = controller.Nv2;
        await controller.LoadAsync(catalog, bad);
        Assert.Same(retained, controller.Zon); Assert.Same(retainedNv2, controller.Nv2);
        Assert.Contains(bad.ToString(), controller.Status);
        var other = catalog.Add("other/test.nv2", NavigationFixtures.Nv2());
        await controller.LoadAsync(catalog, other);
        Assert.Null(controller.Zon);
    }

    [Fact]
    public async Task External_file_opens_with_equivalent_catalogs_retain_the_companion()
    {
        using var temp = new TempDirectory();
        var zonPath = WorkspacePath.Physical(temp.GetPath("stage.zon"));
        var nv2Path = WorkspacePath.Physical(temp.GetPath("stage.nv2"));
        File.WriteAllBytes(zonPath.PhysicalPath, NavigationFixtures.Zon());
        File.WriteAllBytes(nv2Path.PhysicalPath, NavigationFixtures.Nv2());
        using var controller = new NavigationSceneController();
        await controller.LoadAsync(new WorkspaceCatalog(temp.Path, HavenStudio.Extensions.Endianness.Little), zonPath);
        var zon = controller.Zon;
        await controller.LoadAsync(new WorkspaceCatalog(temp.Path, HavenStudio.Extensions.Endianness.Little), nv2Path);
        Assert.Same(zon, controller.Zon);
        Assert.NotNull(controller.Nv2);
    }

    [Fact]
    public async Task Discovery_uses_active_container_and_exposes_ambiguous_hashes()
    {
        var catalog = new MemoryNavigationCatalog();
        var anchor = catalog.Add("stage/test.geom", []);
        var zon = catalog.Add("stage/test.zon", NavigationFixtures.Zon());
        catalog.Add("stage/aaaaaa.nv2", NavigationFixtures.Nv2());
        catalog.Add("stage/bbbbbb.nv2", NavigationFixtures.Nv2());
        catalog.Add("other/test.nv2", NavigationFixtures.Nv2());
        using var controller = new NavigationSceneController();
        await controller.DiscoverAsync(catalog, anchor, "test");
        Assert.Equal(zon, controller.Zon?.Path);
        Assert.Null(controller.Nv2); Assert.Equal(3, controller.Candidates.Count);
        Assert.Contains("Multiple", controller.Status);
    }

    [Fact]
    public async Task Late_load_and_disposed_load_cannot_publish()
    {
        var catalog = new MemoryNavigationCatalog();
        var slow = catalog.Add("slow.zon", NavigationFixtures.Zon());
        var fast = catalog.Add("fast.zon", NavigationFixtures.Zon());
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        catalog.OnRead = path => { if (path == slow) { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); } };
        using var controller = new NavigationSceneController();
        var first = controller.LoadAsync(catalog, slow);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        await controller.LoadAsync(catalog, fast);
        release.Set(); await first;
        Assert.Equal(fast, controller.Zon?.Path);
        entered.Reset(); release.Reset();
        var late = controller.LoadAsync(catalog, slow);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        controller.Dispose(); release.Set(); await late;
        Assert.Null(controller.Zon);
    }

    [Fact]
    public async Task Edits_made_during_a_load_prevent_the_pending_replacement()
    {
        var catalog = new MemoryNavigationCatalog();
        var original = catalog.Add("original.zon", NavigationFixtures.Zon());
        var replacement = catalog.Add("replacement.zon", NavigationFixtures.Zon());
        using var controller = new NavigationSceneController();
        await controller.LoadAsync(catalog, original);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        catalog.OnRead = path => { if (path == replacement) { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); } };
        var pending = controller.LoadAsync(catalog, replacement);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        var node = controller.Zon!.Document.Zones[0].Nodes[0];
        controller.Zon.EditNode(0, 0, node.Position with { X = 55 }, node.Size, new EditHistory());
        release.Set(); await pending;
        Assert.Equal(original, controller.Zon.Path);
        Assert.True(controller.IsDirty);
        Assert.Contains("edited while loading", controller.Status);
    }

    [Fact]
    public async Task Dirty_documents_block_replacement_and_undo_to_source_allows_it()
    {
        var catalog = new MemoryNavigationCatalog();
        var path = catalog.Add("test.zon", NavigationFixtures.Zon());
        using var controller = new NavigationSceneController();
        await controller.LoadAsync(catalog, path);
        var node = controller.Zon!.Document.Zones[0].Nodes[0];
        var history = new EditHistory();
        controller.Zon.EditNode(0, 0, node.Position with { X = 123 }, node.Size, history);
        Assert.Throws<InvalidOperationException>(controller.Reset);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.LoadAsync(catalog, path));
        history.Undo(); controller.Reset(); Assert.Null(controller.Zon);
    }
}
