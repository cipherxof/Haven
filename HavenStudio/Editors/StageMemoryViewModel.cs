using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>One of the two bars in the status bar.</summary>
/// <param name="Value">How full it is. More than 1 is over the limit.</param>
public sealed record MemoryBar(string Text, double Value, MemoryLevel Level, string Details)
{
    public bool IsCaution => Level == MemoryLevel.Caution;
    public bool IsDanger => Level == MemoryLevel.Danger;
}

/// <summary>Shows what the files of the open map need of the memory of the PS3.</summary>
public sealed class StageMemoryViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<StageMemoryViewModel>();

    private readonly StageMemoryReader _reader = new();
    private WorkspaceSnapshot? _shown;
    private CancellationTokenSource? _reading;

    public MemoryBar? Video { get; private set; }
    public MemoryBar? Main { get; private set; }
    public bool HasBars => Video != null;
    /// <summary>Why there are no bars. Empty when there are some, and when the open stage is not a map.</summary>
    public string Problem { get; private set; } = string.Empty;
    public bool HasProblem => Problem.Length > 0;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Reads the stage when its files changed since the last call.</summary>
    public async Task ShowAsync(IWorkspaceCatalog stage)
    {
        if (stage.Snapshot is not { } snapshot || snapshot == _shown)
        {
            return;
        }
        if (snapshot.RootPath != _shown?.RootPath)
        {
            Clear();
        }
        _shown = snapshot;
        _reading?.Cancel();
        if (!snapshot.WithExtension(".geom").Any())
        {
            return;
        }

        using var reading = _reading = new CancellationTokenSource();
        var token = reading.Token;
        try
        {
            var memory = await Task.Run(() => _reader.Read(stage, token), token);
            token.ThrowIfCancellationRequested();
            Publish(memory, stage.Endianness, "This stage has no data.cnf, which lists the files that the game loads.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer call shows its own state.
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to add up the memory of {Stage}", snapshot.RootPath);
            if (!token.IsCancellationRequested)
            {
                Publish(null, stage.Endianness, $"A file could not be read: {exception.Message}");
            }
        }
        finally
        {
            if (_reading == reading)
            {
                _reading = null;
            }
        }
    }

    public void Clear()
    {
        _reading?.Cancel();
        _shown = null;
        Publish(null, default, string.Empty);
    }

    public void Dispose() => _reading?.Cancel();

    private void Publish(StageMemory? memory, Endianness byteOrder, string problem)
    {
        var note = byteOrder == Endianness.Little
            ? "\n\nThis is what the stage needs on the PS3. Both versions play together, so it has to fit there."
            : string.Empty;
        Video = memory == null ? null : CreateBar(memory.Video,
            "Video memory: the textures of this stage.\n\n" +
            "The limit is Hazard House, which has the most textures of all maps that came with MGO2." + note);
        Main = memory == null ? null : CreateBar(memory.Main,
            "Main memory: the models, collision, scripts and other files of this stage.\n\n" +
            "The limit is Gronznyj Grad, which has the most of them of all maps that came with MGO2." + note);
        Problem = memory == null ? problem : string.Empty;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private static MemoryBar CreateBar(MemoryUse use, string details) => new(
        $"{ToMegabytes(use.Used)} / {ToMegabytes(use.Limit)} MB", use.Share, use.Level, details);

    private static string ToMegabytes(long bytes) =>
        ((double)bytes / StageMemory.Megabyte).ToString("0.0", CultureInfo.InvariantCulture);
}
