using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ModelContextProtocol.Server;
using Serilog;

namespace HavenStudio.Mcp;

/// <summary>Lets agents of the same user work in a window of Haven.</summary>
public sealed class WindowHost : IDisposable
{
    private readonly MainWindowViewModel _window;
    private readonly WindowRegistration _registration;
    private readonly EditorQueue _queue = new();
    private readonly CancellationTokenSource _stop = new();

    private WindowHost(MainWindowViewModel window, WindowRegistration registration)
    {
        _window = window;
        _registration = registration;
    }

    public static WindowHost Start(MainWindowViewModel window, string? folder = null)
    {
        var host = new WindowHost(window, WindowRegistration.Create(folder));
        try
        {
            // An agent that finds the window can connect at once.
            var first = host._registration.CreateServer();
            _ = Task.Run(() => host.AcceptAsync(first));
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    public void MarkAsUsed()
    {
        try
        {
            _registration.MarkAsUsed();
        }
        catch (IOException exception)
        {
            Log.Warning(exception, "Agents may choose another window than the last one");
        }
    }

    private async Task AcceptAsync(NamedPipeServerStream pipe)
    {
        try
        {
            while (true)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(_stop.Token);
                }
                catch (Exception exception)
                {
                    await pipe.DisposeAsync();
                    if (exception is not (IOException or UnauthorizedAccessException))
                    {
                        throw;
                    }
                    Log.Warning(exception, "An agent could not connect");
                    pipe = _registration.CreateServer();
                    continue;
                }
                var connected = pipe;
                pipe = _registration.CreateServer();
                _ = ServeAsync(connected);
            }
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Agents cannot connect to this window any more");
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        MapSession? session = null;
        try
        {
            session = await Dispatcher.UIThread.InvokeAsync(() => new MapSession(_window));
            await using var server = McpServer.Create(new StreamServerTransport(pipe, pipe), ToolSet.CreateOptions(session, _queue));
            await server.RunAsync(_stop.Token);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // The agent or the window went away.
        }
        catch (Exception exception)
        {
            Log.Error(exception, "The connection to an agent broke");
        }
        finally
        {
            await pipe.DisposeAsync();
            if (session != null)
            {
                await Dispatcher.UIThread.InvokeAsync(session.Dispose);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _registration.Dispose();
        }
        catch (IOException exception)
        {
            Log.Warning(exception, "The window could not be removed from the list for agents");
        }
    }
}
