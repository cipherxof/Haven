using HavenStudio.Extensions;
using HavenStudio.Mcp;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.AgentProcess;

namespace HavenStudio.Tests.Mcp;

/// <summary>Talks to the server as an agent does, in a process of its own.</summary>
public sealed class ServerTests
{
    /// <summary>Reading the settings chooses the byte order, which the files of the tests need from the start.</summary>
    static ServerTests() => _ = SettingsStore.Current;

    [Fact]
    public async Task An_agent_edits_a_stage_over_the_standard_streams()
    {
        using var temp = new TempDirectory();
        var folder = temp.GetPath("n001a");
        MapFixture.WriteStage(
            folder,
            "proc 1 {\n    chara 1\n}\nmain {\n    @proc1\n}\n",
            GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x111111));
        var script = File.ReadAllBytes(Path.Combine(folder, "scenerio.gcx"));
        var damaged = temp.GetPath("n002a");
        Directory.CreateDirectory(damaged);
        File.WriteAllBytes(Path.Combine(damaged, "stage.geom"), [1, 2, 3, 4]);
        await using var client = await StartAsync(temp.GetPath("config"));

        Assert.Contains("open_stage", client.ServerInstructions);
        var tools = await client.ListToolsAsync();
        Assert.Equal(tools.Count, tools.Select(tool => tool.Name).Distinct().Count());
        Assert.All(tools, tool => Assert.NotEmpty(tool.Description));
        Assert.True(tools.Single(tool => tool.Name == "list_objects").ProtocolTool.Annotations?.ReadOnlyHint);

        Assert.Contains("open_stage first", await FailAsync(client, "list_objects"));
        Assert.Contains("n002a could not be opened", await FailAsync(client, "open_stage", ("folder", damaged)));
        Assert.Contains("folder", await FailAsync(client, "open_stage"));

        var game = EndianBinaryReader.DefaultEndianness == Endianness.Big ? "mgs4" : "arcade";
        var stage = await CallAsync(client, "open_stage", ("folder", folder), ("game", game));
        Assert.Equal("n001a", stage.GetProperty("name").GetString());

        // Requests that arrive together must not get into each other's way.
        await Task.WhenAll(Enumerable.Range(1, 5).Select(x =>
            CallAsync(client, "place_object", ("model", "crate"), ("position", new[] { x * 1000, 0, 0 }))));
        var objects = await CallAsync(client, "list_objects");
        Assert.Equal(5, objects.GetProperty("total").GetInt32());
        Assert.Equal(script, File.ReadAllBytes(Path.Combine(folder, "scenerio.gcx")));

        await CallAsync(client, "save_stage");
        Assert.NotEqual(script, File.ReadAllBytes(Path.Combine(folder, "scenerio.gcx")));
        Assert.Empty(Directory.GetFiles(temp.GetPath("config"), "settings.json", SearchOption.AllDirectories));
    }
}
