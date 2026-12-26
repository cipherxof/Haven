using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services;

/// <summary>.dds files with the hashes of their textures, for one list.</summary>
/// <param name="ListId">What the data of a new list is found by. Null takes the name of the list.</param>
internal sealed record TextureImportJob(
    WorkspacePath List, IReadOnlyList<(string File, uint Id)> Pictures, uint? ListId = null);

/// <summary>Puts .dds files into a stage.</summary>
internal static class TextureImporter
{
    /// <summary>
    /// Replaces the textures that the list has already and adds the others. A list that the stage does not have
    /// is created. Large stages need some seconds.
    /// </summary>
    /// <returns>What has to be written. Files that stay as they are, are left out.</returns>
    /// <exception cref="InvalidOperationException">The stage has no place for the data.</exception>
    public static IReadOnlyList<WorkspaceChange> Import(IWorkspaceCatalog stage, IReadOnlyList<TextureImportJob> jobs)
    {
        var lists = new List<TxnTextureEditorService>();
        foreach (var job in jobs)
        {
            var data = lists.FirstOrDefault();
            var list = stage.Snapshot!.TryGetFile(job.List, out _)
                ? new TxnTextureEditorService(job.List, stage, data)
                : TxnTextureEditorService.CreateList(
                    job.List,
                    stage,
                    [
                        job.ListId ?? Utils.String.HashString(Path.GetFileNameWithoutExtension(job.List.FileName)),
                        .. job.Pictures.Select(picture => picture.Id)
                    ],
                    data);
            var main = FindContainer(list, DldPriority.Main) ?? list.Containers.FirstOrDefault()
                ?? throw new InvalidOperationException("This stage has no .dlz or .dld file that texture data can be added to.");
            list.AddOrReplace(job.Pictures, main.Path, (FindContainer(list, DldPriority.Mipmaps) ?? main).Path);
            lists.Add(list);
        }
        return lists.Count == 0
            ? []
            : lists[0].BuildChanges(lists.Skip(1))
                .Where(change => !stage.Snapshot!.TryGetFile(change.Path, out _) ||
                                 !change.Data.AsSpan().SequenceEqual(stage.ReadAllBytes(change.Path)))
                .ToArray();
    }

    public static uint GetTextureId(string picture) =>
        TxnTextureEditorService.ResolveTextureId(Path.GetFileNameWithoutExtension(picture));

    /// <summary>What will look wrong in the game, although it can be used.</summary>
    public static IEnumerable<string> FindProblems(IReadOnlyDictionary<string, DdsTextureData> pictures) => pictures
        .Where(picture => picture.Value.MipData.Length == 0 && Math.Max(picture.Value.Width, picture.Value.Height) > 4)
        .Select(picture => $"{Path.GetFileName(picture.Key)} has no mipmaps, so it will flicker in the distance.")
        .Concat(pictures
            .Where(picture => !int.IsPow2(picture.Value.Width) || !int.IsPow2(picture.Value.Height))
            .Select(picture => $"{Path.GetFileName(picture.Key)} is {picture.Value.Width}x{picture.Value.Height}. The textures of the game are powers of two."));

    /// <summary>A list without textures goes where the others are.</summary>
    private static TxnTextureEditorService.ContainerRef? FindContainer(TxnTextureEditorService list, DldPriority priority) =>
        list.FindContainer(priority) ?? list.Containers
            .Where(container => container.Dld.Textures.Any(texture => texture.Priority == (byte)priority))
            .MaxBy(container => container.Dld.Textures.Count(texture => texture.Priority == (byte)priority));
}
