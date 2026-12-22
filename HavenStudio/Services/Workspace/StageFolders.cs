using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Dlt;
using Serilog;

namespace HavenStudio.Services.Workspace;

/// <summary>
/// The folders with the files of a stage. MGO2 has two for most stages: its updates leave the files in o/stage as they
/// are and put new ones in o/dl/p/stage. The game puts both together, and so does Haven. Other stages have one folder.
/// </summary>
public sealed class StageFolders
{
    private const string StagesName = "stage";
    private const string UpdateListName = ".p";

    private static readonly ILogger Log = Serilog.Log.ForContext<StageFolders>();
    private static readonly char Separator = Path.DirectorySeparatorChar;
    private static readonly string UpdatesFolder = $"{Separator}dl{Separator}p";

    private readonly string _released;
    private readonly string? _updated;
    private readonly Lazy<IReadOnlySet<string>?> _updatedFiles;

    private StageFolders(string released, string? updated)
    {
        _released = released;
        _updated = updated;
        _updatedFiles = new Lazy<IReadOnlySet<string>?>(ReadUpdatedFiles);
    }

    /// <summary>Finds the folders of a stage from any of them.</summary>
    public static StageFolders Find(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!StagesName.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), StringComparison.OrdinalIgnoreCase))
        {
            return new StageFolders(folder, null);
        }
        var released = ToReleased(folder);
        var updated = released != folder ? folder : released.Insert(FindStages(released), UpdatesFolder);
        return new StageFolders(released, Directory.Exists(updated) ? updated : null);
    }

    /// <summary>
    /// The folder that stands for the stage, whichever of them was opened. It stays the same when the other one is made
    /// later.
    /// </summary>
    public string Root => _updated ?? _released;

    /// <summary>All folders, <see cref="Root"/> first. The second one does not have to exist.</summary>
    public IReadOnlyList<string> All => _updated == null ? [_released] : [_updated, _released];

    public bool Contains(string path) => All.Any(folder => IsInside(path, folder));

    /// <summary>The path of a file as if all files were in one folder.</summary>
    public string GetRelativePath(string path) =>
        Path.GetRelativePath(_updated != null && IsInside(path, _updated) ? _updated : _released, path);

    /// <summary>Every place where a file can be. The game uses the first one that exists.</summary>
    public IReadOnlyList<string> GetCopies(string relativePath)
    {
        var released = Path.GetFullPath(relativePath, _released);
        if (_updated == null)
        {
            return [released];
        }
        var updated = Path.GetFullPath(relativePath, _updated);
        return _updatedFiles.Value?.Contains(GetListedName(relativePath)) == false ? [released, updated] : [updated, released];
    }

    /// <summary>
    /// Where the game looks for a file that it does not have yet. It would ignore one beside the updated files, because
    /// the list of the updates does not name it.
    /// </summary>
    public string GetNewPath(string relativePath) => Path.GetFullPath(
        relativePath,
        _updated != null && _updatedFiles.Value?.Contains(GetListedName(relativePath)) == true ? _updated : _released);

    /// <summary>The path that a file or folder of an update has in the release. Other paths stay as they are.</summary>
    public static string ToReleased(string path)
    {
        var stages = FindStages(path);
        return stages >= 0 && path[..stages].EndsWith(UpdatesFolder, StringComparison.OrdinalIgnoreCase)
            ? path.Remove(stages - UpdatesFolder.Length, UpdatesFolder.Length)
            : path;
    }

    /// <summary>
    /// Where the other halves of the stages are, for a folder that only has the released or only the updated ones. Null
    /// when it can have both.
    /// </summary>
    public static string? FindOtherHalf(string folder)
    {
        var stages = FindStages(folder);
        if (stages >= 0)
        {
            var released = ToReleased(folder);
            return released != folder ? released : folder.Insert(stages, UpdatesFolder);
        }
        return new[] { UpdatesFolder, Path.GetDirectoryName(UpdatesFolder)! }
            .Where(end => folder.EndsWith(end, StringComparison.OrdinalIgnoreCase))
            .Select(end => $"{folder[..^end.Length]}{Separator}{StagesName}")
            .FirstOrDefault();
    }

    public static bool IsInside(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
               !relative.StartsWith($"..{Separator}", StringComparison.Ordinal);
    }

    /// <summary>Where the folder of all stages begins in a path, with the separator before it.</summary>
    private static int FindStages(string path) =>
        (path + Separator).LastIndexOf($"{Separator}{StagesName}{Separator}", StringComparison.OrdinalIgnoreCase);

    private string GetListedName(string relativePath) =>
        Path.Combine(_released[(FindStages(_released) + 1)..], relativePath).Replace('\\', '/');

    /// <summary>What the update list names, or null without a list. Then the game uses every updated file.</summary>
    private IReadOnlySet<string>? ReadUpdatedFiles()
    {
        var path = Path.Combine(_released[..FindStages(_released)], "dl", UpdateListName);
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return UpdateList.Read(File.ReadAllBytes(path));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "Failed to read {UpdateList}, so every updated file is used", path);
            return null;
        }
    }
}
