using System.Collections.ObjectModel;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Services;

public sealed class SceneFilesTests
{
    private static FileNode Node(string name, bool isDirectory = false, params FileNode[] children) =>
        new(name, WorkspacePath.Physical("/stage/" + name), new ObservableCollection<FileNode>(children), isDirectory);

    [Fact]
    public void File_filter_keeps_the_folders_of_matches_and_opens_them()
    {
        var crate = Node("crate.mdn");
        var nodes = new[] { Node("stage.dar", true, crate, Node("crate.txn")), Node("scenerio.gcx") };

        var found = Assert.Single(FileNode.Filter(nodes, "DAR .mdn"));
        Assert.Equal("stage.dar", found.Name);
        Assert.True(found.IsExpanded);
        Assert.Same(crate, Assert.Single(found.Children));

        // A folder that matches by itself keeps all its files, and stays closed.
        Assert.Same(nodes[0], Assert.Single(FileNode.Filter(nodes, "stage")));
        Assert.Empty(FileNode.Filter(nodes, "nothing"));
        Assert.Equal(nodes, FileNode.Filter(nodes, " "));
    }

    [Fact]
    public void Scene_knows_which_files_it_shows_models_from() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        MapFixture.WriteStage(
            temp.Path,
            "main {\n    chara [07a516] [222222] -model crate -pos 1 2 3\n}\n",
            GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111));
        var model = File.ReadAllBytes(temp.GetPath("crate.mdn"));
        File.Delete(temp.GetPath("crate.mdn"));
        File.WriteAllBytes(temp.GetPath("stage.dar"), GameFixtures.Dar(("crate.mdn", model), ("unused.mdn", model)));
        var workspace = new WorkspaceCatalog(temp.Path, EndianBinaryReader.DefaultEndianness);
        var snapshot = await workspace.ScanAsync();

        using var gcx = new GcxEditorViewModel(new SceneHost());
        gcx.SetWorkspace(workspace, snapshot);
        await MapFixture.Pump(gcx.LoadFromWorkspacePathAsync(snapshot.WithExtension(".gcx").Single().Path));

        var archive = temp.GetPath("stage.dar");
        Assert.True(gcx.ShowsModelFrom(WorkspacePath.ArchiveEntry(archive, "crate.mdn")));
        Assert.True(gcx.ShowsModelFrom(WorkspacePath.Physical(archive)));
        Assert.False(gcx.ShowsModelFrom(WorkspacePath.ArchiveEntry(archive, "unused.mdn")));
        Assert.False(gcx.ShowsModelFrom(WorkspacePath.Physical(temp.GetPath("scenerio.gcx"))));
    });
}
