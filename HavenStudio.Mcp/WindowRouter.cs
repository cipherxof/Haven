using System.Text.Json;
using HavenStudio.Mcp.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Serilog;

namespace HavenStudio.Mcp;

/// <summary>
/// Gives calls to the open window of Haven, where the user can watch, or to the editors of this server when there is no
/// window or the agent wants to work in the background.
/// </summary>
/// <param name="folder">Where windows are registered. Null is the folder of Haven.</param>
public sealed class WindowRouter(string? folder = null) : IAsyncDisposable
{
    private const string WindowClosed =
        "The Haven window that you worked in was closed, or its user turned off the access for agents. What was not saved there may be lost. Use open_stage to go on: it takes another window, or works in the background when there is none.";

    private static readonly TimeSpan LongestConnect = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _choice = new(1);
    private McpClient? _window;
    private bool _isInBackground;

    public McpServerPrimitiveCollection<McpServerTool> Route(IEnumerable<McpServerTool> tools)
    {
        var routed = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in tools)
        {
            routed.Add(new RoutedTool(tool, this));
        }
        return routed;
    }

    /// <returns>The window that gets the call, or null for this server.</returns>
    private async Task<McpClient?> ChooseAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        await _choice.WaitAsync(cancellationToken);
        try
        {
            var where = GetWhere(request.Params);
            if (where == StageTools.InBackground || (where == null && _isInBackground))
            {
                return null;
            }
            if (_window is { Completion.IsCompleted: true })
            {
                await DisconnectAsync();
                if (where == null)
                {
                    throw new ToolException(WindowClosed);
                }
            }
            if (where == StageTools.InWindow)
            {
                // The user can have changed to another window since.
                await DisconnectAsync();
            }
            _window ??= await ConnectAsync(request.Server.ClientInfo, cancellationToken);
            return _window ?? (where == null
                ? null
                : throw new ToolException(
                    "There is no Haven window that you can work in. Ask the user to open Haven, or to turn on \"Let agents work in this window\" in its preferences. Or pass \"background\"."));
        }
        finally
        {
            _choice.Release();
        }
    }

    private static string? GetWhere(CallToolRequestParams? call)
    {
        if (call?.Name != StageTools.OpenTool || call.Arguments?.TryGetValue(StageTools.WhereParameter, out var value) != true ||
            value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        var where = value.ToString().Trim().ToLowerInvariant();
        return where switch
        {
            "" => null,
            StageTools.InWindow or StageTools.InBackground => where,
            _ => throw new ToolException($"\"{where}\" is not a place. Use \"{StageTools.InWindow}\" or \"{StageTools.InBackground}\".")
        };
    }

    private async Task<McpClient?> ConnectAsync(Implementation? agent, CancellationToken cancellationToken)
    {
        foreach (var window in WindowRegistration.FindAll(folder))
        {
            var pipe = window.CreateClient();
            try
            {
                await pipe.ConnectAsync(LongestConnect, cancellationToken);
                return await McpClient.CreateAsync(
                    new StreamClientTransport(pipe, pipe),
                    new McpClientOptions { ClientInfo = agent, InitializationTimeout = LongestConnect },
                    cancellationToken: cancellationToken);
            }
            catch (Exception exception) when (exception is TimeoutException or IOException or UnauthorizedAccessException or McpException)
            {
                await pipe.DisposeAsync();
                if (!window.RemoveIfGone())
                {
                    Log.Warning(exception, "A window of Haven did not answer");
                }
            }
        }
        return null;
    }

    /// <summary>Tells why a window did not answer a call.</summary>
    private async Task<string> ExplainAsync(McpClient window, Exception exception)
    {
        // The call can fail a moment before the connection does.
        await Task.WhenAny(window.Completion, Task.Delay(TimeSpan.FromSeconds(1)));
        if (!window.Completion.IsCompleted)
        {
            return $"The Haven window did not finish this: {exception.Message} Use get_stage to see what was changed.";
        }
        await _choice.WaitAsync();
        try
        {
            if (_window == window)
            {
                await DisconnectAsync();
            }
        }
        finally
        {
            _choice.Release();
        }
        return WindowClosed;
    }

    private async Task DisconnectAsync()
    {
        if (_window != null)
        {
            await _window.DisposeAsync();
            _window = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _choice.Dispose();
    }

    private sealed class RoutedTool(McpServerTool tool, WindowRouter router) : DelegatingMcpServerTool(tool)
    {
        public override async ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request,
            CancellationToken cancellationToken = default)
        {
            McpClient? window = null;
            try
            {
                window = await router.ChooseAsync(request, cancellationToken);
                if (window != null)
                {
                    var answer = await window.CallToolAsync(request.Params!, cancellationToken);
                    router._isInBackground &= answer.IsError == true;
                    return answer;
                }
                var result = await base.InvokeAsync(request, cancellationToken);
                // From now on the agent means the stage that it opened here.
                router._isInBackground |= ProtocolTool.Name == StageTools.OpenTool && result.IsError != true;
                return result;
            }
            catch (Exception exception) when (exception is ToolException or McpException or IOException)
            {
                var reason = window == null || exception is ToolException
                    ? exception.Message
                    : await router.ExplainAsync(window, exception);
                return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = reason }] };
            }
        }
    }
}
