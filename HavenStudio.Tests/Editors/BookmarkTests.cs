using System.Text.Json;
using HavenStudio.Extensions;
using HavenStudio.Rendering;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Editors;

/// <summary>Views of a stage that can be found again, also after it was closed.</summary>
public sealed class BookmarkTests
{
    private const string Script = "proc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n";
    private static readonly CameraView First = new(1000, 2000, 3000, 0.5f, -0.25f);
    private static readonly CameraView Second = new(-1, 5, 7, -2, 1);

    static BookmarkTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void Every_stage_has_its_own_bookmarks() => Run(async (window, temp) =>
    {
        var (one, two) = (WriteStage(temp, "n001a"), WriteStage(temp, "n002a"));
        window.SetBookmark(1);
        Assert.False(window.HasBookmark(1));

        await window.LoadFromFolderAsync(one);
        window.SceneHost.GoTo(First);
        window.SetBookmark(1);
        window.SceneHost.GoTo(Second);
        window.SetBookmark(9);
        Assert.Equal("Bookmark 9 set", window.BookmarkText);

        window.GoToBookmark(1);
        Assert.Equal(First, window.SceneHost.View);
        window.GoToBookmark(2);
        Assert.Equal((First, "Bookmark 2 is not set"), (window.SceneHost.View, window.BookmarkText));

        await window.LoadFromFolderAsync(two);
        Assert.False(window.HasBookmark(1));
        window.SetBookmark(1);
        await window.LoadFromFolderAsync(one);
        window.GoToBookmark(1);
        Assert.Equal(First, window.SceneHost.View);
        window.GoToBookmark(9);
        Assert.Equal(Second, window.SceneHost.View);
    });

    [Fact]
    public void A_stage_opens_where_it_was_left() => Run(async (window, temp) =>
    {
        var (one, two) = (WriteStage(temp, "n001a"), WriteStage(temp, "n002a"));
        await window.LoadFromFolderAsync(one);
        var framed = window.SceneHost.View;
        window.SceneHost.GoTo(First);

        // This one was never open, so all of it is shown.
        await window.LoadFromFolderAsync(two);
        Assert.NotEqual(First, window.SceneHost.View);
        Assert.NotEqual(framed, window.SceneHost.View);
        window.SceneHost.GoTo(Second);

        await window.LoadFromFolderAsync(one);
        Assert.Equal(First, window.SceneHost.View);

        // A stage that cannot be opened leaves the other one as it is.
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => window.LoadFromFolderAsync(temp.GetPath("missing")));
        window.SetBookmark(3);
        Assert.True(window.HasBookmark(3));

        window.Dispose();
        using var next = new MainWindowViewModel(window.Library);
        await next.LoadFromFolderAsync(two);
        Assert.Equal(Second, next.SceneHost.View);
        await next.LoadFromFolderAsync(one);
        Assert.Equal(First, next.SceneHost.View);
    });

    [Fact]
    public void What_a_camera_of_the_map_sees_is_not_where_the_user_was()
    {
        var host = new SceneHost();
        host.GoTo(First);
        host.ShowCamera(new(new Vector3i(1, 2, 3), new Vector3i(4, 5, 6), 200));
        Assert.NotEqual(First, host.View);

        host.CloseCamera();

        Assert.Equal(First.X, host.View!.X);
        Assert.Equal(First.Yaw, host.View.Yaw, 0.0001f);
    }

    [Fact]
    public void An_overhead_view_can_be_left_again()
    {
        var host = new SceneHost();
        host.GoTo(First);
        host.SetOverhead(true);
        var overhead = host.View!;
        host.SetOverhead(false);
        host.GoTo(Second);
        Assert.False(host.IsOverhead);

        host.GoTo(overhead);
        Assert.True(host.IsOverhead);
        Assert.Equal(overhead, host.View);

        host.SetOverhead(false);
        Assert.False(host.IsOverhead);
        Assert.Equal((Second.X, Second.Y, Second.Z), (host.View!.X, host.View.Y, host.View.Z));
    }

    [Fact]
    public void Only_so_many_stages_are_remembered()
    {
        IReadOnlyList<StageViews> stages = [];
        void Remember(StageViews views) => stages = StageViews.Remember(stages, views);

        Remember(new("marked", Bookmarks: new Dictionary<int, CameraView> { [1] = First }));
        for (var number = 1; number < StageViews.StageLimit; number++)
        {
            Remember(new($"stage {number}", First));
        }
        Remember(new("stage 1", Second));
        Assert.Equal(StageViews.StageLimit, stages.Count);
        Assert.Equal(new StageViews("stage 1", Second), stages[0]);

        // The oldest stage has a bookmark, so the next one goes.
        Remember(new("new", First));
        Assert.Equal(StageViews.StageLimit, stages.Count);
        Assert.Equal("marked", stages[^1].Folder);
        Assert.DoesNotContain(stages, stage => stage.Folder == "stage 2");

        var marks = new Dictionary<int, CameraView> { [1] = First };
        for (var number = 0; number < StageViews.StageLimit; number++)
        {
            Remember(new($"other {number}", Bookmarks: marks));
        }
        Remember(new("last", First));
        Assert.Equal(StageViews.StageLimit, stages.Count);
        Assert.Equal("last", stages[0].Folder);
        Assert.Equal("other 1", stages[^1].Folder);
    }

    [Fact]
    public void Views_survive_the_settings_file()
    {
        var views = new StageViews("folder", First, new Dictionary<int, CameraView> { [4] = Second });

        var read = JsonSerializer.Deserialize<StageViews>(JsonSerializer.Serialize(views))!;

        Assert.Equal((views.Folder, views.Last), (read.Folder, read.Last));
        Assert.Equal(views.Bookmarks, read.Bookmarks);
    }

    private static string WriteStage(TempDirectory temp, string name)
    {
        var folder = temp.GetPath(name);
        var meshes = name == "n001a" ? new uint[] { 0x10 } : [0x10, 0x20];
        MapFixture.WriteStage(folder, Script, GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, meshes));
        return folder;
    }

    private static void Run(Func<MainWindowViewModel, TempDirectory, Task> test) => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        using var window = new MainWindowViewModel(library);
        await MapFixture.Pump(test(window, temp));
    });
}
