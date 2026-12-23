using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Services.Game;

/// <summary>A folder of the game that can be opened in the editor.</summary>
/// <param name="Folder">The folder to open. Files of the stage can also be in another one, see <see cref="StageFolders"/>.</param>
/// <param name="Location">The folder that holds the stage, relative to the game folder.</param>
/// <param name="IsShared">The game keeps its files loaded, so every other stage can use them.</param>
public sealed record GameStage(string Name, string Folder, string Location, bool IsShared = false);

/// <summary>How often a script places a model with a collision mesh.</summary>
public sealed record PlacedMesh(uint Model, uint Mesh, int Count);

/// <summary>A file of the game. The lists are null for other kinds of files, and until the file is read.</summary>
/// <param name="Path">Relative to the game folder.</param>
/// <param name="Entries">The files inside a DAR or QAR.</param>
/// <param name="Meshes">The collision meshes in a GEOM that objects can use.</param>
/// <param name="PlacedMeshes">The models that a script places with a collision mesh.</param>
public sealed record GameFile(
    string Path,
    long Length,
    long Modified,
    IReadOnlyList<ArchiveDirectoryEntry>? Entries = null,
    IReadOnlyList<uint>? Meshes = null,
    IReadOnlyList<PlacedMesh>? PlacedMeshes = null)
{
    internal bool IsRead => Entries != null || Meshes != null || PlacedMeshes != null;
}

/// <summary>
/// The names of all files of a game, including those inside archives, and what connects models with their collision.
/// Reading this takes a while, so the result is stored and only files that changed are read again.
/// </summary>
public sealed class GameIndex
{
    private const int MaximumDepth = 16;
    private const int Readers = 4;

    private static readonly ILogger Log = Serilog.Log.ForContext<GameIndex>();

    private const string ManifestName = "data.cnf";
    private const string ScriptExtension = ".gcx";
    private const string CollisionExtension = ".geom";
    private const string ArchiveExtension = ".dar";
    /// <summary>The section of a manifest with files that stay loaded in every stage.</summary>
    private const string SharedSection = ".resident";

    /// <summary>
    /// MGO2 has several shared stages and loads one of them. This is the one for its maps. Only Sneaking Mission and the
    /// lobby have others.
    /// </summary>
    private const string OnlineSharedStage = "r_sna01_n";

    private static readonly HashSet<string> StageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { CollisionExtension, ".qar", ".dar" };

    private readonly IReadOnlySet<string> _sharedFolders;
    private readonly Dictionary<string, (GameStage Stage, StageFolders Folders)> _stagesByFolder;
    private readonly Lazy<IReadOnlySet<GameStage>> _maps;
    private readonly GameStage? _onlineSharedStage;

    /// <param name="sharedFolders">Folders of shared stages, relative to the game folder.</param>
    private GameIndex(string root, IReadOnlyList<GameFile> files, IReadOnlySet<string> sharedFolders)
    {
        Root = root;
        Files = files;
        _sharedFolders = sharedFolders;
        _stagesByFolder = FindStages(root, files, sharedFolders);
        Stages = _stagesByFolder.Values
            .Select(found => found.Stage)
            .Distinct()
            .OrderBy(stage => stage.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(stage => stage.Location, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _maps = new Lazy<IReadOnlySet<GameStage>>(FindMaps);
        var shared = Stages.Where(stage => stage.IsShared).ToArray();
        // The disc of MGS4 has the stages of MGO2 in a folder of their own, and those of the story do not load this one.
        _onlineSharedStage = shared.FirstOrDefault(stage =>
            stage.Name.Equals(OnlineSharedStage, StringComparison.OrdinalIgnoreCase) &&
            shared.All(other => other.Location == stage.Location));
        SharedStage = _onlineSharedStage ?? shared.MaxBy(GetArchiveSize);
    }

    public string Root { get; }
    public IReadOnlyList<GameFile> Files { get; }
    public IReadOnlyList<GameStage> Stages { get; }

    /// <summary>
    /// The shared stage that maps use. Where that is not known, it is the one with the most data. The others only hold a
    /// few files that the game starts with.
    /// </summary>
    public GameStage? SharedStage { get; }

    /// <summary>
    /// Whether a model has to be in this stage for every map to be able to use it. Of several shared stages the game may
    /// load only one, so all of them count unless the one of the maps is known.
    /// </summary>
    public bool HasSharedModels(GameStage stage) =>
        stage.IsShared && (_onlineSharedStage == null || stage == _onlineSharedStage);

    /// <summary>The disc version of MGS4 packs its stages into files that the editor cannot read.</summary>
    public bool HasPackedStages => Files.Any(file =>
        Path.GetFileName(file.Path) is var name &&
        name.StartsWith("stage", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase));

    /// <summary>The stage that a file or folder belongs to.</summary>
    public GameStage? FindStage(string path) => Find(path)?.Stage;

    /// <summary>The stage with files in exactly this folder.</summary>
    public GameStage? GetStage(string folder) => _stagesByFolder.GetValueOrDefault(folder).Stage;

    /// <summary>
    /// False for menus, lobbies and the like, which have no collision. Until the archives of a stage are read, it counts
    /// as a map.
    /// </summary>
    public bool HasMap(GameStage stage) => _maps.Value.Contains(stage);

    /// <summary>False when a stage has the file twice and the game uses the other one.</summary>
    public bool IsUsed(GameFile file)
    {
        var path = Path.Combine(Root, file.Path);
        return Find(path) is not { Folders: var folders } ||
               folders.GetCopies(folders.GetRelativePath(path)).FirstOrDefault(File.Exists) == path;
    }

    private (GameStage Stage, StageFolders Folders)? Find(string path)
    {
        for (var folder = path; folder?.Length >= Root.Length; folder = Path.GetDirectoryName(folder))
        {
            if (_stagesByFolder.TryGetValue(folder, out var found))
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>Lists the files of the game folder without looking into them.</summary>
    public static GameIndex Scan(string root, CancellationToken cancellationToken = default)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            MaxRecursionDepth = MaximumDepth
        };
        var files = new List<GameFile>();
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            files.Add(new GameFile(Path.GetRelativePath(root, file.FullName), file.Length, file.LastWriteTimeUtc.Ticks));
        }
        files.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        return new GameIndex(root, files, FindSharedFolders(root, files, cancellationToken));
    }

    /// <summary>Reads archives, scripts and GEOMs, taking those that did not change from an earlier index.</summary>
    public GameIndex ReadContents(
        GameIndex? earlier,
        Endianness endianness,
        bool isMgs3 = false,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var known = (earlier?.Files ?? [])
            .Where(file => file.IsRead)
            .ToDictionary(file => file.Path, StringComparer.Ordinal);
        var files = Files.ToArray();
        var pending = new List<int>();
        for (var index = 0; index < files.Length; index++)
        {
            var file = files[index];
            if (!HasContents(file.Path))
            {
                continue;
            }
            if (known.TryGetValue(file.Path, out var old) && (old.Length, old.Modified) == (file.Length, file.Modified))
            {
                files[index] = old;
            }
            else
            {
                pending.Add(index);
            }
        }

        var stageFiles = new StageFiles();
        var done = 0;
        Parallel.ForEach(
            pending,
            new ParallelOptions { MaxDegreeOfParallelism = Readers, CancellationToken = cancellationToken },
            index =>
            {
                files[index] = Read(stageFiles, files[index], endianness, isMgs3, cancellationToken);
                progress?.Report((double)Interlocked.Increment(ref done) / pending.Count);
            });
        return new GameIndex(Root, files, _sharedFolders);
    }

    private HashSet<GameStage> FindMaps() => Files
        .Where(file => HasExtension(file.Path, CollisionExtension) ||
                       ArchiveDirectory.IsArchive(Path.GetExtension(file.Path)) &&
                       file.Entries?.Any(entry => HasExtension(entry.Name, CollisionExtension)) != false)
        .Select(file => FindStage(Path.Combine(Root, file.Path)))
        .OfType<GameStage>()
        .ToHashSet();

    private long GetArchiveSize(GameStage stage) => Files
        .Where(file => HasExtension(file.Path, ArchiveExtension) &&
                       FindStage(Path.Combine(Root, file.Path)) == stage && IsUsed(file))
        .Sum(file => file.Length);

    private static HashSet<string> FindSharedFolders(
        string root,
        IReadOnlyList<GameFile> files,
        CancellationToken cancellationToken)
    {
        var stageFiles = new StageFiles();
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files.Where(file => IsManifest(file.Path)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var reader = new StreamReader(stageFiles.OpenRead(Path.Combine(root, file.Path)), Encoding.Latin1);
                while (reader.ReadLine() is { } line)
                {
                    if (line.Trim() == SharedSection)
                    {
                        folders.Add(Path.GetDirectoryName(file.Path) ?? string.Empty);
                        break;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Its models are then copied like those of any other stage.
                Log.Warning(exception, "Failed to read manifest {ManifestPath}", file.Path);
            }
        }
        return folders;
    }

    private static bool IsManifest(string path) =>
        Path.GetFileName(path).Equals(ManifestName, StringComparison.OrdinalIgnoreCase);

    private static bool HasContents(string path) =>
        ArchiveDirectory.IsArchive(Path.GetExtension(path)) || HasExtension(path, CollisionExtension) || HasExtension(path, ScriptExtension);

    private static bool HasExtension(string path, string extension) =>
        path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private GameFile Read(
        StageFiles stageFiles,
        GameFile file,
        Endianness endianness,
        bool isMgs3,
        CancellationToken cancellationToken)
    {
        if (HasExtension(file.Path, CollisionExtension))
        {
            return file with { Meshes = ReadMeshes(stageFiles, file.Path, endianness) };
        }
        return HasExtension(file.Path, ScriptExtension)
            ? file with { PlacedMeshes = ReadPlacedMeshes(stageFiles, file.Path, isMgs3, cancellationToken) }
            : file with { Entries = ReadArchive(stageFiles, file.Path, endianness) };
    }

    private IReadOnlyList<uint> ReadMeshes(StageFiles stageFiles, string relativePath, Endianness endianness)
    {
        try
        {
            using var stream = stageFiles.OpenRead(Path.Combine(Root, relativePath));
            return GeomFile.ReadReferenceHashes(stream, endianness);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to list the collision meshes of {GeomPath}", relativePath);
            return [];
        }
    }

    private IReadOnlyList<PlacedMesh> ReadPlacedMeshes(
        StageFiles stageFiles,
        string relativePath,
        bool isMgs3,
        CancellationToken cancellationToken)
    {
        try
        {
            using var stream = stageFiles.OpenRead(Path.Combine(Root, relativePath));
            return new GcxModelReferenceScanner()
                .Scan(GcxFile.Read(stream), geometry: null, isMgs3, cancellationToken)
                .PlacedModels
                .Where(placed => placed.ModelHash != 0 && placed.CollisionReferenceHash is > 0)
                .CountBy(placed => (placed.ModelHash, placed.CollisionReferenceHash!.Value))
                .Select(group => new PlacedMesh(group.Key.ModelHash, group.Key.Value, group.Value))
                .ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Scripts of other games can differ in many ways. The names of the models still help then.
            Log.Warning(exception, "Failed to read the placed models of {ScriptPath}", relativePath);
            return [];
        }
    }

    private IReadOnlyList<ArchiveDirectoryEntry> ReadArchive(StageFiles stageFiles, string relativePath, Endianness endianness)
    {
        try
        {
            using var stream = stageFiles.OpenRead(Path.Combine(Root, relativePath));
            var extension = Path.GetExtension(relativePath);
            return ArchiveDirectory.TryRead(stream, extension, ArchiveByteOrder.Detect(stream, extension, endianness)) ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to list archive {ArchivePath}", relativePath);
            return [];
        }
    }

    public static GameIndex? Load(string root, string cacheFile)
    {
        try
        {
            if (!File.Exists(cacheFile))
            {
                return null;
            }
            using var stream = new GZipStream(File.OpenRead(cacheFile), CompressionMode.Decompress);
            return JsonSerializer.Deserialize<GameFile[]>(stream) is { } files
                ? new GameIndex(root, files, new HashSet<string>())
                : null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to load the game index");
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
                JsonSerializer.Serialize(stream, Files);
            }
            File.Move(temporary, cacheFile, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Without it everything is read again next time.
            Log.Warning(exception, "Failed to save the game index");
        }
    }

    /// <summary>
    /// A stage is a folder with a manifest or a script. Without those it is the topmost folder with a map or archives.
    /// </summary>
    /// <returns>The stages by their folders. A stage with files in two folders is there for both.</returns>
    private static Dictionary<string, (GameStage Stage, StageFolders Folders)> FindStages(
        string root,
        IReadOnlyList<GameFile> files,
        IReadOnlySet<string> sharedFolders)
    {
        var stages = FoldersOf(files.Where(file =>
            IsManifest(file.Path) ||
            file.Path.EndsWith(ScriptExtension, StringComparison.OrdinalIgnoreCase)));
        var others = FoldersOf(files.Where(file => StageExtensions.Contains(Path.GetExtension(file.Path))));
        stages.UnionWith(others
            .Where(folder => !Parents(folder).Any(parent => stages.Contains(parent) || others.Contains(parent)))
            .ToArray());
        var found = new Dictionary<string, (GameStage Stage, StageFolders Folders)>(StringComparer.Ordinal);
        foreach (var folder in stages)
        {
            var folders = StageFolders.Find(Path.Combine(root, folder));
            var stage = new GameStage(
                Path.GetFileName(folders.Root),
                folders.Root,
                (Path.GetDirectoryName(Path.GetRelativePath(root, folders.Root)) ?? string.Empty).Replace('\\', '/'),
                folders.All.Any(part => sharedFolders.Contains(Path.GetRelativePath(root, part))));
            foreach (var part in folders.All)
            {
                found[part] = (stage, folders);
            }
        }
        return found;
    }

    private static HashSet<string> FoldersOf(IEnumerable<GameFile> files) =>
        files.Select(file => Path.GetDirectoryName(file.Path) ?? string.Empty).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> Parents(string folder)
    {
        while (folder.Length > 0)
        {
            folder = Path.GetDirectoryName(folder) ?? string.Empty;
            yield return folder;
        }
    }
}
