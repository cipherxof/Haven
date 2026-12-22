using System.Collections.ObjectModel;
using HavenStudio.Services.Workspace;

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
}
