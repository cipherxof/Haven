using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace HavenStudio.Mcp;

/// <summary>Runs what agents do on the thread of the editors. Requests can arrive at the same time, but take turns.</summary>
public sealed class EditorQueue
{
    private readonly SemaphoreSlim _turn = new(1);

    public async Task<T> RunAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            return await Dispatcher.UIThread.InvokeAsync(action);
        }
        finally
        {
            _turn.Release();
        }
    }
}
