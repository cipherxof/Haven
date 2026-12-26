using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Txn;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services.Game;

/// <summary>What has to be written to bring models into a stage.</summary>
/// <param name="Changes">Empty when the stage has the models and their textures.</param>
/// <param name="ModelCount">How many models are new. A stage can also have a model without all of its textures.</param>
/// <param name="Warnings">What will be missing in the stage.</param>
public sealed record ModelImport(
    IReadOnlyList<WorkspaceChange> Changes,
    int ModelCount,
    int TextureCount,
    long AddedBytes,
    IReadOnlyList<string> Warnings)
{
    /// <summary>The files that change on disk.</summary>
    public IReadOnlyList<string> FileNames => Changes
        .Select(change => Path.GetFileName(change.Path.PhysicalPath))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
}

/// <summary>
/// Copies a model with its textures from one stage to another. A model names a TXN, which lists textures by hash. The
/// texture data is in DLD or DLZ files, under the TXN entry's object ID and the place of its image in the TXN.
/// </summary>
public sealed class ModelImporter
{
    internal const string ModelExtension = ".mdn";
    internal const string TextureListExtension = ".txn";
    public const string ManifestName = "data.cnf";

    private readonly IWorkspaceCatalog _source;
    private readonly IWorkspaceCatalog _target;
    private readonly IWorkspaceCatalog? _shared;
    private readonly DciSet _targetDci;
    private readonly List<WorkspaceChange> _changes = [];
    private readonly List<string> _warnings = [];
    /// <summary>The lists of the target that get new textures.</summary>
    private readonly Dictionary<WorkspacePath, TxnFile> _lists = [];
    /// <summary>Where the images of the source are in the target. Models can share them.</summary>
    private readonly Dictionary<(WorkspacePath List, uint ObjectId, int Image), (uint ObjectId, int Image)> _images = [];
    /// <summary>How many textures were added to each container.</summary>
    private readonly Dictionary<WorkspacePath, int> _addedTextures = [];
    private Dictionary<WorkspacePath, DldFile>? _targetContainers;
    private string? _manifest;
    private WorkspacePath? _manifestPath;
    private long _addedBytes;
    private int _modelCount;
    private int _textureCount;

    private ModelImporter(IWorkspaceCatalog source, IWorkspaceCatalog target, IWorkspaceCatalog? shared)
    {
        _source = source;
        _target = target;
        _shared = shared;
        _targetDci = new DciSet(target);
    }

    /// <summary>Works out the changes without writing anything. All workspaces must be scanned.</summary>
    /// <param name="shared">The stage whose files every other stage can use.</param>
    /// <exception cref="InvalidOperationException">The stage has no place for the model.</exception>
    public static ModelImport Prepare(
        IWorkspaceCatalog source,
        WorkspacePath model,
        IWorkspaceCatalog target,
        IWorkspaceCatalog? shared = null,
        CancellationToken cancellationToken = default) => Prepare(source, [model], target, shared, cancellationToken);

    /// <summary>The same for several models. What they share is copied once.</summary>
    /// <param name="hashes">
    /// The names of the models. Those that the source does not have, or that every stage can use, are left out.
    /// </param>
    public static ModelImport Prepare(
        IWorkspaceCatalog source,
        IEnumerable<uint> hashes,
        IWorkspaceCatalog target,
        IWorkspaceCatalog? shared = null,
        CancellationToken cancellationToken = default) => Prepare(
        source,
        hashes.Distinct()
            .Where(hash => shared == null || FindByName(shared, ModelExtension, hash) == null)
            .Select(hash => FindByName(source, ModelExtension, hash))
            .OfType<WorkspacePath>()
            .ToArray(),
        target,
        shared,
        cancellationToken);

    private static ModelImport Prepare(
        IWorkspaceCatalog source,
        IReadOnlyList<WorkspacePath> models,
        IWorkspaceCatalog target,
        IWorkspaceCatalog? shared,
        CancellationToken cancellationToken)
    {
        var importer = new ModelImporter(source, target, shared);
        foreach (var model in models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            importer.AddModel(model, cancellationToken);
        }
        return importer.Finish(cancellationToken);
    }

    private void AddModel(WorkspacePath modelPath, CancellationToken cancellationToken)
    {
        var data = _source.ReadAllBytes(modelPath);
        using var stream = new MemoryStream(data);
        AddTextures(MdnFile.Read(stream), Path.GetFileNameWithoutExtension(modelPath.FileName), cancellationToken);
        if (FindByName(_target, ModelExtension, HashOf(modelPath)) == null)
        {
            Add(ChoosePlaceOfModel(_target, modelPath.FileName), data);
            _modelCount++;
        }
    }

    private ModelImport Finish(CancellationToken cancellationToken)
    {
        foreach (var (path, list) in _lists)
        {
            using var output = new MemoryStream();
            list.Save(output, _target.Endianness);
            Add(path, output.ToArray());
        }
        foreach (var (path, count) in _addedTextures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _changes.Add(new WorkspaceChange(path, TextureContainer.Append(_target, path, TargetContainers[path], count)));
        }
        _changes.AddRange(_targetDci.BuildChanges());
        if (_manifest != null)
        {
            _changes.Add(new WorkspaceChange(_manifestPath!, Encoding.Latin1.GetBytes(_manifest)));
        }
        return new ModelImport(_changes, _modelCount, _textureCount, _addedBytes, _warnings);
    }

    private void AddTextures(Mdn model, string name, CancellationToken cancellationToken)
    {
        var missing = model.Textures.Select(texture => unchecked((uint)texture.NameHash)).Distinct().ToHashSet();
        if (missing.Count == 0)
        {
            return;
        }

        // The model's own TXN comes first. Others are only a fallback for textures it does not list.
        var ownHash = unchecked((uint)model.TxnFilenameHash);
        var lists = _source.Snapshot!.WithExtension(TextureListExtension)
            .OrderByDescending(file => HashOf(file.Path) == ownHash)
            .Select(file => file.Path)
            .ToArray();
        IReadOnlyCollection<DldFile>? containers = null;
        foreach (var path in lists)
        {
            if (missing.Count == 0)
            {
                break;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var list = ReadList(_source, path);
            var rows = Enumerable.Range(0, list.ImageInfo.Count)
                .Where(row => missing.Contains(list.ImageInfo[row].TexId) && list.GetIndex(list.ImageInfo[row]) is var image &&
                              image >= 0 && image < list.Images.Count)
                .ToArray();
            if (rows.Length == 0)
            {
                continue;
            }
            containers ??= ReadContainers(_source).Values;
            missing.ExceptWith(rows.Select(row => list.ImageInfo[row].TexId));
            AddRows(path, list, rows, containers);
        }
        if (missing.Count > 0 && _shared != null)
        {
            foreach (var file in _shared.Snapshot!.WithExtension(TextureListExtension))
            {
                missing.ExceptWith(ReadList(_shared, file.Path).ImageInfo.Select(info => info.TexId));
            }
        }
        if (missing.Count > 0)
        {
            _warnings.Add(missing.Count == 1
                ? $"One texture of {name} was not found in its own stage."
                : $"{missing.Count} textures of {name} were not found in its own stage.");
        }
    }

    /// <summary>Adds rows of a source TXN to the target TXN of the same name, which is created if there is none.</summary>
    private void AddRows(WorkspacePath sourcePath, TxnFile source, int[] rows, IReadOnlyCollection<DldFile> containers)
    {
        var existing = FindByName(_target, TextureListExtension, HashOf(sourcePath));
        var path = existing ?? ChoosePlace(_target, sourcePath.FileName);
        var list = path != null && _lists.TryGetValue(path, out var changed) ? changed
            : existing == null ? CreateList(source) : ReadList(_target, existing);
        var known = list.ImageInfo.Select(info => info.TexId).ToHashSet();
        rows = rows.Where(row => !known.Contains(source.ImageInfo[row].TexId)).ToArray();
        if (rows.Length == 0)
        {
            return;
        }

        if (path == null)
        {
            _warnings.Add("This stage has no texture lists, so the model will have no textures.");
            return;
        }

        foreach (var row in rows)
        {
            var info = source.ImageInfo[row];
            var sourceImage = source.GetIndex(info);
            // Several textures can be parts of the same image.
            if (_images.TryGetValue((path, info.TriId, sourceImage), out var added))
            {
                AddRow(info, added);
                continue;
            }
            var payloads = containers
                .SelectMany(container => container.FindTextures(info.TriId, sourceImage))
                .DistinctBy(texture => texture.Priority)
                .ToArray();
            if (payloads.Length == 0)
            {
                _warnings.Add($"The data of texture {info.TexId:x8} was not found in the model's stage.");
                continue;
            }

            var image = (ObjectId: ChooseObjectId(info, list.Images.Count), Image: list.Images.Count);
            if (!AddPayloads(payloads, image.ObjectId, image.Image))
            {
                return;
            }
            _images[(path, info.TriId, sourceImage)] = image;
            list.Images.Add(Copy(source.Images[sourceImage]));
            AddRow(info, image);
        }

        void AddRow(TxnInfo info, (uint ObjectId, int Image) image)
        {
            _lists[path] = list;
            var copy = Copy(info, image.ObjectId);
            list.ImageInfo.Add(copy);
            list.IndexLookup[copy] = image.Image;
            _textureCount++;
        }
    }

    /// <summary>Texture data is found by object ID and image, so that pair must be free in the target.</summary>
    private uint ChooseObjectId(TxnInfo info, int image)
    {
        if (!IsTaken(info.TriId))
        {
            return info.TriId;
        }
        return !IsTaken(info.TexId)
            ? info.TexId
            : throw new InvalidOperationException(
                $"This stage has other data in the place of texture {info.TexId:x8}. The model cannot be added.");

        bool IsTaken(uint objectId) =>
            TargetContainers.Values.Any(container => container.FindTextures(objectId, image).Any());
    }

    private bool AddPayloads(IEnumerable<DldTexture> payloads, uint objectId, int image)
    {
        foreach (var payload in payloads)
        {
            // Main data and mipmaps are often in separate files.
            var container = TargetContainers
                .Where(pair => pair.Value.Textures.Count > 0)
                .OrderByDescending(pair => pair.Value.Textures.Count(texture => texture.Priority == payload.Priority))
                .ThenBy(pair => pair.Key.ToString(), StringComparer.OrdinalIgnoreCase)
                .Concat(TargetContainers)
                .FirstOrDefault();
            if (container.Key == null)
            {
                _warnings.Add("This stage has no texture data files, so the model will have no textures.");
                return false;
            }
            var priority = (DldPriority)payload.Priority;
            var number = container.Value.Dci?.AddImage(objectId, priority, image, TargetContainers.Values
                .Where(other => other.Dci == container.Value.Dci)
                .SelectMany(other => other.Textures)
                .Where(texture => texture.HashId == objectId && texture.Priority == payload.Priority)
                .Select(texture => texture.EntryNumber)) ?? image;
            container.Value.Textures.Add(new DldTexture(
                payload.Type, priority, objectId, payload.ParentDataSize, payload.DataSize,
                payload.MipmapCount, (uint)number, payload.Data)
            {
                Alignment = payload.Alignment
            });
            _addedTextures[container.Key] = _addedTextures.GetValueOrDefault(container.Key) + 1;
            _addedBytes += payload.Data.Length;
        }
        return true;
    }

    private Dictionary<WorkspacePath, DldFile> TargetContainers =>
        _targetContainers ??= ReadContainers(_target, _targetDci);

    private void Add(WorkspacePath path, byte[] data)
    {
        var isNew = !_target.Snapshot!.TryGetFile(path, out _);
        _changes.Add(new WorkspaceChange(path, data));
        if (isNew)
        {
            _addedBytes += data.Length;
            if (!path.IsArchiveEntry)
            {
                AddToManifest(path);
            }
        }
    }

    /// <summary>New files go where the stage keeps most files of that kind.</summary>
    /// <returns>Null when the stage has no file of that kind.</returns>
    public static WorkspacePath? ChoosePlace(IWorkspaceCatalog stage, string fileName)
    {
        var place = stage.Snapshot!.WithExtension(Path.GetExtension(fileName))
            .GroupBy(file => (
                Folder: file.Path.IsArchiveEntry
                    ? file.Path.PhysicalPath
                    : Path.GetDirectoryName(file.Path.PhysicalPath)!,
                file.Path.IsArchiveEntry))
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key.Folder, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (place == null)
        {
            return null;
        }
        return place.Key.IsArchiveEntry
            ? WorkspacePath.ArchiveEntry(place.Key.Folder, fileName)
            : WorkspacePath.Physical(stage.GetPhysicalPath(
                stage.GetRelativePath(Path.Combine(place.Key.Folder, fileName))));
    }

    /// <exception cref="InvalidOperationException">The stage has no other models.</exception>
    internal static WorkspacePath ChoosePlaceOfModel(IWorkspaceCatalog stage, string fileName) =>
        ChoosePlace(stage, fileName) ?? throw new InvalidOperationException(
            "This stage has no other models, so there is no archive or folder to add one to.");

    /// <summary>The game only loads loose files that the stage's manifest lists.</summary>
    private void AddToManifest(WorkspacePath path)
    {
        _manifestPath ??= _target.Snapshot!.Files
            .FirstOrDefault(file => file.Name.Equals(ManifestName, StringComparison.OrdinalIgnoreCase))?.Path;
        if (_manifestPath != null)
        {
            _manifest ??= Encoding.Latin1.GetString(_target.ReadAllBytes(_manifestPath));
            var siblings = _target.Snapshot!.WithExtension(path.Extension)
                .Where(file => file.Path.IsSameDirectoryAs(path))
                .Select(file => file.Name);
            if (AddToManifest(_manifest, siblings, path.FileName) is { } manifest)
            {
                _manifest = manifest;
                return;
            }
        }
        _warnings.Add($"{path.FileName} could not be added to data.cnf. The game may not load it.");
    }

    /// <summary>Repeats the last line that names one of the siblings, with the new name in its place.</summary>
    public static string? AddToManifest(string manifest, IEnumerable<string> siblings, string fileName)
    {
        var last = siblings
            .Select(name => (Name: name, Index: manifest.LastIndexOf(name, StringComparison.OrdinalIgnoreCase)))
            .Where(match => match.Index >= 0)
            .OrderByDescending(match => match.Index)
            .FirstOrDefault();
        if (last.Name == null)
        {
            return null;
        }
        var start = manifest.LastIndexOf('\n', last.Index) + 1;
        var end = manifest.IndexOf('\n', last.Index);
        var line = end < 0 ? manifest[start..] : manifest[start..(end + 1)];
        var copy = line.Remove(last.Index - start, last.Name.Length).Insert(last.Index - start, fileName);
        return end < 0
            ? manifest + Environment.NewLine + copy
            : manifest.Insert(end + 1, copy);
    }

    /// <summary>Removes the lines that name a file.</summary>
    public static string RemoveFromManifest(string manifest, string fileName)
    {
        // Lines can have a mark or a folder in front of the name.
        var line = new Regex(
            $@"^(?:.*[^\w.\r\n-])?{Regex.Escape(fileName)}[ \t]*(?:\r?\n|\z)",
            RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return line.Replace(manifest, string.Empty);
    }

    internal static WorkspacePath? FindByName(IWorkspaceCatalog workspace, string extension, uint hash) =>
        workspace.Snapshot!.WithExtension(extension).FirstOrDefault(file => HashOf(file.Path) == hash)?.Path;

    private static uint HashOf(WorkspacePath path) =>
        Utils.String.HashFileName(Path.GetFileNameWithoutExtension(path.FileName));

    internal static TxnFile ReadList(IWorkspaceCatalog workspace, WorkspacePath path)
    {
        using var stream = workspace.OpenRead(path);
        return new TxnFile(stream, workspace.Endianness);
    }

    private static Dictionary<WorkspacePath, DldFile> ReadContainers(IWorkspaceCatalog workspace, DciSet? dci = null)
    {
        dci ??= new DciSet(workspace);
        return workspace.Snapshot!.Files
            .Where(file => TextureContainer.IsContainer(file.Extension))
            .ToDictionary(file => file.Path, file => TextureContainer.Read(workspace, file.Path, dci));
    }

    private static TxnFile CreateList(TxnFile source)
    {
        var list = new TxnFile();
        list.Header.Flags = source.Header.Flags;
        return list;
    }

    private static TxnImage Copy(TxnImage image) =>
        new(image.Width, image.Height, image.FourCC, image.Flag, image.Offset, image.OffsetMips);

    private static TxnInfo Copy(TxnInfo info, uint objectId) =>
        new(info.TexId, objectId, info.Width, info.Height, info.OffsetX, info.OffsetY, 0,
            info.ScaleU, info.ScaleV, info.OffsetU, info.OffsetV)
        {
            Flag = info.Flag,
            NullBytes2 = info.NullBytes2,
            OffsetLOD = info.OffsetLOD
        };
}
