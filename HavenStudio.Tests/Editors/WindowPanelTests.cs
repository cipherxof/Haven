using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Editors;

public sealed class WindowPanelTests
{
    static WindowPanelTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void The_scene_panel_leaves_a_strip_when_it_is_minimized_and_stays_that_way() => SingleThreadPump.Run(() =>
    {
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        // The settings start as those of the person who runs the tests.
        var before = SettingsStore.Current.IsScenePanelMinimized;
        SettingsStore.Current.IsScenePanelMinimized = false;
        try
        {
            using (var window = new MainWindowViewModel(library))
            {
                var changes = new List<string?>();
                window.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
                Assert.False(window.IsScenePanelMinimized);

                window.IsScenePanelVisible = false;

                Assert.True(window.IsScenePanelMinimized);
                Assert.Equal([nameof(window.IsScenePanelVisible), nameof(window.IsScenePanelMinimized)], changes);
            }
            using var next = new MainWindowViewModel(library);
            Assert.False(next.IsScenePanelVisible);
        }
        finally
        {
            SettingsStore.Current.IsScenePanelMinimized = before;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void The_game_mode_bar_stays_minimized() => SingleThreadPump.Run(() =>
    {
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        var before = SettingsStore.Current.IsGameModeBarMinimized;
        SettingsStore.Current.IsGameModeBarMinimized = false;
        try
        {
            using (var window = new MainWindowViewModel(library))
            {
                Assert.True(window.MapEditor.IsGameModeBarOpen);
                window.MapEditor.IsGameModeBarOpen = false;
            }
            using var next = new MainWindowViewModel(library);
            Assert.False(next.MapEditor.IsGameModeBarOpen);
        }
        finally
        {
            SettingsStore.Current.IsGameModeBarMinimized = before;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Full_screen_hides_the_panels_until_one_is_opened() => SingleThreadPump.Run(() =>
    {
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        var before = (SettingsStore.Current.IsScenePanelMinimized, SettingsStore.Current.IsInspectorMinimized);
        (SettingsStore.Current.IsScenePanelMinimized, SettingsStore.Current.IsInspectorMinimized) = (false, true);
        try
        {
            using var window = new MainWindowViewModel(library) { Mode = EditorMode.Scripting };

            window.IsFullscreen = true;
            Assert.True(window.IsMapSelected);
            Assert.Equal((false, false), (window.IsScenePanelVisible, window.IsScenePanelMinimized));
            Assert.Equal((false, false), (window.IsInspectorShown, window.IsInspectorMinimized));

            window.IsFullscreen = false;
            Assert.Equal((true, true), (window.IsScenePanelVisible, window.IsInspectorMinimized));
            Assert.False(SettingsStore.Current.IsScenePanelMinimized);

            Leaves(() => window.IsScenePanelVisible = !window.IsScenePanelVisible);
            Assert.True(window.IsScenePanelVisible);
            Leaves(() => window.IsPrefabTrayShown = true);
            Assert.True(window.IsPrefabTrayShown);
            Leaves(() => window.Mode = EditorMode.Scripting);
            Leaves(() => window.IsInspectorVisible = true);
            Assert.True(window.IsInspectorShown);

            void Leaves(Action open)
            {
                window.IsFullscreen = true;
                open();
                Assert.False(window.IsFullscreen);
            }
        }
        finally
        {
            (SettingsStore.Current.IsScenePanelMinimized, SettingsStore.Current.IsInspectorMinimized) = before;
        }
        return Task.CompletedTask;
    });
}
