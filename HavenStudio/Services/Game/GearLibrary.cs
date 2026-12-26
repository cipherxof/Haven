using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Dlz;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gear;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Slot;
using HavenStudio.Formats.Txn;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;
using OpenTK.Mathematics;
using Serilog;

namespace HavenStudio.Services.Game;

/// <summary>A page that a piece or a color needs.</summary>
/// <param name="Models">The hashes of the models in the page.</param>
/// <param name="MainMemory">What the game reads into the buffer of the page, in bytes.</param>
/// <param name="Buffer">How large that buffer is. 0 when the game folder does not say it.</param>
/// <param name="VideoMemory">What the textures need, in bytes.</param>
public sealed record GearPage(
    string File, int Number, IReadOnlyList<uint> Models, IReadOnlyList<uint> Textures, long MainMemory, long Buffer, long VideoMemory);

/// <summary>How many buffers the game has for the pages of a slot file, and how large each of them is.</summary>
public sealed record GearBuffers(int Count, long Size);

/// <summary>A model with the textures of a color.</summary>
/// <param name="MissingTextures">Textures of the color that are in none of the files that the game loads for it.</param>
public sealed record GearLook(ModelPicture? Picture, IReadOnlyList<uint> MissingTextures);

/// <summary>
/// Reads the models and textures of gear from the game. Those of most places are in slot files, and the script of each
/// stage has a table that says where in the file a page is. Clothes and faces are in the stage that is always loaded.
/// </summary>
public sealed class GearLibrary
{
    private const string TableStage = "lobby";
    private const string ScriptName = "scenerio.gcx";
    private const int OpenPageLimit = 16;
    private const string PageMapName = "mgo2_slots.txt";
    private const string SlotPrefix = "slot_online_";
    private const string UpdatesFolder = "dl/p/";
    /// <summary>"segs" at the start of compressed texture data.</summary>
    private const uint CompressedMark = 0x73656773;

    private static readonly ILogger Log = Serilog.Log.ForContext<GearLibrary>();

    /// <summary>The options of the script command with the tables, which are hashes of their names.</summary>
    private static readonly Dictionary<long, string> TableNames = new()
    {
        [0x35A084] = "head",
        [0x65A2DA] = "chest",
        [0xA232DB] = "waist",
        [0x359224] = "hand",
        [0x34CA54] = "foot",
        [0x01A2E3] = "etc",
        [0xC9B71D] = "upper_color",
        [0x747454] = "head_color",
        [0xD77479] = "chest_color",
        [0xEB3D79] = "waist_color",
        [0x7466F1] = "foot_color",
        [0x9B53C5] = "facepaint"
    };

    private readonly Endianness _byteOrder;
    private readonly IWorkspaceCatalog? _shared;
    private readonly IReadOnlyDictionary<uint, WorkspacePath> _sharedModels;
    private readonly MdnTextureResolver _sharedTextures = new();
    private readonly Dictionary<string, string> _slotPaths;
    private readonly Dictionary<string, IReadOnlyList<int>> _tables;
    private readonly Dictionary<string, GearBuffers> _buffers;
    private readonly Dictionary<string, SlotFile?> _files = [];
    /// <summary>Not behind the lock, so that the window can ask for sizes while a picture is drawn.</summary>
    private readonly ConcurrentDictionary<(string File, int Number), GearPage?> _pages = [];
    /// <summary>Unpacked textures are large, so only those of the last pages stay in the memory.</summary>
    private readonly List<OpenPage> _openPages = [];
    private readonly object _lock = new();
    /// <summary>Reading the shared textures takes a second or more. Pictures that need none of them do not wait for it.</summary>
    private readonly object _sharedLock = new();

    private sealed record OpenPage(string Name, int Number, SlotFile File, SlotPage Page, List<TxnFile> Lists, List<DldFile> Data);

    private GearLibrary(
        Endianness byteOrder,
        IWorkspaceCatalog? shared,
        Dictionary<string, string> slotPaths,
        Dictionary<string, IReadOnlyList<int>> tables,
        Dictionary<string, GearBuffers> buffers)
    {
        _byteOrder = byteOrder;
        _shared = shared;
        _slotPaths = slotPaths;
        _tables = tables;
        _buffers = buffers;
        _sharedModels = shared?.Snapshot is { } files
            ? ProjectModelLoader.BuildPathLookup(files)
            : new Dictionary<uint, WorkspacePath>();
    }

    /// <summary>Whether the game folder has gear that can be shown.</summary>
    public bool HasPages => _tables.Count > 0 && _slotPaths.Count > 0;

    /// <summary>How many pages the game has for a slot file. Page 0 is empty.</summary>
    public int CountPages(string file) => _tables.TryGetValue(file, out var table) ? table.Count : 0;

    /// <param name="shared">The stage that is always loaded.</param>
    /// <exception cref="InvalidDataException">The script of the lobby cannot be read.</exception>
    public static GearLibrary Open(GameIndex index, IWorkspaceCatalog? shared, Endianness byteOrder)
    {
        ArgumentNullException.ThrowIfNull(index);
        var slotPaths = index.Files
            .Where(file => Path.GetFileName(file.Path).StartsWith(SlotPrefix, StringComparison.OrdinalIgnoreCase) &&
                           file.Path.EndsWith(".slot", StringComparison.OrdinalIgnoreCase))
            // Updates have files of their own, which replace those of the release.
            .OrderByDescending(file => file.Path.Replace('\\', '/').Contains(UpdatesFolder, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(file => Path.GetFileName(file.Path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                file => Path.GetFileNameWithoutExtension(file.Path)[SlotPrefix.Length..].ToLowerInvariant(),
                file => Path.Combine(index.Root, file.Path));
        var tables = index.Stages.FirstOrDefault(stage => stage.Name.Equals(TableStage, StringComparison.OrdinalIgnoreCase)) is { } lobby
            ? ReadTables(StageFolders.Find(lobby.Folder).GetCopies(ScriptName).FirstOrDefault(File.Exists))
            : [];
        if (index.Files.FirstOrDefault(file => Path.GetFileName(file.Path) == PageMapName) is { } map)
        {
            MoveSectors(tables, Path.Combine(index.Root, map.Path));
        }
        return new GearLibrary(byteOrder, shared, slotPaths, tables, ReadBuffers(shared));
    }

    public GearBuffers? GetBuffers(string file) => _buffers.GetValueOrDefault(file);

    /// <summary>
    /// What a page holds and needs of the memory. Null when the game has no such page. This takes a moment, unless
    /// <see cref="GetPages"/> read all pages before.
    /// </summary>
    public GearPage? GetPage(string? file, int number)
    {
        if (file == null || number <= 0 || number >= CountPages(file))
        {
            return null;
        }
        if (_pages.TryGetValue((file, number), out var known))
        {
            return known;
        }
        lock (_lock)
        {
            return _pages[(file, number)] = Find(file, number) is var (slot, content) ? Measure(file, number, slot, content) : null;
        }
    }

    /// <summary>All pages of a slot file that the game has a number for.</summary>
    public IReadOnlyList<GearPage> GetPages(string file) => Enumerable.Range(1, Math.Max(0, CountPages(file) - 1))
        .Select(number => GetPage(file, number)).OfType<GearPage>().ToArray();

    /// <summary>Whether the model is in the page, or always loaded.</summary>
    public bool HasModel(uint model, GearPage? page) => page?.Models.Contains(model) == true || _sharedModels.ContainsKey(model);

    /// <summary>The always loaded model has no page. This is its size.</summary>
    public long GetSharedModelSize(uint model) =>
        _sharedModels.TryGetValue(model, out var path) && _shared!.Snapshot!.TryGetFile(path, out var file) ? file.Length : 0;

    /// <summary>Puts a model together with the textures of a color. This takes a moment.</summary>
    public GearLook Read(GearPlace place, GearPiece piece, GearColor? color)
    {
        var replaced = color != null && piece.Kind != GearColorKind.Tint
            ? color.Replacements.GroupBy(pair => pair.From).ToDictionary(group => group.Key, group => group.First().To)
            : [];
        Mdn model;
        uint[] own;
        Dictionary<uint, ResolvedTexture> found;
        lock (_lock)
        {
            var modelPage = Open(place.PageFile, piece.Page);
            var colorPage = color == null ? null : Open(place.ColorFile, color.Page);
            if (ReadModel(piece.Model, modelPage) is not { } read)
            {
                return new GearLook(null, []);
            }
            model = read;
            own = model.Textures.Select(texture => (uint)texture.NameHash).Distinct().ToArray();
            found = ReadTextures(own.Concat(replaced.Values), new[] { modelPage, colorPage }.OfType<OpenPage>().ToArray());
        }
        AddSharedTextures(found, own.Concat(replaced.Values));
        // The rest takes the longest and needs none of the files, so several pictures can be made at the same time.
        var textures = own
            .Select(hash => (Hash: hash, Shown: replaced.TryGetValue(hash, out var other) && found.ContainsKey(other) ? other : hash))
            .Where(texture => found.ContainsKey(texture.Shown))
            .ToDictionary(texture => texture.Hash, texture => found[texture.Shown]);
        var missing = replaced.Where(pair => own.Contains(pair.Key) && !found.ContainsKey(pair.Value))
            .Select(pair => pair.Value).ToArray();
        var tint = new Vector2((color?.From1 ?? 0) / 1000f, (color?.To1 ?? 0) / 1000f);
        var tints = color != null && piece.Kind == GearColorKind.Tint
            ? new[] { color.ModelTexture, color.Texture }.Where(material => material != 0).Distinct().ToDictionary(material => material, _ => tint)
            : null;
        return new GearLook(ModelPicture.Create(model, textures, tints), missing);
    }

    /// <summary>Reads the textures that are always loaded, which the first picture would wait for.</summary>
    public void PrepareSharedTextures()
    {
        if (_shared != null)
        {
            lock (_sharedLock)
            {
                _sharedTextures.TryResolveAll([], _shared, out _);
            }
        }
    }

    /// <summary>What a color can change on a model: the texture of its pattern, or the material with it.</summary>
    /// <returns>Null when the model has no pattern.</returns>
    public (uint Texture, uint Material)? FindPattern(GearPlace place, GearPiece piece)
    {
        lock (_lock)
        {
            if (ReadModel(piece.Model, Open(place.PageFile, piece.Page)) is not { } model)
            {
                return null;
            }
            return model.Materials
                .Select(material => (Texture: ModelPicture.GetPatternTexture(material), Material: (uint)material.NameHash))
                .Where(pattern => pattern.Texture >= 0 && pattern.Texture < model.Textures.Count)
                .Select(pattern => ((uint, uint)?)((uint)model.Textures[pattern.Texture].NameHash, pattern.Material))
                .FirstOrDefault();
        }
    }

    private Mdn? ReadModel(uint hash, OpenPage? page)
    {
        if (page?.Page.Resources.FirstOrDefault(entry => entry.Type == SlotFile.ModelType && entry.Hash == hash) is { } resource)
        {
            using var stream = page.File.Open(resource);
            return MdnFile.Read(stream);
        }
        if (_sharedModels.TryGetValue(hash, out var path))
        {
            using var stream = _shared!.OpenRead(path);
            return MdnFile.Read(stream);
        }
        return null;
    }

    private static Dictionary<uint, ResolvedTexture> ReadTextures(IEnumerable<uint> hashes, IReadOnlyList<OpenPage> pages)
    {
        var found = new Dictionary<uint, ResolvedTexture>();
        foreach (var hash in hashes)
        {
            foreach (var page in pages)
            {
                foreach (var list in page.Lists)
                {
                    if (!found.ContainsKey(hash) && MdnTextureResolver.TryResolve(list, page.Data, hash, out var texture))
                    {
                        found[hash] = texture;
                    }
                }
            }
        }
        return found;
    }

    private void AddSharedTextures(Dictionary<uint, ResolvedTexture> found, IEnumerable<uint> hashes)
    {
        var others = hashes.Where(hash => !found.ContainsKey(hash)).Distinct().ToArray();
        if (others.Length == 0 || _shared == null)
        {
            return;
        }
        Dictionary<uint, ResolvedTexture> shared;
        lock (_sharedLock)
        {
            _sharedTextures.TryResolveAll(others, _shared, out shared);
        }
        foreach (var (hash, texture) in shared)
        {
            found[hash] = texture;
        }
    }

    private (SlotFile File, SlotPage Page)? Find(string file, int number)
    {
        if (number <= 0 || !_tables.TryGetValue(file, out var table) || number >= table.Count)
        {
            return null;
        }
        if (!_files.TryGetValue(file, out var slot))
        {
            try
            {
                slot = _slotPaths.TryGetValue(file, out var path) ? SlotFile.Read(File.ReadAllBytes(path)) : null;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Log.Warning(exception, "Failed to read the slot file {File}", file);
            }
            _files[file] = slot;
        }
        return slot?.Pages.FirstOrDefault(page => page.Sector == table[number]) is { } found ? (slot, found) : null;
    }

    private GearPage? Measure(string file, int number, SlotFile slot, SlotPage page)
    {
        try
        {
            var textures = new List<uint>();
            long video = 0;
            foreach (var resource in page.Resources.Where(resource => resource.Type == SlotFile.TextureListType))
            {
                using var stream = slot.Open(resource);
                textures.AddRange(new TxnFile(stream, _byteOrder).ImageInfo.Select(texture => texture.TexId));
            }
            foreach (var resource in page.Resources.Where(resource => resource.Type == SlotFile.TextureDataType))
            {
                using var stream = slot.Open(resource);
                video += IsCompressed(stream) ? new DlzFile(stream, _byteOrder).UnpackedSize : resource.Length;
            }
            return new GearPage(
                file, number,
                page.Resources.Where(resource => resource.Type == SlotFile.ModelType).Select(resource => resource.Hash).ToArray(),
                textures.Distinct().ToArray(), page.LoadedSize, GetBuffers(file)?.Size ?? 0, video);
        }
        catch (InvalidDataException exception)
        {
            Log.Warning(exception, "Failed to read page {Number} of {File}", number, file);
            return null;
        }
    }

    private OpenPage? Open(string? file, int number)
    {
        var known = _openPages.FindIndex(page => page.Name == file && page.Number == number);
        if (known >= 0)
        {
            var page = _openPages[known];
            _openPages.RemoveAt(known);
            _openPages.Insert(0, page);
            return page;
        }
        if (file == null || Find(file, number) is not var (slot, content))
        {
            return null;
        }
        try
        {
            var page = Read(file, number, slot, content);
            _openPages.Insert(0, page);
            if (_openPages.Count > OpenPageLimit)
            {
                _openPages.RemoveAt(OpenPageLimit);
            }
            return page;
        }
        catch (InvalidDataException exception)
        {
            Log.Warning(exception, "Failed to read the textures in page {Number} of {File}", number, file);
            return null;
        }
    }

    private OpenPage Read(string file, int number, SlotFile slot, SlotPage page)
    {
        var lists = new List<(uint Hash, TxnFile File)>();
        var data = new List<DldFile>();
        foreach (var resource in page.Resources)
        {
            if (resource.Type == SlotFile.TextureListType)
            {
                using var stream = slot.Open(resource);
                lists.Add((resource.Hash, new TxnFile(stream, _byteOrder)));
            }
            else if (resource.Type == SlotFile.TextureDataType)
            {
                using var stream = slot.Open(resource);
                data.Add(ReadTextureData(stream));
            }
        }
        var known = data.SelectMany(container => container.Textures).Select(texture => texture.HashId).ToHashSet();
        foreach (var (hash, list) in lists.Where(list => known.Contains(list.Hash)))
        {
            // Some pages of SaveMGO have the number of another list here, but the data has the one of this list.
            foreach (var texture in list.ImageInfo.Where(texture => !known.Contains(texture.TriId)))
            {
                texture.TriId = hash;
            }
        }
        return new OpenPage(file, number, slot, page, lists.Select(list => list.File).ToList(), data);
    }

    /// <summary>
    /// Most pages have compressed texture data. The others have one texture, and old data in the rest of the sector.
    /// </summary>
    private DldFile ReadTextureData(Stream stream)
    {
        if (IsCompressed(stream))
        {
            return TextureContainer.Read(stream, ".dlz", _byteOrder);
        }
        using var reader = new EndianBinaryReader(stream, _byteOrder, leaveOpen: true);
        return new DldFile { Textures = [new DldTexture(reader)] };
    }

    private bool IsCompressed(Stream stream)
    {
        using var reader = new EndianBinaryReader(stream, _byteOrder, leaveOpen: true);
        var isCompressed = reader.ReadUInt32() == CompressedMark;
        stream.Position = 0;
        return isCompressed;
    }

    /// <summary>Reads the sector of every page from the script.</summary>
    private static Dictionary<string, IReadOnlyList<int>> ReadTables(string? script)
    {
        var tables = new Dictionary<string, IReadOnlyList<int>>();
        if (script == null)
        {
            return tables;
        }
        using var stream = new StageFiles().OpenRead(script);
        using var data = new MemoryStream();
        stream.CopyTo(data);
        var container = GclContainer.Read(data.ToArray());
        var command = container.Slots.Select(slot => slot.Body).SelectMany(WithChildren).FirstOrDefault(node =>
            node.Kind == GclKind.Command && OptionsOf(node).Count(option => TableNames.ContainsKey(option.Value)) > 1);
        foreach (var option in command == null ? [] : OptionsOf(command))
        {
            var start = WithChildren(option).FirstOrDefault(node => node is { Kind: GclKind.Literal, Type: GclLiteral.Resource });
            if (start == null || !TableNames.TryGetValue(option.Value, out var name))
            {
                continue;
            }
            // Rows of page number, sector and size. The table ends where the numbers do not go on.
            var sectors = new List<int>();
            for (var index = (int)start.Value; index < container.Resources.Count; index++)
            {
                if (ReadRow(container.Resources[index], container.Dialect) is not [var number, var sector, _] ||
                    number != sectors.Count)
                {
                    break;
                }
                sectors.Add((int)(sector & 0xFFFFFF));
            }
            tables[name] = sectors;
        }
        return tables;
    }

    private static IEnumerable<GclNode> OptionsOf(GclNode command) =>
        command.Arguments.Concat(command.Body).Where(node => node.Kind == GclKind.Option);

    private static IEnumerable<GclNode> WithChildren(GclNode node) =>
        node.Arguments.Concat(node.Body).SelectMany(WithChildren).Prepend(node);

    private static long[]? ReadRow(GclResource resource, GclDialect dialect)
    {
        if (resource.IsString || resource.Data.Length == 0)
        {
            return null;
        }
        try
        {
            return new GclBytecodeReader(resource.Data, 0, dialect).ReadSequence(resource.Data.Length)
                .Where(node => !node.IsEnd).Select(node => node.Value).ToArray();
        }
        catch (InvalidDataException)
        {
            // The resources behind the table can be of any kind.
            return null;
        }
    }

    /// <summary>
    /// The native PC version uses the scripts of the PS3, but its slot files are larger. It has a list that gives each
    /// sector of the PS3 its place there.
    /// </summary>
    private static void MoveSectors(Dictionary<string, IReadOnlyList<int>> tables, string map)
    {
        var places = File.ReadLines(map)
            .Where(line => line.StartsWith(SlotPrefix, StringComparison.Ordinal))
            .Select(line => line.Split(' '))
            .Where(row => row.Length >= 3)
            .ToDictionary(row => (row[0][SlotPrefix.Length..], ToNumber(row[1])), row => ToNumber(row[2]));
        foreach (var (name, sectors) in tables.ToArray())
        {
            tables[name] = sectors.Select(sector => places.GetValueOrDefault((name, sector), sector)).ToArray();
        }

        static int ToNumber(string text) => int.Parse(text, CultureInfo.InvariantCulture);
    }

    /// <summary>The page buffers of each slot file, from lines such as ".slot slot_online_head 16 884736".</summary>
    private static Dictionary<string, GearBuffers> ReadBuffers(IWorkspaceCatalog? shared)
    {
        if (shared?.Snapshot?.Files.FirstOrDefault(file =>
                file.RelativePath.Equals(ModelImporter.ManifestName, StringComparison.OrdinalIgnoreCase)) is not { } manifest)
        {
            return [];
        }
        var buffers = new Dictionary<string, GearBuffers>();
        foreach (var line in Encoding.Latin1.GetString(shared.ReadAllBytes(manifest.Path)).Split('\n'))
        {
            if (line.Trim().Split(' ') is [".slot", var name, var pages, var size] && name.StartsWith(SlotPrefix, StringComparison.Ordinal) &&
                long.TryParse(size, CultureInfo.InvariantCulture, out var bytes) &&
                int.TryParse(pages, CultureInfo.InvariantCulture, out var count) && count > 0)
            {
                buffers[name[SlotPrefix.Length..]] = new GearBuffers(count, bytes / count);
            }
        }
        return buffers;
    }
}
