using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Dci;
using HavenStudio.Formats.Dlz;
using HavenStudio.Formats.Platform;
using HavenStudio.Formats.Qar;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services.Game;

/// <summary>A stage that was written for another game.</summary>
/// <param name="Folder">The folder of the new stage.</param>
/// <param name="Warnings">What the user has to know before using it.</param>
public sealed record StageExport(string Folder, IReadOnlyList<string> Warnings);

/// <summary>
/// Writes a stage of MGO2 as a stage of the Arcade version, and the other way around. The new stage is a complete
/// folder of its own; the source is only read.
/// </summary>
/// <remarks>
/// What is converted and what stays follows the stage converter of savemgo (tools/stage). Scripts are copied,
/// because the two games do not have the same commands and Haven cannot translate them.
/// </remarks>
public sealed class StageExporter
{
    private const string ManifestName = ModelImporter.ManifestName;
    /// <summary>The Arcade stage that every copy of the game has, for what a stage of MGO2 lacks.</summary>
    private const string SampleStage = "n012a";
    private const string ShaderFile = "cache.vfp";

    /// <summary>Files inside archives that are known to be the same in both games.</summary>
    private static readonly HashSet<string> SameInArchives = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cnp", ".cpef", ".la2", ".lt3", ".mtar", ".mtsq", ".octl", ".octt", ".rdv", ".rvb", ".sds", ".var"
    };

    private readonly StageFiles _files = new();
    private readonly CryptoService _crypto = new();
    private readonly List<string> _warnings = [];
    private readonly SortedSet<string> _copied = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<string> _layers;
    private readonly string _name;
    private readonly Endianness _from;
    private readonly bool _toArcade;
    private DciIndex? _dci;

    private StageExporter(string folder, GameType from)
    {
        _layers = FindLayers(folder);
        _name = Path.GetFileName(folder);
        _from = from.GetByteOrder();
        _toArcade = from == GameType.MetalGearOnline2;
    }

    /// <summary>The game that a stage of this game can be written for, or null when there is none.</summary>
    public static GameType? TargetOf(GameType from) => from switch
    {
        GameType.MetalGearOnline2 => GameType.MetalGearArcade,
        GameType.MetalGearArcade => GameType.MetalGearOnline2,
        _ => null
    };

    /// <param name="folder">The folder of the stage.</param>
    /// <param name="from">The game of the stage.</param>
    /// <param name="output">The folder in which the folder of the new stage is made.</param>
    /// <param name="targetGame">The folder of the other game, for files that the stage lacks. Null when unknown.</param>
    public static StageExport Export(
        string folder, GameType from, string output, string? targetGame, CancellationToken cancellationToken = default)
    {
        if (TargetOf(from) == null)
        {
            throw new NotSupportedException($"Stages of {from.GetName()} cannot be exported.");
        }
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var exporter = new StageExporter(folder, from);
        var target = Path.Combine(Path.GetFullPath(output), exporter._name);
        if (exporter._layers.Any(layer => IsInside(target, layer) || IsInside(layer, target)))
        {
            throw new InvalidOperationException("Choose a folder outside the stage.");
        }
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            throw new InvalidOperationException($"{target} is not empty. Choose another folder.");
        }
        var files = exporter.Convert(targetGame, cancellationToken);
        exporter.Write(target, files);
        return new StageExport(target, exporter._warnings);
    }

    private static bool IsInside(string path, string folder) =>
        (path + Path.DirectorySeparatorChar).StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>
    /// The folders of a stage, the one whose files win first. MGO2 keeps the files that its updates changed under
    /// dl/p, beside the folder of the files it was released with.
    /// </summary>
    private static List<string> FindLayers(string folder)
    {
        var name = Path.GetFileName(folder);
        var stages = Path.GetDirectoryName(folder);
        var root = Path.GetDirectoryName(stages);
        if (stages == null || root == null || !Path.GetFileName(stages).Equals("stage", StringComparison.OrdinalIgnoreCase))
        {
            return [folder];
        }
        var patches = Path.GetDirectoryName(root);
        if (Path.GetFileName(root) == "p" && Path.GetFileName(patches) == "dl" &&
            Path.GetDirectoryName(patches) is { } game)
        {
            var released = Path.Combine(game, "stage", name);
            return Directory.Exists(released) ? [folder, released] : [folder];
        }
        var patch = Path.Combine(root, "dl", "p", "stage", name);
        return Directory.Exists(patch) ? [patch, folder] : [folder];
    }

    private byte[]? Read(IReadOnlyList<string> layers, string name)
    {
        var path = layers.Select(layer => Path.Combine(layer, name)).FirstOrDefault(File.Exists);
        if (path == null)
        {
            return null;
        }
        using var stream = _files.OpenRead(path);
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray();
    }

    private static List<string> Lines(byte[] manifest) =>
        Encoding.Latin1.GetString(manifest).Split('\n').Select(line => line.Trim()).ToList();

    /// <summary>The file that a line of data.cnf names, or null for directives and empty lines.</summary>
    private static string? FileOf(string line) =>
        line.Length == 0 || line.StartsWith('.') ? null : line.TrimStart('@', '?');

    private static bool Has(string name, params string[] extensions) =>
        extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    /// <returns>The files of the new stage.</returns>
    private Dictionary<string, byte[]> Convert(string? targetGame, CancellationToken cancellationToken)
    {
        var manifest = Read(_layers, ManifestName)
                       ?? throw new InvalidDataException($"The stage has no {ManifestName}.");
        var lines = Lines(manifest);
        var names = lines.Select(FileOf).OfType<string>().ToList();
        foreach (var name in names.Where(name => name != Path.GetFileName(name) || name is "." or ".."))
        {
            throw new InvalidDataException($"{ManifestName} names a file outside the stage: {name}");
        }
        if (_toArcade)
        {
            _dci = ReadDci(names);
        }

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var dropped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The Arcade version has its own shaders, and needs no .dci files once their numbers are in the textures.
            // Its bot navigation means nothing to MGO2.
            if (_toArcade ? Has(name, ".vfp", ".dci") : Has(name, ".nv2", ".zon"))
            {
                dropped.Add(name);
                continue;
            }
            if (Read(_layers, name) is not { } data)
            {
                dropped.Add(name);
                // The Arcade version lists the data of its HUD, which is not in the folder of a stage.
                if (_toArcade || !Has(name, ".afp", ".xml"))
                {
                    _warnings.Add($"{ManifestName} names {name}, which the stage does not have.");
                }
                continue;
            }
            files[name] = ConvertFile(name, data);
        }
        lines = Remove(lines, dropped);
        if (_toArcade)
        {
            AddArcadeFiles(lines, files, targetGame);
        }
        else
        {
            AddShaders(lines, files, targetGame);
        }
        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }
        files[ManifestName] = Encoding.Latin1.GetBytes(string.Join('\n', lines) + "\n");

        _warnings.Add("The scripts are copied as they are. They may use commands that the other game does not have.");
        if (_copied.Count > 0)
        {
            _warnings.Add("Copied as they are, without knowing whether the other game stores them the same way: " +
                          $"{string.Join(", ", _copied)}");
        }
        var unlisted = _layers.SelectMany(Directory.EnumerateFiles).Select(path => Path.GetFileName(path))
            .Except(names.Append(ManifestName), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (unlisted.Length > 0)
        {
            _warnings.Add($"Left out, because {ManifestName} does not name them: {string.Join(", ", unlisted)}");
        }
        return files;
    }

    private DciIndex? ReadDci(IEnumerable<string> names)
    {
        var files = new List<DciFile>();
        foreach (var name in names.Where(name => Has(name, ".dci")))
        {
            if (Read(_layers, name) is { } data)
            {
                using var stream = new MemoryStream(data, writable: false);
                files.Add(DciFile.Read(stream, _from));
            }
        }
        return files.Count > 0 ? new DciIndex(files) : null;
    }

    private byte[] ConvertFile(string name, byte[] data)
    {
        try
        {
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".geom": return GeomByteOrder.Swap(data, _from);
                case ".ptl": return PtlByteOrder.Swap(data, _from);
                case ".vlm": return VlmByteOrder.Swap(data, _from);
                case ".mdn": return MdnByteOrder.Swap(data, _from);
                case ".txn": return TxnByteOrder.Swap(data, _from);
                case ".qar": return ConvertQar(data);
                case ".dar": return ConvertDar(data);
                case ".dld": return DldByteOrder.Swap(data, _from, _dci);
                case ".dlz": return ConvertDlz(data);
                // Scripts and lists of names are the same in both games.
                case ".gcx" or ".nni": return data;
                default:
                    _copied.Add(name);
                    return data;
            }
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"{name} could not be converted. {exception.Message}", exception);
        }
    }

    private Endianness To => _from == Endianness.Big ? Endianness.Little : Endianness.Big;

    /// <summary>The table of a .qar file is big-endian in both games. Only its files change.</summary>
    private byte[] ConvertQar(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        var output = (byte[])data.Clone();
        var offset = 0;
        foreach (var entry in QarFile.Read(stream, Endianness.Big).Entries)
        {
            var content = entry.Data ?? [];
            var converted = ConvertEntry(entry.Filename ?? string.Empty, content);
            if (converted.Length != content.Length)
            {
                throw new InvalidDataException($"{entry.Filename} changes its size.");
            }
            converted.CopyTo(output, offset);
            offset += content.Length;
        }
        return output;
    }

    /// <summary>A .dar file is big-endian in both games. Only its files change.</summary>
    private byte[] ConvertDar(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        var dar = DarFile.Read(stream, Endianness.Big);
        foreach (var entry in dar.Entries)
        {
            entry.Bytes = ConvertEntry(entry.Filename, entry.Bytes ?? []);
        }
        using var output = new MemoryStream();
        DarFile.Write(output, dar, Endianness.Big);
        return output.ToArray();
    }

    private byte[] ConvertEntry(string name, byte[] data)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (SameInArchives.Contains(extension))
        {
            return data;
        }
        var converted = ConvertFile(name, data);
        // One line for each kind of file, not for each file.
        if (_copied.Remove(name))
        {
            _copied.Add($"{extension} files in archives");
        }
        return converted;
    }

    private byte[] ConvertDlz(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        using var unpacked = new MemoryStream();
        new DlzFile(input, _from).Unpack(unpacked);
        using var output = new MemoryStream();
        DlzFile.Pack(DldByteOrder.Swap(unpacked.ToArray(), _from, _dci)).Save(output, To);
        return output.ToArray();
    }

    /// <summary>Takes files out of the list, with directives that have no file left after them.</summary>
    private static List<string> Remove(List<string> lines, HashSet<string> names)
    {
        var result = new List<string>();
        var directive = -1;
        var (listed, kept) = (0, 0);
        foreach (var line in lines.Append("."))
        {
            if (line.StartsWith('.'))
            {
                if (directive >= 0 && listed > 0 && kept == 0)
                {
                    result.RemoveAt(directive);
                }
                (directive, listed, kept) = (result.Count, 0, 0);
            }
            if (FileOf(line) is { } name)
            {
                listed++;
                if (names.Contains(name))
                {
                    continue;
                }
                kept++;
            }
            result.Add(line);
        }
        result.RemoveAt(result.Count - 1);
        return result;
    }

    /// <summary>Stages of a game folder, the one of this name first.</summary>
    private IEnumerable<string> FindStages(string? game, params string[] names)
    {
        if (game == null || !Directory.Exists(game))
        {
            return [];
        }
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return names.SelectMany(name => Directory.EnumerateDirectories(game, name, options)
            .Where(folder => Path.GetFileName(Path.GetDirectoryName(folder))!
                .Equals("stage", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Adds what a stage of the Arcade version has and a stage of MGO2 does not: the data of the HUD and the
    /// navigation of the bots. Both come from the same stage of the Arcade version, if it has one.
    /// </summary>
    private void AddArcadeFiles(List<string> lines, Dictionary<string, byte[]> files, string? targetGame)
    {
        var template = FindStages(targetGame, _name, SampleStage)
            .FirstOrDefault(folder => File.Exists(Path.Combine(folder, ManifestName)));
        if (template == null)
        {
            _warnings.Add("The data of the Arcade version's HUD and the navigation of its bots are missing. " +
                          "Choose the game folder of Metal Gear Arcade in the preferences, then export again.");
            return;
        }
        var isSameStage = Path.GetFileName(template).Equals(_name, StringComparison.OrdinalIgnoreCase);
        var navigation = new List<string>();
        var shared = new List<string>();
        foreach (var line in Lines(Read([template], ManifestName)!))
        {
            if (FileOf(line) is not { } name || files.ContainsKey(name) || name != Path.GetFileName(name))
            {
                continue;
            }
            var data = Read([template], name);
            if (data == null)
            {
                // Files of the HUD are kept elsewhere in the game.
                shared.Add(line);
            }
            else if (isSameStage && Has(name, ".nv2", ".zon"))
            {
                navigation.Add(line);
                files[name] = data;
            }
        }
        var geometry = lines.FindLastIndex(line => Has(line, ".geom"));
        lines.InsertRange(geometry < 0 ? lines.Count : geometry + 1, navigation);
        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }
        lines.AddRange(shared);
        if (navigation.Count == 0)
        {
            _warnings.Add($"The Arcade version has no navigation for {_name}, so bots cannot move on this stage.");
        }
    }

    /// <summary>MGO2 keeps the shaders of a stage in the stage. They can only be taken from a stage of MGO2.</summary>
    private void AddShaders(List<string> lines, Dictionary<string, byte[]> files, string? targetGame)
    {
        if (files.ContainsKey(ShaderFile))
        {
            return;
        }
        var folders = FindStages(targetGame, _name).SelectMany(FindLayers).Distinct(StringComparer.Ordinal)
            .OrderByDescending(folder => folder.Contains(
                $"{Path.DirectorySeparatorChar}dl{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToArray();
        if (Read(folders, ShaderFile) is not { } shaders)
        {
            _warnings.Add($"MGO2 keeps the shaders of a stage in {ShaderFile}, and none was found for {_name}. " +
                          "The stage may not show correctly or not load.");
            return;
        }
        files[ShaderFile] = shaders;
        var archive = lines.FindLastIndex(line => Has(line, ".dar"));
        lines.Insert(archive < 0 ? lines.Count : archive + 1, ShaderFile);
        _warnings.Add($"{ShaderFile} comes from the {_name} of MGO2. Models that it has no shaders for may not show correctly.");
    }

    /// <summary>MGO2 encrypts the files of a stage with its name.</summary>
    private void Write(string target, Dictionary<string, byte[]> files)
    {
        Directory.CreateDirectory(target);
        foreach (var (name, data) in files)
        {
            File.WriteAllBytes(Path.Combine(target, name), _toArcade ? data : _crypto.Encrypt(data, $"stage/{_name}"));
        }
    }
}
