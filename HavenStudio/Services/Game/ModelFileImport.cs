using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Platform;
using HavenStudio.Mcp.Tools;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services.Game;

/// <summary>A model file that somebody made, with its textures, and what a stage needs to get it.</summary>
public sealed class ModelFileImport
{
    /// <summary>A model can have many textures, and a dialog has to fit on the screen.</summary>
    private const int ListedTextures = 8;

    private readonly IWorkspaceCatalog _stage;
    private readonly byte[] _model;
    private readonly WorkspacePath _path;
    private readonly List<TextureImportJob> _jobs = [];
    private readonly List<string> _warnings = [];

    private ModelFileImport(IWorkspaceCatalog stage, string name, byte[] model, WorkspacePath path)
    {
        _stage = stage;
        _model = model;
        _path = path;
        Name = name;
        AddedBytes = model.Length;
    }

    /// <summary>The name that a script places the model by.</summary>
    public string Name { get; }
    public uint Hash => Utils.String.HashFileName(Name);

    /// <summary>The file that gets the model: an archive or the model itself.</summary>
    public string FileName => Path.GetFileName(_path.PhysicalPath);

    /// <summary>The stage has a model of this name already.</summary>
    public bool IsReplacement { get; private init; }

    /// <summary>The model was made for the other version of the game and gets the byte order of this one.</summary>
    public bool IsConverted { get; private init; }

    public int NewTextures { get; private set; }

    /// <summary>Textures that the stage has already. Its other models use them, too.</summary>
    public int ReplacedTextures { get; private set; }
    public long AddedBytes { get; private set; }

    /// <summary>What will be missing or look wrong.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Reads the files and looks for their places in the stage. Nothing is changed yet.</summary>
    /// <param name="modelFile">An .mdn file. Its name becomes the name of the model.</param>
    /// <param name="pictures">.dds files with the names or hashes of the model's textures.</param>
    /// <param name="shared">The stage whose files every other stage can use.</param>
    /// <exception cref="InvalidDataException">A file cannot be used.</exception>
    /// <exception cref="InvalidOperationException">The stage has no place for a model.</exception>
    public static ModelFileImport Prepare(
        IWorkspaceCatalog stage,
        string modelFile,
        IReadOnlyList<string> pictures,
        IWorkspaceCatalog? shared = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(pictures);
        var name = Path.GetFileNameWithoutExtension(modelFile);
        if (!name.All(letter => letter is > ' ' and <= '~'))
        {
            throw new InvalidDataException(
                $"\"{name}\" cannot be the name of a model. Rename the file. It can only have the letters A to Z, digits and signs such as _.");
        }
        var data = File.ReadAllBytes(modelFile);
        if (FileCheck.FindError(modelFile, data, stage.Endianness) is { } error)
        {
            throw new InvalidDataException($"{Path.GetFileName(modelFile)} cannot be read as a model: {error}");
        }
        var model = MdnFile.Read(new MemoryStream(data, writable: false));
        var byteOrder = model.BigEndian ? Endianness.Big : Endianness.Little;
        var isConverted = byteOrder != stage.Endianness;
        if (isConverted)
        {
            data = MdnByteOrder.Swap(data, byteOrder);
        }

        var hash = Utils.String.HashFileName(name);
        var existing = ModelImporter.FindByName(stage, ModelImporter.ModelExtension, hash);
        var import = new ModelFileImport(
            stage, name, data, existing ?? ModelImporter.ChoosePlaceOfModel(stage, name + ModelImporter.ModelExtension))
        {
            IsReplacement = existing != null,
            IsConverted = isConverted
        };
        if (shared != null && ModelImporter.FindByName(shared, ModelImporter.ModelExtension, hash) != null)
        {
            import._warnings.Add(
                $"Every stage can already use another model with the name {name}. It is not known which one the game takes, so give the file a name of its own.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        import.AddTextures(model, pictures, shared);
        return import;
    }

    /// <summary>Works out the new files of the stage. With textures this takes some seconds.</summary>
    /// <exception cref="InvalidOperationException">The stage has no place for the textures.</exception>
    public IReadOnlyList<WorkspaceChange> BuildChanges()
    {
        var isSame = IsReplacement && _stage.ReadAllBytes(_path).AsSpan().SequenceEqual(_model);
        WorkspaceChange[] changes =
        [
            .. isSame ? [] : new[] { new WorkspaceChange(_path, _model) },
            .. TextureImporter.Import(_stage, _jobs)
        ];
        // What cannot be listed was already found when the files were read.
        return FindManifest([]) is { } manifest ? [.. changes, manifest] : changes;
    }

    private WorkspaceChange? FindManifest(List<string> warnings) => StageManifest.Change(
        _stage,
        _jobs.Select(job => job.List).Append(_path).Where(path => !_stage.Snapshot!.TryGetFile(path, out _)),
        [],
        warnings);

    /// <summary>
    /// The game finds the textures of a model in every list of the stage. A texture that is in one is replaced there, so
    /// that there are never two of the same name. New ones go into the list that the model names.
    /// </summary>
    private void AddTextures(Mdn model, IReadOnlyList<string> pictures, IWorkspaceCatalog? shared)
    {
        var used = model.Textures.Select(texture => unchecked((uint)texture.NameHash)).ToHashSet();
        var images = new Dictionary<uint, (string File, DdsTextureData Data)>();
        foreach (var picture in pictures)
        {
            // A name such as "face" can also be read as a hash.
            uint[] ids = [TextureImporter.GetTextureId(picture), Utils.String.HashString(Path.GetFileNameWithoutExtension(picture))];
            if (!ids.Any(id => used.Contains(id) && images.TryAdd(id, (picture, ReadPicture(picture)))))
            {
                _warnings.Add($"{Path.GetFileName(picture)} is left out, because the model needs no other texture of this name.");
            }
        }

        var lists = _stage.Snapshot!.WithExtension(ModelImporter.TextureListExtension)
            .Select(file => (file.Path, Textures: ReadIds(_stage, file.Path)))
            .ToArray();
        if (images.Count > 0 && !_stage.Snapshot.Files.Any(file => TextureContainer.IsContainer(file.Extension)))
        {
            _warnings.Add("This stage has no texture data files (.dlz or .dld), so the model comes without its textures.");
            images.Clear();
        }
        var places = images.Keys
            .SelectMany(id => lists.Where(list => list.Textures.Contains(id)).Select(list => (List: list.Path, Id: id)))
            .ToList();
        ReplacedTextures = places.Select(place => place.Id).Distinct().Count();
        var added = images.Keys.Except(places.Select(place => place.Id)).ToArray();
        var listHash = unchecked((uint)model.TxnFilenameHash);
        if (added.Length > 0)
        {
            if (FindList(lists.Select(list => list.Path), listHash) is { } list)
            {
                places.AddRange(added.Select(id => (list, id)));
                NewTextures = added.Length;
            }
            else
            {
                _warnings.Add("This stage has no texture lists (.txn), so there is no archive or folder to add one to. The model comes without its new textures.");
            }
        }
        _jobs.AddRange(places
            .GroupBy(place => place.List, place => (images[place.Id].File, place.Id))
            .Select(group => new TextureImportJob(group.Key, group.ToArray(), listHash == 0 ? null : listHash)));
        AddedBytes += images.Values.Sum(image => image.Data.MainData.Length + image.Data.MipData.Length);

        _warnings.AddRange(TextureImporter.FindProblems(images.Values.ToDictionary(image => image.File, image => image.Data)));
        FindManifest(_warnings);
        used.ExceptWith(images.Keys);
        used.ExceptWith(lists.SelectMany(list => list.Textures));
        if (used.Count > 0 && shared != null)
        {
            used.ExceptWith(shared.Snapshot!.WithExtension(ModelImporter.TextureListExtension)
                .SelectMany(file => ReadIds(shared, file.Path)));
        }
        if (used.Count > 0)
        {
            _warnings.Add(
                $"These textures of the model are neither in the stage nor among the chosen files: {string.Join(", ", used.Take(ListedTextures).Select(TxnTextureDumpService.GetName))}" +
                $"{(used.Count > ListedTextures ? $" and {used.Count - ListedTextures} more" : string.Empty)}. Choose their .dds files together with the model.");
        }
    }

    /// <summary>The list that the model names. When the stage has none, a place for a new one.</summary>
    private WorkspacePath? FindList(IEnumerable<WorkspacePath> lists, uint hash)
    {
        // The game has lists whose names are nothing but the six digits of their hash, such as c87b18.txn.
        var digits = hash.ToString("x6");
        // Most models name a list with their own name.
        var name = hash == 0
            ? Name
            : new[] { Name, TxnTextureDumpService.GetName(hash) }.FirstOrDefault(name => Utils.String.HashString(name) == hash) ?? digits;
        return ModelImporter.FindByName(_stage, ModelImporter.TextureListExtension, hash == 0 ? Utils.String.HashString(name) : hash)
               ?? lists.FirstOrDefault(list => Path.GetFileNameWithoutExtension(list.FileName).Equals(digits, StringComparison.OrdinalIgnoreCase))
               ?? ModelImporter.ChoosePlace(_stage, name + ModelImporter.TextureListExtension);
    }

    private static HashSet<uint> ReadIds(IWorkspaceCatalog stage, WorkspacePath list) =>
        ModelImporter.ReadList(stage, list).ImageInfo.Select(info => info.TexId).ToHashSet();

    private static DdsTextureData ReadPicture(string file)
    {
        try
        {
            return DdsFile.Read(file);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException(
                $"{Path.GetFileName(file)} cannot be used: {exception.Message} Save it as DXT1, DXT3 or DXT5.", exception);
        }
    }
}
