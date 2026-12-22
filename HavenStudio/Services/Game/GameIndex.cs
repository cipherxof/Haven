using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Formats;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Services.Game;

/// <summary>A folder of the game that can be opened in the editor.</summary>
/// <param name="Location">The folder that holds the stage, relative to the game folder.</param>
/// <param name="IsShared">The game keeps its files loaded, so every other stage can use them.</param>
public sealed record GameStage(string Name, string Folder, string Location, bool IsShared = false);

/// <param name="Path">Relative to the game folder.</param>
/// <param name="Entries">The files inside a DAR or QAR. Null for other files and for archives that are not read yet.</param>
public sealed record GameFile(
    string Path,
    long Length,
    long Modified,
    IReadOnlyList<ArchiveDirectoryEntry>? Entries = null);

/// <summary>
/// The names of all files of a game, including those inside archives. Listing the archives takes a while, so the
/// result is stored and only archives that changed are read again.
/// </summary>
public sealed class GameIndex
{
    private const int MaximumDepth = 16;
    private const int ArchiveReaders = 4;

    private static readonly ILogger Log = Serilog.Log.ForContext<GameIndex>();

    private const string ManifestName = "data.cnf";
    private const string ScriptExtension = ".gcx";
    private const string ArchiveExtension = ".dar";
    /// <summary>The section of a manifest with files that stay loaded in every stage.</summary>
    private const string SharedSection = ".resident";

    private static readonly HashSet<string> StageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".geom", ".qar", ".dar" };

    private readonly IReadOnlySet<string> _sharedFolders;

    /// <param name="sharedFolders">Folders of shared stages, relative to the game folder.</param>
    private GameIndex(string root, IReadOnlyList<GameFile> files, IReadOnlySet<string> sharedFolders)
    {
        Root = root;
        Files = files;
        _sharedFolders = sharedFolders;
        Stages = FindStages(root, files, sharedFolders);
        SharedStage = Stages.Where(stage => stage.IsShared).MaxBy(GetArchiveSize);
    }

    public string Root { get; }
    public IReadOnlyList<GameFile> Files { get; }
    public IReadOnlyList<GameStage> Stages { get; }

    /// <summary>The shared stage with the most data. The others only hold a few files that the game starts with.</summary>
    public GameStage? SharedStage { get; }

    /// <summary>The disc version of MGS4 packs its stages into files that the editor cannot read.</summary>
    public bool HasPackedStages => Files.Any(file =>
        Path.GetFileName(file.Path) is var name &&
        name.StartsWith("stage", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase));

    /// <summary>Lists the files of the game folder without looking into archives.</summary>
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

    /// <summary>Lists the archives, taking those that did not change from an earlier index.</summary>
    public GameIndex ReadArchives(
        GameIndex? earlier,
        Endianness endianness,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var known = (earlier?.Files ?? [])
            .Where(file => file.Entries != null)
            .ToDictionary(file => file.Path, StringComparer.Ordinal);
        var files = Files.ToArray();
        var pending = new List<int>();
        for (var index = 0; index < files.Length; index++)
        {
            var file = files[index];
            if (!ArchiveDirectory.IsArchive(Path.GetExtension(file.Path)))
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
            new ParallelOptions { MaxDegreeOfParallelism = ArchiveReaders, CancellationToken = cancellationToken },
            index =>
            {
                files[index] = files[index] with { Entries = ReadArchive(stageFiles, files[index].Path, endianness) };
                progress?.Report((double)Interlocked.Increment(ref done) / pending.Count);
            });
        return new GameIndex(Root, files, _sharedFolders);
    }

    private long GetArchiveSize(GameStage stage)
    {
        var folder = Path.GetRelativePath(Root, stage.Folder) + Path.DirectorySeparatorChar;
        return Files
            .Where(file => file.Path.StartsWith(folder, StringComparison.Ordinal) &&
                           file.Path.EndsWith(ArchiveExtension, StringComparison.OrdinalIgnoreCase))
            .Sum(file => file.Length);
    }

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
            // Without it the archives are listed again next time.
            Log.Warning(exception, "Failed to save the game index");
        }
    }

    /// <summary>
    /// A stage is a folder with a manifest or a script. Without those it is the topmost folder with a map or archives.
    /// </summary>
    private static List<GameStage> FindStages(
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
        return stages
            .Select(folder => folder.Length == 0
                ? new GameStage(Path.GetFileName(root), root, string.Empty)
                : new GameStage(
                    Path.GetFileName(folder),
                    Path.Combine(root, folder),
                    (Path.GetDirectoryName(folder) ?? string.Empty).Replace('\\', '/'),
                    sharedFolders.Contains(folder)))
            .OrderBy(stage => stage.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(stage => stage.Location, StringComparer.OrdinalIgnoreCase)
            .ToList();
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
