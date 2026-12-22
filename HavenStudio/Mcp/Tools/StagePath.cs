using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Mcp.Tools;

/// <summary>
/// How agents name the files of a stage: relative to its folder, and with "::" between an archive and a file in it, for
/// example "n001a.geom" or "cache.dar::crate.mdn".
/// </summary>
internal static class StagePath
{
    public const string Description =
        "Paths are relative to the folder of the stage. A file in an archive is written as cache.dar::crate.mdn.";
    private const string Separator = "::";

    public static bool IsArchive(string name) => Path.GetExtension(name).ToLowerInvariant() is ".dar" or ".qar";

    public static string Write(OpenStage stage, WorkspacePath path)
    {
        var file = stage.Files.GetRelativePath(path.PhysicalPath).Replace('\\', '/');
        return path.IsArchiveEntry ? $"{file}{Separator}{path.ArchiveEntryName}" : file;
    }

    /// <summary>Reads a path. The file does not have to exist.</summary>
    public static WorkspacePath Read(OpenStage stage, string text)
    {
        var parts = text.Trim().Split(Separator, 2);
        var file = Path.GetFullPath(parts[0].Replace('\\', '/'), stage.Files.RootPath);
        if (parts[0].Length == 0 || !stage.Files.Contains(file) || stage.Files.Folders.Contains(file))
        {
            throw new ToolException($"\"{text}\" is not a file in the folder of {stage.Name}. {Description}");
        }
        if (parts.Length == 2 && (!IsArchive(file) || parts[1].Length == 0))
        {
            throw new ToolException($"\"{text}\" is not a file in an archive. {Description}");
        }
        file = stage.Files.GetPhysicalPath(stage.Files.GetRelativePath(file));
        var path = parts.Length == 2 ? WorkspacePath.ArchiveEntry(file, parts[1]) : WorkspacePath.Physical(file);
        // On Windows a name in other capitals is the same file.
        return stage.Files.Snapshot!.Files
            .Select(known => known.Path)
            .FirstOrDefault(known => known.ToString().Equals(path.ToString(), StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    /// <summary>Finds files that exist, by their path, by their name alone, or with * for any part of it.</summary>
    public static IReadOnlyList<WorkspaceFile> Find(OpenStage stage, IReadOnlyList<string> texts)
    {
        var files = stage.Files.Snapshot!.Files;
        var found = new List<WorkspaceFile>();
        foreach (var text in texts.Select(text => text.Trim()))
        {
            var pattern = text.Replace('\\', '/');
            var matches = pattern.Contains('*')
                ? files.Where(file => FileSystemName.MatchesSimpleExpression(pattern, Write(stage, file.Path))).ToArray()
                : FindOne(pattern);
            if (matches.Length == 0)
            {
                throw new ToolException($"{stage.Name} has no file {text}. Use list_files to find it.");
            }
            found.AddRange(matches);
        }
        return found.DistinctBy(file => file.Path).ToArray();

        WorkspaceFile[] FindOne(string text)
        {
            if (files.FirstOrDefault(file => Write(stage, file.Path).Equals(text, StringComparison.OrdinalIgnoreCase) ||
                                             file.Path.ToString().Equals(text, StringComparison.OrdinalIgnoreCase)) is { } exact)
            {
                return [exact];
            }
            var named = files.Where(file => file.Name.Equals(text, StringComparison.OrdinalIgnoreCase)).ToArray();
            return named.Length <= 1 ? named : throw new ToolException(
                $"{named.Length} files are named {text}: {string.Join(", ", named.Take(5).Select(file => Write(stage, file.Path)))}. Pass the path of the one you mean.");
        }
    }

    /// <summary>Checks a place outside of the stage that an agent wants to write to.</summary>
    public static string ReadOutput(MapSession session, string path, string name)
    {
        if (!Path.IsPathFullyQualified(path.Trim()))
        {
            throw new ToolException($"{name} needs a full path.");
        }
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
        string?[] forbidden = [.. session.Stage.Files.Folders, session.Library.Index?.Root];
        if (forbidden.OfType<string>().FirstOrDefault(root =>
                full == root || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) is { } folder)
        {
            throw new ToolException($"{full} is in {folder}, which the game reads. Export to another folder, and use write_files to change the stage.");
        }
        return full;
    }

    public static string ReadInput(string path)
    {
        var full = Path.IsPathFullyQualified(path.Trim())
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()))
            : throw new ToolException($"\"{path}\" is not a full path.");
        return File.Exists(full) || Directory.Exists(full) ? full : throw new ToolException($"{full} does not exist.");
    }
}
