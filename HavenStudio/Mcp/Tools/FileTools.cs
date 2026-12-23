using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dlz;
using HavenStudio.Services;
using HavenStudio.Services.Game;
using HavenStudio.Services.Workspace;
using ModelContextProtocol.Server;

namespace HavenStudio.Mcp.Tools;

public sealed class FileTools(MapSession session)
{
    private const string PackedTextures = ".dlz";
    private const string Textures = ".dld";

    [McpServerTool(Name = "list_files", Title = "List files", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the files of the stage, also those in its .dar and .qar archives. " + StagePath.Description)]
    public FileList ListFiles(
        [Description("Only files whose path contains this, for example \".txn\" or \"cache.dar\".")] string? text = null,
        [Description("Only files with changes that are not saved yet.")] bool unsaved = false,
        [Description("The most files to return, up to 500.")] int limit = 100)
    {
        var stage = session.Stage;
        var edited = stage.Files.UnsavedFiles.Concat(stage.GetEditedDocuments()).ToHashSet();
        var originals = stage.GetFilesWithOriginal();
        var found = Arguments.Take(stage.Files.Snapshot!.Files
            .Select(file => new FileItem(
                StagePath.Write(stage, file.Path),
                file.Length,
                edited.Contains(file.Path) ? true : null,
                !file.IsArchiveEntry && originals.Contains(file.Path.PhysicalPath) ? true : null))
            .Where(file => (!unsaved || file.Unsaved == true) && Arguments.Matches(text, file.Path)), limit);
        var deleted = edited
            .Where(path => !stage.Files.Snapshot.TryGetFile(path, out _))
            .Select(path => StagePath.Write(stage, path))
            .ToArray();
        return new FileList(found.Total, found.Items, deleted.Length == 0 ? null : deleted);
    }

    [McpServerTool(Name = "export_files", Title = "Copy files out of the stage", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Copies files of the stage to a folder, with the edits that are not saved yet, so that you can read or change them with other programs. write_files puts them back. " + StagePath.Description)]
    public async Task<ExportResult> ExportFiles(
        [Description("Paths or names of files. * stands for any text: \"*.txn\", \"cache.dar::*\".")] string[] files,
        [Description("The full path of the folder to write to. It must not be in the stage or the game.")] string folder,
        [Description("Writes archives as folders with their files, for example cache.dar/crate.mdn, and .dlz files as .dld, which is not compressed.")] bool unpack = false,
        [Description("Replaces files that are there already.")] bool overwrite = false)
    {
        var stage = session.Stage;
        var output = StagePath.ReadOutput(session, folder, "folder");
        var found = StagePath.Find(stage, files);
        if (unpack)
        {
            found = found
                .SelectMany(file => file.IsArchiveContainer ? stage.Files.Snapshot!.InArchive(file.Path.PhysicalPath) : [file])
                .DistinctBy(file => file.Path)
                .ToArray();
        }
        var byteOrder = stage.Files.Endianness;
        var targets = found
            .Select(file => (file.Path, Name: GetName(file.Path)))
            .ToArray();
        if (!overwrite && targets.FirstOrDefault(target => File.Exists(Path.Combine(output, target.Name))) is { Name: { } existing })
        {
            throw new ToolException($"{Path.Combine(output, existing)} exists already. Choose an empty folder, or pass overwrite.");
        }

        var edited = stage.GetEditedDocuments();
        var copies = edited.ToDictionary(path => path, stage.Read);
        await Task.Run(() => ArchiveDumpService.ExtractEntries(
            stage.Name,
            targets.Select(target => (target.Name, Read(target.Path))).ToArray(),
            output));
        var hidden = edited
            .Where(path => path.IsArchiveEntry && found.Any(file => file.Path == WorkspacePath.Physical(path.PhysicalPath)))
            .Select(path => path.FileName)
            .ToArray();
        return new ExportResult(
            output,
            targets.Length,
            targets.Take(50).Select(target => target.Name).ToArray(),
            hidden.Length == 0 ? null : $"The archive has {string.Join(", ", hidden)} without the edits that are not saved yet. Use save_stage first, or unpack.");

        string GetName(WorkspacePath path)
        {
            var name = StagePath.Write(stage, path).Replace("::", "/");
            return unpack && path.Extension == PackedTextures ? Path.ChangeExtension(name, Textures) : name;
        }

        byte[] Read(WorkspacePath path)
        {
            var data = copies.GetValueOrDefault(path) ?? stage.Files.ReadAllBytes(path);
            return unpack && path.Extension == PackedTextures ? Unpack(data, byteOrder) : data;
        }
    }

    [McpServerTool(Name = "write_files", Title = "Put files into the stage", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description(
        """
        Adds files to the stage or replaces them: models, textures, scripts, collision, archives and everything else. They stay in memory until save_stage, and can be undone.
        Pass one file, or a folder that is laid out like export_files with unpack writes it: files in a folder named like an archive of the stage go into that archive, where all others stay as they are. With the name of a new archive as the target, a folder becomes that archive. A .dld file is compressed when the stage has a .dlz with its name. New loose files are added to data.cnf, which tells the game what to load.
        Replacing the open script, GEOM, lights or navigation opens them again, which clears the undo history.
        """)]
    public async Task<WriteResult> WriteFiles(
        [Description("The full path of the file or folder to read.")] string source,
        [Description("Where it goes in the stage, such as \"n001a.geom\", \"cache.dar::crate.mdn\", or \"cache.dar\" for a folder. The default is the file of the same name, or the stage itself for a folder. " + StagePath.Description)] string? target = null)
    {
        var stage = await session.BeginEditAsync();
        var input = StagePath.ReadInput(source);
        var warnings = new List<string>();
        (string Source, WorkspacePath Target)[] pairs = !Directory.Exists(input)
            ? [(input, FindTarget(stage, input, target))]
            : IsNewArchive(stage, target)
                ? [(input, StagePath.Read(stage, target!))]
                : FindTargets(stage, input, target, warnings);
        if (pairs.GroupBy(pair => pair.Target).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ToolException($"{string.Join(" and ", twice.Select(pair => pair.Source))} would both become {StagePath.Write(stage, twice.Key)}. Nothing was changed.");
        }

        var byteOrder = stage.Files.Endianness;
        var files = await Task.Run(() => pairs.Select(pair => Load(pair.Source, pair.Target)).ToArray());
        foreach (var (path, _, error) in files.Where(file => file.Error != null))
        {
            if (path == stage.ScriptPath || path == stage.GeometryPath || path.Extension is ".gcx" or ".geom")
            {
                throw new ToolException($"{path.FileName} cannot be read as a {path.Extension} file of this stage: {error} Nothing was changed.");
            }
            warnings.Add($"{path.FileName} cannot be read as a {path.Extension} file of this stage, and the game probably cannot read it either: {error}");
        }
        var changed = files.Where(file => !file.IsSame).ToArray();
        return await ChangeAsync(
            stage,
            changed.Length == 1 ? $"write {changed[0].Path.FileName}" : $"write {changed.Length} files",
            changed.Select(file => new WorkspaceChange(file.Path, file.Data)).ToArray(),
            files.Length - changed.Length,
            warnings);

        LoadedFile Load(string file, WorkspacePath path)
        {
            var data = Directory.Exists(file)
                ? ArchiveRestoreService.BuildFromFolder(path.FileName, file, byteOrder).Bytes
                : File.ReadAllBytes(file);
            if (path.Extension == PackedTextures && Path.GetExtension(file).Equals(Textures, StringComparison.OrdinalIgnoreCase))
            {
                if (FileCheck.FindError(file, data, byteOrder) is { } reason)
                {
                    throw new ToolException($"{file} is not a .dld file of this stage: {reason} Nothing was changed.");
                }
                // Other bytes come out of the compression even when nothing changed.
                if (Unpack(stage.Files.ReadAllBytes(path), byteOrder).AsSpan().SequenceEqual(data))
                {
                    return new LoadedFile(path, data, null) { IsSame = true };
                }
                using var packed = new MemoryStream();
                DlzFile.Pack(data).Save(packed, byteOrder);
                data = packed.ToArray();
            }
            var isKnown = stage.Files.Snapshot!.TryGetFile(path, out _);
            return isKnown && stage.Files.ReadAllBytes(path).AsSpan().SequenceEqual(data)
                ? new LoadedFile(path, data, null) { IsSame = true }
                : new LoadedFile(path, data, FileCheck.FindError(path.FileName, data, byteOrder));
        }
    }

    [McpServerTool(Name = "delete_files", Title = "Delete files", Destructive = true, OpenWorld = false)]
    [Description("Deletes files from the stage or from its archives, and their lines in data.cnf. Can be undone, and happens on the disk only with save_stage. Scripts and models that need the files are not changed. " + StagePath.Description)]
    public async Task<WriteResult> DeleteFiles(
        [Description("Paths or names of files. * stands for any text.")] string[] files)
    {
        var stage = await session.BeginEditAsync();
        var found = StagePath.Find(stage, files).Select(file => file.Path).ToArray();
        foreach (var open in new[] { stage.ScriptPath, stage.GeometryPath }.OfType<WorkspacePath>())
        {
            if (found.Any(path => path == open || path == WorkspacePath.Physical(open.PhysicalPath)))
            {
                throw new ToolException($"{open.FileName} is open, and the stage does not work without it. Nothing was changed. Use write_files to replace it.");
            }
        }
        // The files of an archive go with it.
        found = found.Where(path => !path.IsArchiveEntry || !found.Contains(WorkspacePath.Physical(path.PhysicalPath))).ToArray();
        var warnings = found
            .Where(path => !path.IsArchiveEntry)
            .SelectMany(path => stage.Files.Folders
                .Select(folder => Path.Combine(folder, stage.Files.GetRelativePath(path.PhysicalPath)))
                .Where(copy => copy != path.PhysicalPath && File.Exists(copy)))
            .Select(copy => $"The stage had {Path.GetFileName(copy)} twice, because the game keeps updated files apart. The other one is still in {Path.GetDirectoryName(copy)}. Delete {Path.GetFileName(copy)} again to remove it too.")
            .ToList();
        return await ChangeAsync(
            stage,
            found.Length == 1 ? $"delete {found[0].FileName}" : $"delete {found.Length} files",
            found.Select(path => new WorkspaceChange(path, null)).ToArray(),
            0,
            warnings);
    }

    [McpServerTool(Name = "restore_files", Title = "Put files back", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Gives files back the contents that they have on the disk, which loses all edits since the last save, or their original contents from before Haven changed them for the first time. list_files shows which originals are kept.")]
    public async Task<WriteResult> RestoreFiles(
        [Description("Paths of files. " + StagePath.Description)] string[] files,
        [Description("Goes back to the original instead of the last save. Only possible for whole files, not for a file in an archive.")] bool original = false)
    {
        var stage = await session.BeginEditAsync();
        var kept = stage.GetFilesWithOriginal();
        var paths = files.Select(file => StagePath.Read(stage, file)).SelectMany(FindCopies).Distinct().ToArray();
        var contents = await Task.Run(() => paths
            .Select(path => new WorkspaceChange(path, original ? ReadOriginal(path) : stage.Files.ReadSaved(path)))
            .ToArray());
        if (contents.FirstOrDefault(change => change.Data == null && !stage.Files.Snapshot!.TryGetFile(change.Path, out _)) is { } unknown)
        {
            throw new ToolException($"{stage.Name} has no file {StagePath.Write(stage, unknown.Path)}. Nothing was changed.");
        }
        return await ChangeAsync(
            stage,
            contents.Length == 1 ? $"restore {contents[0].Path.FileName}" : $"restore {contents.Length} files",
            contents,
            0,
            [],
            discardEdits: true);

        // A file can be in both folders of a stage, and the edits of the one that is hidden now have to go too.
        WorkspacePath[] FindCopies(WorkspacePath path)
        {
            if (path.IsArchiveEntry)
            {
                return [path];
            }
            var copies = stage.Files.Folders
                .Select(folder => WorkspacePath.Physical(Path.Combine(folder, stage.Files.GetRelativePath(path.PhysicalPath))))
                .Where(copy => original
                    ? kept.Contains(copy.PhysicalPath)
                    : stage.Files.UnsavedFiles.Any(edited => edited.PhysicalPath == copy.PhysicalPath))
                .ToArray();
            return copies.Length > 0 ? copies : [path];
        }

        byte[] ReadOriginal(WorkspacePath path) =>
            path.IsArchiveEntry
                ? throw new ToolException($"Only whole archives have an original. Restore {Path.GetFileName(path.PhysicalPath)}, or export another copy of {path.FileName}.")
                : stage.Files.ReadOriginal(path.PhysicalPath)
                  ?? throw new ToolException($"Haven keeps no original of {path.FileName}. It was not changed yet, or it is not in the game folder.");
    }

    /// <summary>Changes files together with their lines in data.cnf.</summary>
    internal static async Task<WriteResult> ChangeAsync(
        OpenStage stage,
        string description,
        IReadOnlyList<WorkspaceChange> changes,
        int unchanged,
        List<string> warnings,
        bool discardEdits = false)
    {
        var known = stage.Files.Snapshot!;
        var asked = changes.Count;
        changes = changes
            .Where(change => change.Data == null || !known.TryGetFile(change.Path, out _) ||
                             !stage.Read(change.Path).AsSpan().SequenceEqual(change.Data))
            .ToArray();
        unchanged += asked - changes.Count;
        var items = changes
            .Select(change => new ChangedFile(
                StagePath.Write(stage, change.Path),
                change.Data == null ? "deleted" : known.TryGetFile(change.Path, out _) ? "changed" : "added"))
            .DistinctBy(file => file.Path)
            .ToList();
        var added = changes.Where(change => change.Data != null && !known.TryGetFile(change.Path, out _)).Select(change => change.Path);
        var deleted = changes.Where(change => change.Data == null).Select(change => change.Path);
        if (StageManifest.Change(stage.Files, added, deleted, warnings) is { } manifest && changes.All(change => change.Path != manifest.Path))
        {
            changes = [.. changes, manifest];
            items.Add(new ChangedFile(StagePath.Write(stage, manifest.Path), "changed"));
        }
        var canUndo = changes.Count == 0 || await stage.ChangeFilesAsync(description, changes, discardEdits);
        return new WriteResult(
            items.Count,
            items.Take(100).ToArray(),
            unchanged == 0 ? null : unchanged,
            canUndo ? null : "The files are open in the editors and were read again. Earlier edits cannot be undone any more, and all ids are new.",
            warnings.Count == 0 ? null : warnings);
    }

    private static WorkspacePath FindTarget(OpenStage stage, string source, string? target)
    {
        var name = Path.GetFileName(source);
        if (string.IsNullOrWhiteSpace(target))
        {
            // Files that are not compressed yet belong to the file that is.
            string[] names = Path.GetExtension(name).Equals(Textures, StringComparison.OrdinalIgnoreCase)
                ? [name, Path.ChangeExtension(name, PackedTextures)]
                : [name];
            var known = names
                .Select(candidate => stage.Files.Snapshot!.Files.Where(file => file.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)).ToArray())
                .FirstOrDefault(files => files.Length > 0) ?? [];
            return known.Length switch
            {
                1 => known[0].Path,
                0 => throw new ToolException($"{stage.Name} has no file {name} yet. Pass a target, such as \"{name}\" or \"cache.dar::{name}\"."),
                _ => throw new ToolException(
                    $"{known.Length} files are named {name}: {string.Join(", ", known.Take(5).Select(file => StagePath.Write(stage, file.Path)))}. Pass one of them as the target.")
            };
        }
        var path = StagePath.Read(stage, target);
        if (path.IsArchiveEntry && !stage.Files.Snapshot!.TryGetFile(WorkspacePath.Physical(path.PhysicalPath), out _))
        {
            throw new ToolException($"{stage.Name} has no archive {Path.GetFileName(path.PhysicalPath)}.");
        }
        if (!path.IsArchiveEntry && Directory.Exists(path.PhysicalPath))
        {
            path = StagePath.Read(stage, $"{StagePath.Write(stage, path)}/{name}");
        }
        if (!path.IsArchiveEntry && StagePath.IsArchive(path.FileName) && !StagePath.IsArchive(name))
        {
            throw new ToolException($"{path.FileName} is an archive. To put {name} into it, pass \"{StagePath.Write(stage, path)}::{name}\".");
        }
        return UseCompressed(stage, path);
    }

    private static byte[] Unpack(byte[] data, Endianness byteOrder)
    {
        using var unpacked = new MemoryStream();
        new DlzFile(new MemoryStream(data, writable: false), byteOrder).Unpack(unpacked);
        return unpacked.ToArray();
    }

    private static bool IsNewArchive(OpenStage stage, string? target) =>
        target != null && StagePath.IsArchive(target) && StagePath.Read(stage, target) is { IsArchiveEntry: false } path &&
        !stage.Files.Snapshot!.TryGetFile(path, out _);

    private static (string Source, WorkspacePath Target)[] FindTargets(
        OpenStage stage, string folder, string? target, List<string> warnings)
    {
        var place = target?.Trim().Replace('\\', '/').Trim('/') ?? string.Empty;
        var sources = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => (File: file, Name: Path.GetRelativePath(folder, file).Replace('\\', '/')))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .ToLookup(file => file.Name.Split('/').Any(part => part.StartsWith('.')));
        if (sources[true].ToArray() is { Length: > 0 } hidden)
        {
            warnings.Add($"Hidden files were left out: {string.Join(", ", hidden.Take(5).Select(file => file.Name))}");
        }
        var pairs = sources[false]
            .Select(file => (file.File, UseCompressed(stage, Place(place.Length == 0 ? file.Name : $"{place}/{file.Name}"))))
            .ToArray();
        return pairs.Length > 0 ? pairs : throw new ToolException($"{folder} has no files.");

        WorkspacePath Place(string name)
        {
            var parts = name.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                var archive = string.Join('/', parts[..i]);
                if (!StagePath.IsArchive(archive))
                {
                    continue;
                }
                return stage.Files.Snapshot!.TryGetFile(StagePath.Read(stage, archive), out _)
                    ? StagePath.Read(stage, $"{archive}::{string.Join('/', parts[i..])}")
                    : throw new ToolException($"{stage.Name} has no archive {archive}. Nothing was changed. Add the archive itself first.");
            }
            return StagePath.Read(stage, name);
        }
    }

    private static WorkspacePath UseCompressed(OpenStage stage, WorkspacePath path)
    {
        if (path.Extension != Textures || stage.Files.Snapshot!.TryGetFile(path, out _))
        {
            return path;
        }
        var compressed = StagePath.Read(stage, Path.ChangeExtension(StagePath.Write(stage, path), PackedTextures));
        return stage.Files.Snapshot.TryGetFile(compressed, out _) ? compressed : path;
    }

    private sealed record LoadedFile(WorkspacePath Path, byte[] Data, string? Error)
    {
        public bool IsSame { get; init; }
    }
}

/// <param name="Original">Whether Haven keeps the contents from before its first change.</param>
public sealed record FileItem(string Path, long Size, bool? Unsaved, bool? Original);

/// <param name="Deleted">Files that save_stage will delete.</param>
public sealed record FileList(int Total, IReadOnlyList<FileItem> Files, IReadOnlyList<string>? Deleted);

public sealed record ExportResult(string Folder, int Total, IReadOnlyList<string> Files, string? Notice);

/// <param name="Change">"changed", "added" or "deleted".</param>
public sealed record ChangedFile(string Path, string Change);

/// <param name="Unchanged">How many files had these contents already.</param>
public sealed record WriteResult(
    int Total, IReadOnlyList<ChangedFile> Files, int? Unchanged, string? Notice, IReadOnlyList<string>? Warnings);
