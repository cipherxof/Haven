using System.Text.Json;
using HavenStudio.Mcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HavenStudio.Tests.TestSupport;

/// <summary>The server in a process of its own, as agents start it.</summary>
internal static class AgentProcess
{
    public static async Task<McpClient> StartAsync(string config)
    {
        Directory.CreateDirectory(config);
        return await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = "dotnet",
            Arguments = [typeof(EditorThread).Assembly.Location],
            WorkingDirectory = config,
            // Keeps the settings of whoever runs the tests out of it.
            EnvironmentVariables = new Dictionary<string, string?> { ["XDG_CONFIG_HOME"] = config, ["APPDATA"] = config }
        }), new McpClientOptions { ClientInfo = new Implementation { Name = "Tester", Version = "1" } });
    }

    public static async Task<JsonElement> CallAsync(McpClient client, string tool, params (string Name, object Value)[] arguments)
    {
        var (isError, text) = await SendAsync(client, tool, arguments);
        Assert.False(isError, text);
        return JsonSerializer.Deserialize<JsonElement>(text);
    }

    public static async Task<string> FailAsync(McpClient client, string tool, params (string Name, object Value)[] arguments)
    {
        var (isError, text) = await SendAsync(client, tool, arguments);
        Assert.True(isError, text);
        return text;
    }

    private static async Task<(bool IsError, string Text)> SendAsync(
        McpClient client, string tool, (string Name, object Value)[] arguments)
    {
        var result = await client.CallToolAsync(tool, arguments.ToDictionary(item => item.Name, item => (object?)item.Value));
        return (result.IsError == true, string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text)));
    }
}
