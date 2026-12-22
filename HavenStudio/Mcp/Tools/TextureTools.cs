using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Txn;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using ModelContextProtocol.Server;

namespace HavenStudio.Mcp.Tools;

public sealed class TextureTools(MapSession session)
{
    private const string Extension = ".dds";

    [McpServerTool(Name = "list_textures", Title = "List textures", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the textures of the stage. A .txn file is a list of textures. Their data is in the .dlz and .dld files.")]
    public async Task<TextureList> ListTextures(
        [Description("Only textures whose name or hash contains this.")] string? text = null,
        [Description("Only textures that this model of the stage uses: its name or hash.")] string? model = null,
        [Description("Only textures in this .txn file. " + StagePath.Description)] string? list = null,
        [Description("The most textures to return, up to 500.")] int limit = 50)
    {
        var stage = session.Stage;
        var used = model == null ? null : await ReadTexturesOfAsync(stage, model);
        var lists = await ReadListsAsync(stage, list);
        var found = Arguments.Take(lists
            .SelectMany(source => source.List.ImageInfo.Select(info => Describe(stage, source.Path, source.List, info)))
            .Where(texture => used == null || used.Contains(Arguments.ReadHash(texture.Hash)))
            .Where(texture => Arguments.Matches(text, texture.Name, texture.Hash)), limit);
        var missing = used?.Except(lists.SelectMany(source => source.List.ImageInfo).Select(info => info.TexId)).ToArray() ?? [];
        return new TextureList(found.Total, found.Items, missing.Length == 0 || list != null
            ? null
            : $"The model also uses {string.Join(", ", missing.Select(TxnTextureDumpService.GetName))}, which are not in this stage. They can be in files that all stages share.");
    }

    [McpServerTool(Name = "export_textures", Title = "Copy textures out of the stage", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Writes textures as .dds files with all their sizes (mipmaps). Keep the file names, because import_textures finds the texture by them. Textures that are parts of one image all give you the whole image.")]
    public async Task<TextureExport> ExportTextures(
        [Description("The full path of the folder to write to. It must not be in the stage or the game.")] string folder,
        [Description("Names or hashes. The default is all textures of the model or the list.")] string[]? textures = null,
        [Description("All textures that this model uses: its name or hash.")] string? model = null,
        [Description("All textures in this .txn file.")] string? list = null,
        [Description("Writes to a folder that has files already, and replaces those with the same names.")] bool overwrite = false)
    {
        var stage = session.Stage;
        var output = StagePath.ReadOutput(session, folder, "folder");
        if (textures is not { Length: > 0 } && model == null && list == null)
        {
            throw new ToolException("Pass textures, a model or a list.");
        }
        if (!overwrite && Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        {
            throw new ToolException($"{output} is not empty. Choose another folder, or pass overwrite.");
        }
        var wanted = textures is { Length: > 0 } ? textures.Select(ReadHash).ToHashSet() : null;
        if (model != null)
        {
            var used = await ReadTexturesOfAsync(stage, model);
            wanted = wanted == null ? used : wanted.Intersect(used).ToHashSet();
        }
        var lists = (await ReadListsAsync(stage, list))
            .Where(source => source.List.ImageInfo.Any(IsWanted))
            .ToArray();
        var found = lists.SelectMany(source => source.List.ImageInfo).Where(IsWanted).Select(info => info.TexId).ToHashSet();
        if (textures != null && wanted!.Except(found).ToArray() is { Length: > 0 } missing)
        {
            throw new ToolException($"The stage has no texture {string.Join(", ", missing.Select(TxnTextureDumpService.GetName))}. Nothing was written. Use list_textures to find it.");
        }
        var exported = await Task.Run(() => lists.Sum(source =>
            TxnTextureDumpService.DumpAll(source.Path, stage.Files, output, IsWanted).Dumped));
        return new TextureExport(output, exported, exported == found.Count
            ? null
            : "Some textures have no data in this stage, or are in several lists.");

        bool IsWanted(TxnInfo info) => wanted?.Contains(info.TexId) ?? true;
    }

    [McpServerTool(Name = "import_textures", Title = "Put textures into the stage", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Replaces textures with .dds files, or adds new ones. The format has to be DXT1, DXT3 or DXT5, with mipmaps. The name of a file is the name or the hash of the texture, as export_textures writes it. Stays in memory until save_stage, and can be undone. Large stages need some seconds, so pass all files in one call.")]
    public async Task<TextureImport> ImportTextures(
        [Description("The full path of a .dds file, or of a folder with them.")] string source,
        [Description("The .txn file that new textures are added to. A model finds its textures in every list of the stage. Not needed to replace textures.")] string? list = null)
    {
        var stage = await session.BeginEditAsync();
        var input = StagePath.ReadInput(source);
        var files = Directory.Exists(input)
            ? Directory.GetFiles(input).Where(IsTexture).Order(StringComparer.OrdinalIgnoreCase).ToArray()
            : IsTexture(input) ? [input] : [];
        if (files.Length == 0)
        {
            throw new ToolException($"{input} is not a {Extension} file and has none.");
        }
        if (files.FirstOrDefault(file => Path.GetFileName(file).StartsWith("0x", StringComparison.OrdinalIgnoreCase)) is { } prefixed)
        {
            // The name itself would be hashed, and no model would find the texture.
            throw new ToolException($"The name of {prefixed} must not start with 0x. Name the file {Path.GetFileName(prefixed)[2..]}.");
        }
        var pictures = await Task.Run(() => files.ToDictionary(file => file, ReadPicture));
        var lists = await ReadListsAsync(stage, null);
        var target = list == null ? null : (await ReadListsAsync(stage, list))[0].Path;
        var jobs = files
            .SelectMany(file => FindLists(file).Select(path => (List: path, File: file)))
            .ToLookup(job => job.List, job => job.File);

        var results = new List<ImportedTexture>();
        var isChanged = false;
        await stage.EditAsync(files.Length == 1 ? $"import {Path.GetFileName(files[0])}" : $"import {files.Length} textures", async () =>
        {
            foreach (var job in jobs)
            {
                var known = lists.Single(other => other.Path == job.Key).List.ImageInfo.Select(info => info.TexId).ToHashSet();
                results.AddRange(job.Select(file => new ImportedTexture(
                    Path.GetFileNameWithoutExtension(file),
                    StagePath.Write(stage, job.Key),
                    known.Contains(TxnTextureEditorService.ResolveTextureId(Path.GetFileNameWithoutExtension(file))) ? "replaced" : "added",
                    pictures[file].Width,
                    pictures[file].Height,
                    pictures[file].FourCc)));
                var changes = await Task.Run(() => Import(stage.Files, job.Key, job));
                if (changes.Count > 0)
                {
                    isChanged = true;
                    await stage.ChangeFilesAsync("import textures", changes);
                }
            }
        });
        var warnings = pictures
            .Where(picture => picture.Value.MipData.Length == 0 && Math.Max(picture.Value.Width, picture.Value.Height) > 4)
            .Select(picture => $"{Path.GetFileName(picture.Key)} has no mipmaps, so it will flicker in the distance.")
            .Concat(pictures
                .Where(picture => !int.IsPow2(picture.Value.Width) || !int.IsPow2(picture.Value.Height))
                .Select(picture => $"{Path.GetFileName(picture.Key)} is {picture.Value.Width}x{picture.Value.Height}. The textures of the game are powers of two."))
            .Concat(isChanged ? [] : ["The stage has exactly these pictures already, so nothing was changed."])
            .ToArray();
        return new TextureImport(results, warnings.Length == 0 ? null : warnings);

        static bool IsTexture(string file) => Path.GetExtension(file).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        IEnumerable<WorkspacePath> FindLists(string file)
        {
            var hash = TxnTextureEditorService.ResolveTextureId(Path.GetFileNameWithoutExtension(file));
            var known = lists.Where(source => source.List.ImageInfo.Any(info => info.TexId == hash)).Select(source => source.Path).ToArray();
            if (target != null)
            {
                return [target];
            }
            return known.Length > 0 ? known : throw new ToolException(
                $"The stage has no texture {Path.GetFileNameWithoutExtension(file)}. Nothing was changed. Pass the list to add it to, or use the name that list_textures shows.");
        }
    }

    [McpServerTool(Name = "delete_texture", Title = "Delete a texture", Destructive = true, OpenWorld = false)]
    [Description("Deletes a texture and its data from the stage. Models that use it will look wrong. Can be undone.")]
    public async Task<TextureInfo> DeleteTexture(
        [Description("The name or hash of the texture.")] string texture,
        [Description("The .txn file, when several have the texture.")] string? list = null)
    {
        var stage = await session.BeginEditAsync();
        var hash = ReadHash(texture);
        var found = (await ReadListsAsync(stage, list)).Where(source => source.List.ImageInfo.Any(info => info.TexId == hash)).ToArray();
        if (found.Length != 1)
        {
            throw new ToolException(found.Length == 0
                ? $"There is no texture {texture}. Use list_textures to find it."
                : $"{texture} is in {string.Join(", ", found.Select(source => StagePath.Write(stage, source.Path)))}. Pass one of them as the list.");
        }
        var (path, content) = found[0];
        var deleted = Describe(stage, path, content, content.ImageInfo.First(info => info.TexId == hash));
        await stage.ChangeFilesAsync($"delete texture {deleted.Name}", await Task.Run(() =>
        {
            var service = new TxnTextureEditorService(path, stage.Files);
            service.DeleteTexture(service.Entries.First(entry => entry.Info.TexId == hash).Index);
            return service.BuildChanges();
        }));
        return deleted;
    }

    private static IReadOnlyList<WorkspaceChange> Import(IWorkspaceCatalog files, WorkspacePath list, IEnumerable<string> pictures)
    {
        var service = new TxnTextureEditorService(list, files);
        var main = FindContainer(DldPriority.Main) ?? service.Containers.FirstOrDefault()
            ?? throw new ToolException("This stage has no .dlz or .dld file that texture data can be added to.");
        service.AddOrReplace(pictures, main.Path, (FindContainer(DldPriority.Mipmaps) ?? main).Path);
        return service.BuildChanges().Where(change => !change.Data.AsSpan().SequenceEqual(files.ReadAllBytes(change.Path))).ToArray();

        // A list without textures goes where the others are.
        TxnTextureEditorService.ContainerRef? FindContainer(DldPriority priority) =>
            service.FindContainer(priority) ?? service.Containers
                .Where(container => container.Dld.Textures.Any(texture => texture.Priority == (byte)priority))
                .MaxBy(container => container.Dld.Textures.Count(texture => texture.Priority == (byte)priority));
    }

    private static DdsTextureData ReadPicture(string file)
    {
        try
        {
            return DdsFile.Read(file);
        }
        catch (InvalidDataException exception)
        {
            throw new ToolException($"{file} cannot be used: {exception.Message} Nothing was changed. Save it as DXT1, DXT3 or DXT5.");
        }
    }

    private static uint ReadHash(string texture) => texture.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? Arguments.ReadHash(texture)
        : TxnTextureEditorService.ResolveTextureId(texture.Trim());

    private static async Task<HashSet<uint>> ReadTexturesOfAsync(OpenStage stage, string model)
    {
        if (!stage.Script.GetProjectModelPaths().TryGetValue(Arguments.ReadHash(model), out var path))
        {
            throw new ToolException($"The stage has no file of the model {model}. Use list_models to find one.");
        }
        return await Task.Run(() =>
        {
            using var stream = stage.Files.OpenRead(path);
            return MdnFile.Read(stream).Textures.Select(texture => unchecked((uint)texture.NameHash)).ToHashSet();
        });
    }

    private static async Task<IReadOnlyList<(WorkspacePath Path, TxnFile List)>> ReadListsAsync(OpenStage stage, string? list)
    {
        var paths = list == null
            ? stage.Files.Snapshot!.WithExtension(".txn").Select(file => file.Path).ToArray()
            : StagePath.Find(stage, [list]).Select(file => file.Path).ToArray();
        if (list != null && (paths.Length != 1 || paths[0].Extension != ".txn"))
        {
            throw new ToolException($"{list} is not one .txn file. Use list_files with \".txn\" to find them.");
        }
        return await Task.Run(() => paths
            .Select(path =>
            {
                using var stream = stage.Files.OpenRead(path);
                return (path, new TxnFile(stream, stage.Files.Endianness));
            })
            .ToArray());
    }

    private static TextureInfo Describe(OpenStage stage, WorkspacePath path, TxnFile list, TxnInfo info)
    {
        var index = list.GetIndex(info);
        var image = index >= 0 && index < list.Images.Count ? list.Images[index] : null;
        var isPart = image != null && (image.Width != info.Width || image.Height != info.Height);
        return new TextureInfo(
            TxnTextureDumpService.GetName(info.TexId),
            Arguments.Write(info.TexId),
            StagePath.Write(stage, path),
            info.Width,
            info.Height,
            image?.FourCC switch { 9 => "DXT1", 10 => "DXT3", 11 => "DXT5", { } other => $"format {other}", null => "no image" },
            isPart ? $"part of an image of {image!.Width}x{image.Height} at {info.OffsetX},{info.OffsetY}" : null);
    }
}

public sealed record TextureInfo(string Name, string Hash, string List, int Width, int Height, string Format, string? Image);

public sealed record TextureList(int Total, IReadOnlyList<TextureInfo> Textures, string? Notice);

public sealed record TextureExport(string Folder, int Textures, string? Notice);

/// <param name="Change">"replaced" or "added".</param>
public sealed record ImportedTexture(string Name, string List, string Change, int Width, int Height, string Format);

public sealed record TextureImport(IReadOnlyList<ImportedTexture> Textures, IReadOnlyList<string>? Warnings);
