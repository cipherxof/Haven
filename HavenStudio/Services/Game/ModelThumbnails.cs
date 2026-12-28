using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using HavenStudio.Extensions;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Services.Game;

/// <summary>
/// Pictures of the game's models. They are drawn one after another in the background and stored, because reading the
/// archives of a stage takes a while.
/// </summary>
public sealed class ModelThumbnails : IDisposable
{
    public const int Width = 288;
    public const int Height = 216;

    /// <summary>Part of the file names. A new number replaces the stored pictures.</summary>
    private const int Version = 3;
    private const int Samples = 2;
    private const int OpenStageLimit = 3;
    private const int PictureLimit = 12;
    private const int BitmapLimit = 240;
    private const int StoredLimit = 4000;
    private static readonly TimeSpan IdleTime = TimeSpan.FromSeconds(30);

    private static readonly ILogger Log = Serilog.Log.ForContext<ModelThumbnails>();

    private readonly string _folder;
    private readonly Func<GameStage?> _sharedStage;
    private readonly Func<IWorkspaceCatalog?> _openStage;
    private readonly object _lock = new();
    private readonly List<Request> _requests = [];
    private readonly SemaphoreSlim _requested = new(0);
    // These belong to the worker.
    private readonly List<(GameStage Stage, IWorkspaceCatalog Catalog, MdnTextureResolver Textures)> _stages = [];
    private readonly List<(string Key, ModelPicture? Picture)> _pictures = [];
    private MdnTextureResolver _unsavedTextures = new();
    private readonly ConcurrentDictionary<string, Bitmap?> _bitmaps = new();
    private readonly ConcurrentDictionary<string, ModelFacts> _facts = new();
    private readonly ConcurrentQueue<string> _bitmapOrder = new();
    private readonly CancellationTokenSource _lifetime = new();
    private bool _isWorking;
    private bool _isPruned;

    /// <param name="sharedStage">Gives the stage with the textures that models of other stages can use as well.</param>
    /// <param name="openStage">Gives the stage that can have models which are not on the disk yet.</param>
    public ModelThumbnails(Func<GameStage?> sharedStage, Func<IWorkspaceCatalog?> openStage)
        : this(AppPaths.Thumbnails, sharedStage, openStage)
    {
    }

    public ModelThumbnails(
        string folder, Func<GameStage?>? sharedStage = null, Func<IWorkspaceCatalog?>? openStage = null)
    {
        _folder = folder;
        _sharedStage = sharedStage ?? (() => null);
        _openStage = openStage ?? (() => null);
    }

    /// <summary>Gives a picture that was shown before, without waiting.</summary>
    public bool TryGet(GamePrefabSource source, out Bitmap? bitmap) => _bitmaps.TryGetValue(GetKey(source), out bitmap);

    /// <summary>The size and polygons of a model. They are known once its picture is.</summary>
    public ModelFacts? GetFacts(GamePrefabSource source) => _facts.GetValueOrDefault(GetKey(source));

    /// <summary>The picture of a model, or null when it cannot be drawn.</summary>
    public Task<Bitmap?> GetAsync(GamePrefabSource source, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var key = GetKey(source);
            if (_bitmaps.TryGetValue(key, out var known))
            {
                return known;
            }
            // The next edit of an unsaved model gives it another picture, so there is no use in storing it.
            var file = FindUnsaved(source) == null ? Path.Combine(_folder, key + ".png") : null;
            if (file != null && TryLoad(file) is var (stored, facts))
            {
                _facts[key] = facts;
                return Remember(key, stored);
            }
            if (await RequestAsync(source, key, cancellationToken) is not { } picture)
            {
                return Remember(key, null);
            }
            _facts[key] = picture.Facts;
            var bitmap = CreateBitmap(picture.Draw(ModelPicture.DefaultYaw, Width, Height, Samples), Width, Height);
            if (file != null)
            {
                Store(bitmap, picture.Facts, file);
            }
            return Remember(key, bitmap);
        }, cancellationToken);

    /// <summary>The model itself, to show it from other sides.</summary>
    public Task<ModelPicture?> GetPictureAsync(GamePrefabSource source, CancellationToken cancellationToken = default) =>
        Task.Run(() => RequestAsync(source, GetKey(source), cancellationToken), cancellationToken);

    public static WriteableBitmap CreateBitmap(byte[] pixels, int width, int height)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        Fill(bitmap, pixels);
        return bitmap;
    }

    public static void Fill(WriteableBitmap bitmap, byte[] pixels)
    {
        using var buffer = bitmap.Lock();
        var stride = bitmap.PixelSize.Width * 4;
        for (var row = 0; row < bitmap.PixelSize.Height; row++)
        {
            Marshal.Copy(pixels, row * stride, buffer.Address + row * buffer.RowBytes, stride);
        }
    }

    private Task<ModelPicture?> RequestAsync(GamePrefabSource source, string key, CancellationToken cancellationToken)
    {
        var request = new Request(source, key, cancellationToken);
        lock (_lock)
        {
            _requests.Add(request);
            if (!_isWorking)
            {
                _isWorking = true;
                _ = Task.Run(WorkAsync);
            }
        }
        _requested.Release();
        return request.Result.Task;
    }

    private async Task WorkAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            if (TakeRequest() is { } request)
            {
                try
                {
                    request.Result.TrySetResult(await ReadAsync(request));
                }
                catch (OperationCanceledException)
                {
                    request.Result.TrySetCanceled();
                }
                catch (Exception exception)
                {
                    // Damaged and unknown files only lack a picture.
                    Log.Warning(exception, "No preview for {ModelPath}", request.Source.Path);
                    request.Result.TrySetResult(null);
                }
                continue;
            }

            // Stages hold all of their textures, so they are closed when nobody looks at models any more.
            try
            {
                if (await _requested.WaitAsync(IdleTime, _lifetime.Token))
                {
                    continue;
                }
            }
            catch (OperationCanceledException)
            {
            }
            lock (_lock)
            {
                if (_requests.Count > 0 && !_lifetime.IsCancellationRequested)
                {
                    continue;
                }
                _isWorking = false;
            }
            _stages.Clear();
            _pictures.Clear();
            _unsavedTextures = new MdnTextureResolver();
            return;
        }
    }

    /// <summary>The newest request belongs to what is on screen now. Models of an open stage are quicker, so they go first.</summary>
    private Request? TakeRequest()
    {
        lock (_lock)
        {
            foreach (var cancelled in _requests.Where(request => request.Token.IsCancellationRequested))
            {
                cancelled.Result.TrySetCanceled();
            }
            _requests.RemoveAll(request => request.Token.IsCancellationRequested);
            var next = _requests.FindLastIndex(request => _stages.Any(open => open.Stage == request.Source.Stage));
            if (next < 0)
            {
                next = _requests.Count - 1;
            }
            if (next < 0)
            {
                return null;
            }
            var request = _requests[next];
            _requests.RemoveAt(next);
            return request;
        }
    }

    private async Task<ModelPicture?> ReadAsync(Request request)
    {
        var known = _pictures.FindIndex(entry => entry.Key == request.Key);
        if (known >= 0)
        {
            return _pictures[known].Picture;
        }

        var stage = FindUnsaved(request.Source) is { } unsaved
            ? (Catalog: unsaved, Textures: _unsavedTextures)
            : await OpenAsync(request.Source.Stage);
        using var stream = stage.Catalog.OpenRead(request.Source.Path);
        var document = MdnFile.Read(stream);
        stage.Textures.TryResolveAll(document, stage.Catalog, out var textures);
        if (_sharedStage() is { } sharedStage && sharedStage.Folder != request.Source.Stage.Folder &&
            document.Textures.Any(texture => !textures.ContainsKey(unchecked((uint)texture.NameHash))))
        {
            var shared = await OpenAsync(sharedStage);
            shared.Textures.TryResolveAll(document, shared.Catalog, out var others);
            foreach (var (hash, texture) in others)
            {
                textures.TryAdd(hash, texture);
            }
        }
        var picture = ModelPicture.Create(document, textures);
        _pictures.Insert(0, (request.Key, picture));
        if (_pictures.Count > PictureLimit)
        {
            _pictures.RemoveAt(PictureLimit);
        }
        return picture;
    }

    /// <summary>The open stage, when a model was changed there and is not saved yet.</summary>
    private IWorkspaceCatalog? FindUnsaved(GamePrefabSource source) =>
        _openStage() is { Snapshot: { } files } stage &&
        files.TryGetFile(source.Path, out var file) && file.Revision > 0
            ? stage
            : null;

    private async Task<(IWorkspaceCatalog Catalog, MdnTextureResolver Textures)> OpenAsync(GameStage stage)
    {
        var endianness = EndianBinaryReader.DefaultEndianness;
        var open = _stages.Find(open => open.Stage == stage && open.Catalog.Endianness == endianness);
        if (open.Catalog == null)
        {
            var catalog = new WorkspaceCatalog(stage.Folder, endianness);
            await catalog.ScanAsync(_lifetime.Token);
            open = (stage, catalog, new MdnTextureResolver());
            lock (_lock)
            {
                _stages.Insert(0, open);
                if (_stages.Count > OpenStageLimit)
                {
                    _stages.RemoveAt(OpenStageLimit);
                }
            }
        }
        return (open.Catalog, open.Textures);
    }

    private Bitmap? Remember(string key, Bitmap? bitmap)
    {
        if (_bitmaps.TryAdd(key, bitmap))
        {
            _bitmapOrder.Enqueue(key);
            // Pictures that are still on screen stay alive through their controls.
            while (_bitmapOrder.Count > BitmapLimit && _bitmapOrder.TryDequeue(out var oldest))
            {
                _bitmaps.TryRemove(oldest, out _);
            }
        }
        return bitmap;
    }

    private string GetKey(GamePrefabSource source)
    {
        var changed = File.GetLastWriteTimeUtc(source.Path.PhysicalPath).Ticks;
        var id = $"{Version}|{EndianBinaryReader.DefaultEndianness}|{source.Path}|{source.Length}|{changed}|{_sharedStage()?.Folder}";
        if (FindUnsaved(source) is { } stage)
        {
            // Its textures can change without the model.
            id += $"|{RuntimeHelpers.GetHashCode(stage)}|{stage.Snapshot!.Files.Max(file => file.Revision)}";
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32];
    }

    /// <summary>The size and polygons are in a text file beside the picture.</summary>
    private static string GetFactsFile(string file) => Path.ChangeExtension(file, ".txt");

    /// <returns>Null also for a picture from before the size was stored. It is drawn again.</returns>
    private static (Bitmap Bitmap, ModelFacts Facts)? TryLoad(string file)
    {
        try
        {
            return File.Exists(file) && File.Exists(GetFactsFile(file)) &&
                   ModelFacts.Parse(File.ReadAllText(GetFactsFile(file))) is { } facts
                ? (new Bitmap(file), facts)
                : null;
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Failed to load a stored preview");
            return null;
        }
    }

    private void Store(Bitmap bitmap, ModelFacts facts, string file)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            var temporary = $"{file}.{Guid.NewGuid():N}.tmp";
            bitmap.Save(temporary);
            File.WriteAllText(GetFactsFile(file), facts.Serialize());
            File.Move(temporary, file, overwrite: true);
            Prune();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Without it the picture is drawn again next time.
            Log.Warning(exception, "Failed to store a preview");
        }
    }

    /// <summary>Deletes the oldest pictures once per run.</summary>
    private void Prune()
    {
        lock (_lock)
        {
            if (_isPruned)
            {
                return;
            }
            _isPruned = true;
        }
        foreach (var file in new DirectoryInfo(_folder).GetFiles("*.png")
                     .OrderByDescending(file => file.LastWriteTimeUtc)
                     .Skip(StoredLimit))
        {
            file.Delete();
            File.Delete(GetFactsFile(file.FullName));
        }
    }

    public void Dispose() => _lifetime.Cancel();

    private sealed record Request(GamePrefabSource Source, string Key, CancellationToken Token)
    {
        public TaskCompletionSource<ModelPicture?> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
