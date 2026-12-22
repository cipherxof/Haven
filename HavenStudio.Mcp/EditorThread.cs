using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

namespace HavenStudio.Mcp;

/// <summary>The thread that the editors of Haven run on when there is no window.</summary>
public sealed class EditorThread : IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    private EditorThread()
    {
    }

    public static EditorThread Start()
    {
        var editor = new EditorThread();
        var ready = new TaskCompletionSource();
        new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<Application>()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions())
                    .SetupWithoutStarting();
                ready.SetResult();
            }
            catch (Exception exception)
            {
                ready.SetException(exception);
                return;
            }
            Dispatcher.UIThread.MainLoop(editor._stop.Token);
        })
        {
            IsBackground = true,
            Name = "Editor"
        }.Start();
        ready.Task.GetAwaiter().GetResult();
        return editor;
    }

    public void Dispose() => _stop.Cancel();
}
