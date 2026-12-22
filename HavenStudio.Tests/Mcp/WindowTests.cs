using System.Text.Json;
using HavenStudio.Extensions;
using HavenStudio.Mcp;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using ModelContextProtocol.Client;

namespace HavenStudio.Tests.Mcp;

/// <summary>An agent, the server that it starts, and the window of a user in this process.</summary>
public sealed class WindowTests
{
    private const string Script = "proc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n";

    static WindowTests() => SettingsStore.Current.IsTemporary = true;

    [Fact]
    public void An_agent_and_the_user_work_on_the_same_stage() => Run(async (window, agent, temp) =>
    {
        await window.LoadFromFolderAsync(WriteStage(temp, "n001a"));
        var editing = new List<bool>();
        window.Agents.PropertyChanged += (_, _) => editing.Add(window.Agents.IsEditing);

        var stage = await agent.CallAsync("get_stage");
        Assert.Equal("n001a", stage.GetProperty("name").GetString());
        Assert.Contains("window", stage.GetProperty("open").GetString());
        Assert.Equal("Tester is connected", window.Agents.Text);

        await agent.CallAsync("place_object", ("model", "crate"), ("position", new[] { 1, 2, 3 }));
        Assert.Single(window.GcxEditor.Placements);
        Assert.Equal(["scenerio.gcx"], window.MapEditor.UnsavedDocuments);
        Assert.Contains(true, editing);
        Assert.False(window.Agents.IsEditing);

        window.MapEditor.Undo();
        Assert.Equal(0, (await agent.CallAsync("list_objects")).GetProperty("total").GetInt32());
        Assert.Contains("three numbers", await agent.FailAsync("place_object", ("model", "crate"), ("position", new[] { 1, 2 })));
        Assert.False(window.Agents.IsEditing);
    });

    [Fact]
    public void The_stage_of_the_user_is_not_mixed_up_with_another() => Run(async (window, agent, temp) =>
    {
        var second = WriteStage(temp, "n002a");
        await window.LoadFromFolderAsync(WriteStage(temp, "n001a"));
        await agent.CallAsync("get_stage");
        await window.LoadFromFolderAsync(second);

        Assert.Contains("n002a", await agent.FailAsync("place_object", ("model", "crate"), ("position", new[] { 1, 2, 3 })));
        Assert.Empty(window.GcxEditor.Placements);
        Assert.Equal("n002a", (await agent.CallAsync("get_stage")).GetProperty("name").GetString());
        await agent.CallAsync("place_object", ("model", "crate"), ("position", new[] { 1, 2, 3 }));

        // Only the user can throw away what is not saved there.
        var first = temp.GetPath("n001a");
        Assert.Contains("unsaved changes", await agent.FailAsync("open_stage", ("folder", first), ("discard_changes", true)));
        var background = await agent.CallAsync("open_stage", ("folder", first), ("where", "background"), ("game", Game));
        Assert.Contains("background", background.GetProperty("open").GetString());
        await agent.CallAsync("place_object", ("model", "crate"), ("position", new[] { 1, 2, 3 }));
        await agent.CallAsync("duplicate_object", ("id", 1), ("position", new[] { 5, 2, 3 }));
        Assert.Equal(2, (await agent.CallAsync("list_objects")).GetProperty("total").GetInt32());
        Assert.Single(window.GcxEditor.Placements);

        Assert.Equal("n002a", (await agent.CallAsync("open_stage", ("where", "window"))).GetProperty("name").GetString());
        await agent.CallAsync("save_stage");
        Assert.Empty(window.MapEditor.UnsavedDocuments);
    });

    [Fact]
    public void An_agent_opens_a_stage_in_the_window() => Run(async (window, agent, temp) =>
    {
        Assert.Contains("open_stage", await agent.FailAsync("list_objects"));
        await agent.CallAsync("open_stage", ("folder", WriteStage(temp, "n001a")));
        Assert.Equal("n001a", window.StageName);

        // A wrong folder must not replace what the user sees.
        Directory.CreateDirectory(temp.GetPath("empty"));
        Assert.Contains("is not a stage", await agent.FailAsync("open_stage", ("folder", temp.GetPath("empty"))));
        Assert.Equal("n001a", window.StageName);
    });

    [Fact]
    public void Both_folders_of_a_stage_are_the_one_in_the_window() => Run(async (window, agent, temp) =>
    {
        var released = WriteStage(temp, "o/stage/n001a");
        var updated = Directory.CreateDirectory(temp.GetPath("o/dl/p/stage/n001a")).FullName;
        File.Move(Path.Combine(released, "scenerio.gcx"), Path.Combine(updated, "scenerio.gcx"));

        await window.LoadFromFolderAsync(released);
        Assert.Equal(("n001a", updated), (window.StageName, window.RootFolderPath));
        await agent.CallAsync("get_stage");
        await agent.CallAsync("place_object", ("model", "crate"), ("position", new[] { 1, 2, 3 }));

        // The stage is open already, so the change that is not saved is no reason to refuse.
        foreach (var folder in new[] { released, updated })
        {
            await agent.CallAsync("open_stage", ("folder", folder), ("where", "window"));
            Assert.Single(window.GcxEditor.Placements);
            Assert.Equal(["scenerio.gcx"], window.MapEditor.UnsavedDocuments);
        }
        await agent.CallAsync("save_stage");
        Assert.False(File.Exists(Path.Combine(released, "scenerio.gcx")));
    });

    [Fact]
    public void An_agent_is_told_when_the_window_is_gone() => Run(async (window, agent, temp) =>
    {
        var folder = WriteStage(temp, "n001a");
        await window.LoadFromFolderAsync(folder);
        await agent.CallAsync("get_stage");
        agent.Host.Dispose();

        Assert.Contains("was closed", await agent.FailAsync("list_objects"));
        Assert.Contains("There is no Haven window", await agent.FailAsync("open_stage", ("where", "window")));
        var stage = await agent.CallAsync("open_stage", ("folder", folder), ("game", Game));
        Assert.Contains("background", stage.GetProperty("open").GetString());
        await WaitUntil(() => !window.Agents.IsConnected);
    });

    private static string Game => EndianBinaryReader.DefaultEndianness == Endianness.Big ? "mgs4" : "arcade";

    private static string WriteStage(TempDirectory temp, string name)
    {
        var folder = temp.GetPath(name);
        MapFixture.WriteStage(folder, Script, GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111));
        return folder;
    }

    private static void Run(Func<MainWindowViewModel, Agent, TempDirectory, Task> test) => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
        using var window = new MainWindowViewModel(library);
        // The path of a pipe has to be short.
        var config = Directory.CreateTempSubdirectory("h").FullName;
        try
        {
            using var host = WindowHost.Start(window, Path.Combine(config, "HavenStudio", "windows"));
            await MapFixture.Pump(RunAsync(host));
        }
        finally
        {
            Directory.Delete(config, recursive: true);
        }

        async Task RunAsync(WindowHost host)
        {
            await using var client = await AgentProcess.StartAsync(config);
            await test(window, new Agent(client, host), temp);
        }
    });

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }
        Assert.True(condition());
    }

    private sealed record Agent(McpClient Client, WindowHost Host)
    {
        public Task<JsonElement> CallAsync(string tool, params (string Name, object Value)[] arguments) =>
            AgentProcess.CallAsync(Client, tool, arguments);

        public Task<string> FailAsync(string tool, params (string Name, object Value)[] arguments) =>
            AgentProcess.FailAsync(Client, tool, arguments);
    }
}
