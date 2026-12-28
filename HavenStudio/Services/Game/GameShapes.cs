using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Mdn;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using OpenTK.Mathematics;
using Serilog;

namespace HavenStudio.Services.Game;

/// <summary>The collision that the stages of the game have around a model, in the space of the model.</summary>
/// <param name="Alike">How many copies of the model have it.</param>
public sealed record GameShape(GeoShape Shape, int Alike);

/// <summary>
/// The shapes that the makers of the game put around objects, see <see cref="ObjectShape"/>. Finding them takes a while,
/// so what a stage has is stored, and only stages that changed are read again.
/// </summary>
public sealed class GameShapes
{
    /// <summary>Stages are read completely, so more at once would need much memory.</summary>
    private const int Readers = 4;

    /// <summary>Copies of a model are compared with each other. More of them do not change the result.</summary>
    private const int CopiesPerStage = 16;
    private const int CopiesPerModel = 48;

    /// <summary>Smaller things are not in the way, and larger ones are parts of the stage with their own collision.</summary>
    private const float SmallestObject = 300;
    private const float LargestObject = 13000;

    private const string ScriptExtension = ".gcx";
    private const string CollisionExtension = ".geom";
    private const string ModelExtension = ".mdn";

    private static readonly ILogger Log = Serilog.Log.ForContext<GameShapes>();

    private readonly IReadOnlyList<StageShapes> _stages;

    private GameShapes(IReadOnlyList<StageShapes> stages)
    {
        _stages = stages;
    }

    /// <summary>Reads the stages of a game, taking those that did not change from an earlier list.</summary>
    public static async Task<GameShapes> ReadAsync(
        GameIndex index,
        GameShapes? earlier,
        Endianness endianness,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        var known = earlier?._stages.ToDictionary(stage => stage.Folder, StringComparer.Ordinal) ?? [];
        using var shared = new SharedModels(index.SharedStage, endianness);
        var found = new ConcurrentBag<StageShapes>();
        await Parallel.ForEachAsync(
            FindStages(index),
            new ParallelOptions { MaxDegreeOfParallelism = Readers, CancellationToken = cancellationToken },
            async (stage, token) => found.Add(
                known.TryGetValue(stage.Folder, out var old) && old.Stamp == stage.Stamp
                    ? old
                    : stage with { Shapes = await ReadStageAsync(Path.Combine(index.Root, stage.Folder), endianness, shared, token) }));
        return new GameShapes(found.OrderBy(stage => stage.Folder, StringComparer.Ordinal).ToArray());
    }

    /// <summary>The shape of every model that has one.</summary>
    public IReadOnlyDictionary<uint, GameShape> Choose()
    {
        var result = new Dictionary<uint, GameShape>();
        foreach (var copies in _stages.SelectMany(stage => stage.Shapes).GroupBy(shape => shape.Model))
        {
            // The maps of the same game can be there twice, for example with and without an update.
            var different = copies.Take(CopiesPerModel).ToArray();
            if (ObjectShape.Choose(different.Select(copy => copy.ToShape()).ToArray(), different[0].ToSpace()) is { } chosen)
            {
                result[copies.Key] = new GameShape(chosen.Shape, chosen.Alike);
            }
        }
        return result;
    }

    public static GameShapes? Load(string cacheFile)
    {
        try
        {
            if (!File.Exists(cacheFile))
            {
                return null;
            }
            using var stream = new GZipStream(File.OpenRead(cacheFile), CompressionMode.Decompress);
            return JsonSerializer.Deserialize<StageShapes[]>(stream) is { } stages ? new GameShapes(stages) : null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to load the shapes of the game");
            return null;
        }
    }

    public void Save(string cacheFile)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            var temporary = cacheFile + ".tmp";
            using (var stream = new GZipStream(File.Create(temporary), CompressionLevel.Fastest))
            {
                JsonSerializer.Serialize(stream, _stages);
            }
            File.Move(temporary, cacheFile, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Without it everything is read again next time.
            Log.Warning(exception, "Failed to save the shapes of the game");
        }
    }

    /// <summary>The stages with a script and collision. Their shapes are not read yet.</summary>
    private static IEnumerable<StageShapes> FindStages(GameIndex index) => index.Files
        .Where(file => HasExtension(file.Path, ScriptExtension) || HasExtension(file.Path, CollisionExtension))
        .Where(index.IsUsed)
        .Select(file => (File: file, Stage: index.FindStage(Path.Combine(index.Root, file.Path))))
        .Where(found => found.Stage != null)
        .GroupBy(found => found.Stage!)
        .Where(files => files.Any(found => HasExtension(found.File.Path, ScriptExtension)) &&
                        files.Any(found => HasExtension(found.File.Path, CollisionExtension)))
        .Select(files => new StageShapes(
            Path.GetRelativePath(index.Root, files.Key.Folder),
            string.Join(' ', files.Select(found => $"{found.File.Length}:{found.File.Modified}")),
            []))
        .ToArray();

    private static bool HasExtension(string path, string extension) =>
        path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static async Task<IReadOnlyList<StoredShape>> ReadStageAsync(
        string folder, Endianness endianness, SharedModels shared, CancellationToken cancellationToken)
    {
        try
        {
            var catalog = new WorkspaceCatalog(folder, endianness);
            var files = await catalog.ScanAsync(cancellationToken);
            if (files.WithExtension(CollisionExtension).FirstOrDefault()?.Path is not { } collision ||
                files.WithExtension(ScriptExtension).FirstOrDefault()?.Path is not { } script)
            {
                return [];
            }
            using var geometry = new MemoryStream(catalog.ReadAllBytes(collision), writable: false);
            using var commands = catalog.OpenRead(script);
            return Find(
                new GeomFile(geometry, endianness),
                GcxFile.Read(commands),
                model => ReadBounds(catalog, files, model) ?? shared.ReadBounds(model),
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Stages of other games can differ in many ways. The others still help then.
            Log.Warning(exception, "Failed to find the shapes of objects in {Stage}", folder);
            return [];
        }
    }

    private static StoredShape[] Find(
        GeomFile geometry, Gcx script, Func<uint, MdnBounds?> readBounds, CancellationToken cancellationToken)
    {
        var polygons = GeomMeshExchange.ReadStaticPolygons(geometry)
            .OrderBy(polygon => polygon.Corners[0].X)
            .ToArray();
        var places = polygons.Select(polygon => polygon.Corners[0].X).ToArray();
        var spaces = new Dictionary<(uint, uint), ObjectSpace?>();
        var result = new List<StoredShape>();
        foreach (var placed in new GcxModelReferenceScanner()
                     .Scan(script, geometry, isMgs3: false, cancellationToken)
                     .PlacedModels
                     .DistinctBy(placed => (placed.ModelHash, placed.Position)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mesh = placed.CollisionReferenceHash.GetValueOrDefault();
            if (placed.ModelHash == 0 || placed.Position is not { } position)
            {
                continue;
            }
            if (!spaces.TryGetValue((placed.ModelHash, mesh), out var space))
            {
                spaces[(placed.ModelHash, mesh)] = space = ObjectSpace.Read(geometry, mesh) ?? ToSpace(readBounds(placed.ModelHash));
            }
            if (space == null || MathF.Max(space.Size.X, MathF.Max(space.Size.Y, space.Size.Z)) is < SmallestObject or > LargestObject)
            {
                continue;
            }
            // As far as a corner can be away.
            var reach = Vector3.ComponentMax(-space.Minimum, space.Maximum).Length + LargestObject / 4;
            var first = Array.BinarySearch(places, position.X - reach);
            var near = polygons
                .Skip(first < 0 ? ~first : first)
                .TakeWhile(polygon => polygon.Corners[0].X <= position.X + reach)
                .Where(polygon => MathF.Abs(polygon.Corners[0].Y - position.Y) <= reach &&
                                  MathF.Abs(polygon.Corners[0].Z - position.Z) <= reach);
            if (ObjectShape.Find(near, space, EulerRotation.ToMatrix(placed.Rotation ?? Vector3.Zero), position) is { } shape)
            {
                result.Add(StoredShape.From(placed.ModelHash, space, shape));
            }
        }
        return result.GroupBy(shape => shape.Model).SelectMany(copies => copies.Take(CopiesPerStage)).ToArray();
    }

    private static ObjectSpace? ToSpace(MdnBounds? bounds) => bounds == null ? null : new ObjectSpace(
        new Vector3(bounds.MinX, bounds.MinY, bounds.MinZ), new Vector3(bounds.MaxX, bounds.MaxY, bounds.MaxZ));

    private static MdnBounds? ReadBounds(WorkspaceCatalog catalog, WorkspaceSnapshot files, uint model)
    {
        var file = files.WithExtension(ModelExtension)
            .FirstOrDefault(file => Utils.String.HashFileName(Path.GetFileNameWithoutExtension(file.Name)) == model);
        if (file == null)
        {
            return null;
        }
        using var stream = catalog.OpenRead(file.Path);
        try
        {
            return Mdn.ReadBounds(stream);
        }
        catch (InvalidDataException exception)
        {
            Log.Warning(exception, "Failed to read the size of model {Model}", file.Path);
            return null;
        }
    }

    /// <summary>The models of the stage whose files every other stage can use.</summary>
    private sealed class SharedModels(GameStage? stage, Endianness endianness) : IDisposable
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<uint, MdnBounds?> _known = [];
        private (WorkspaceCatalog Catalog, WorkspaceSnapshot Files)? _opened;

        public MdnBounds? ReadBounds(uint model)
        {
            if (stage == null)
            {
                return null;
            }
            lock (_lock)
            {
                if (!_known.TryGetValue(model, out var bounds))
                {
                    if (_opened is not { } opened)
                    {
                        var catalog = new WorkspaceCatalog(stage.Folder, endianness);
                        _opened = opened = (catalog, catalog.ScanAsync().GetAwaiter().GetResult());
                    }
                    _known[model] = bounds = GameShapes.ReadBounds(opened.Catalog, opened.Files, model);
                }
                return bounds;
            }
        }

        public void Dispose() => _opened = null;
    }

    /// <param name="Folder">Relative to the game folder.</param>
    /// <param name="Stamp">Differs once the script or the collision was changed.</param>
    private sealed record StageShapes(string Folder, string Stamp, IReadOnlyList<StoredShape> Shapes);

    /// <param name="Minimum">The space of the model.</param>
    /// <param name="Maximum">See <paramref name="Minimum"/>.</param>
    private sealed record StoredShape(
        uint Model, float[] Minimum, float[] Maximum, bool StopsPlayers, bool StopsBullets, StoredPolygon[] Polygons)
    {
        public static StoredShape From(uint model, ObjectSpace space, GeoShape shape) => new(
            model,
            [space.Minimum.X, space.Minimum.Y, space.Minimum.Z],
            [space.Maximum.X, space.Maximum.Y, space.Maximum.Z],
            space.StopsPlayers,
            space.StopsBullets,
            shape.Polygons
                .Select(polygon => new StoredPolygon(
                    polygon.Corners.SelectMany(corner => new[] { corner.X, corner.Y, corner.Z }).ToArray(),
                    polygon.Attribute,
                    polygon.Surface.Material,
                    polygon.Surface.Colour))
                .ToArray());

        public ObjectSpace ToSpace() => new(ToVector(Minimum), ToVector(Maximum), StopsPlayers, StopsBullets);

        public GeoShape ToShape() => new(Polygons
            .Select(polygon => new GeoShapePolygon(
                polygon.Corners.Chunk(3).Select(ToVector).ToArray(),
                polygon.Attribute,
                new GeoSurface(polygon.Material, polygon.Colour)))
            .ToArray());

        private static Vector3 ToVector(float[] values) => new(values[0], values[1], values[2]);
    }

    private sealed record StoredPolygon(float[] Corners, ulong Attribute, uint Material, uint Colour);
}
