using System.Collections.Concurrent;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Runs async code with every continuation on one thread, as the application's UI thread does.</summary>
internal sealed class SingleThreadPump : SynchronizationContext
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

    public static void Run(Func<Task> body)
    {
        var previous = Current;
        var pump = new SingleThreadPump();
        SetSynchronizationContext(pump);
        try
        {
            var task = body();
            task.ContinueWith(_ => pump._queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (callback, state) in pump._queue.GetConsumingEnumerable())
            {
                callback(state);
            }
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _queue.Add((d, state));
        }
        catch (InvalidOperationException)
        {
            // Work that outlives the test has nowhere to run.
        }
    }
}
