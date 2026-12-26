using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using HavenStudio.Formats.Gear;
using HavenStudio.Rendering;
using Serilog;

namespace HavenStudio.Services.Game;

/// <summary>What a picture of gear shows. Null is the piece without a color.</summary>
public sealed record GearView(GearPlace Place, GearPiece Piece, GearColor? Color);

/// <summary>Draws small pictures of gear in the background. The newest request comes first, because it is on screen.</summary>
public sealed class GearPictures(GearLibrary library) : IDisposable
{
    public const int Width = 144;
    public const int Height = 108;

    private const int Samples = 2;
    private const int PictureLimit = 600;
    /// <summary>How many pictures are made at the same time. The window needs some of the processor too.</summary>
    private static readonly int WorkerLimit = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    private static readonly ILogger Log = Serilog.Log.ForContext<GearPictures>();

    private readonly object _lock = new();
    private readonly List<(GearView View, TaskCompletionSource<Bitmap?> Result, CancellationToken Token)> _requests = [];
    private readonly Dictionary<GearView, Bitmap?> _pictures = [];
    private readonly Queue<GearView> _order = new();
    private readonly CancellationTokenSource _lifetime = new();
    private int _workers;

    public bool TryGet(GearView view, out Bitmap? picture)
    {
        lock (_lock)
        {
            return _pictures.TryGetValue(view, out picture);
        }
    }

    /// <summary>A small picture. Null when the game has no such model.</summary>
    public Task<Bitmap?> GetAsync(GearView view, CancellationToken cancellationToken)
    {
        var result = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _requests.Add((view, result, cancellationToken));
            if (_workers < WorkerLimit)
            {
                _workers++;
                _ = Task.Run(Work, CancellationToken.None);
            }
        }
        return result.Task;
    }

    /// <summary>The model itself, to show it large and from all sides.</summary>
    public Task<GearLook> ReadAsync(GearView view, CancellationToken cancellationToken) =>
        Task.Run(() => library.Read(view.Place, view.Piece, view.Color), cancellationToken);

    private void Work()
    {
        while (true)
        {
            GearView view;
            TaskCompletionSource<Bitmap?> result;
            lock (_lock)
            {
                foreach (var cancelled in _requests.Where(request => request.Token.IsCancellationRequested || _lifetime.IsCancellationRequested))
                {
                    cancelled.Result.TrySetCanceled();
                }
                _requests.RemoveAll(request => request.Token.IsCancellationRequested || _lifetime.IsCancellationRequested);
                if (_requests.Count == 0)
                {
                    _workers--;
                    return;
                }
                (view, result, _) = _requests[^1];
                _requests.RemoveAt(_requests.Count - 1);
                if (_pictures.TryGetValue(view, out var known))
                {
                    result.TrySetResult(known);
                    continue;
                }
            }
            Bitmap? picture = null;
            try
            {
                if (library.Read(view.Place, view.Piece, view.Color).Picture is { } model)
                {
                    picture = ModelThumbnails.CreateBitmap(model.Draw(ModelPicture.DefaultYaw, Width, Height, Samples), Width, Height);
                }
            }
            catch (Exception exception)
            {
                // A damaged model only lacks its picture.
                Log.Warning(exception, "No picture of the model {Model:X6}", view.Piece.Model);
            }
            lock (_lock)
            {
                if (_pictures.TryAdd(view, picture))
                {
                    _order.Enqueue(view);
                }
                while (_order.Count > PictureLimit)
                {
                    _pictures.Remove(_order.Dequeue());
                }
            }
            result.TrySetResult(picture);
        }
    }

    public void Dispose() => _lifetime.Cancel();
}
