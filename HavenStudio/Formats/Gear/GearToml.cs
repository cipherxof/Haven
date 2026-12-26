using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tomlyn;
using Tomlyn.Syntax;

namespace HavenStudio.Formats.Gear;

/// <summary>
/// gear.toml of mgo-plugin, the source of gear.bin. An edit changes only the lines that it is about and gives a new
/// object, so comments and everything else stay as they were written.
/// </summary>
public sealed partial class GearToml
{
    public const uint LargestHash = 0xFFFFFF;

    private const string Camo = "camo";
    private static readonly string[] Lists =
        ["camos", "camo_pieces", "new_pieces", "fit_rules", "skin_colors", "skin_slots"];
    private static readonly string[] Genders = ["male", "female", "both"];

    private readonly List<GearProblem> _problems = [];
    private readonly Dictionary<string, ArraySyntax> _lists = [];
    private readonly List<ColorGroup> _groups = [];

    private GearToml(string text)
    {
        Text = text;
    }

    public string Text { get; }

    public IReadOnlyList<Placed<CamoRow>> Camos { get; private set; } = [];
    public IReadOnlyList<Placed<CamoPieceRow>> CamoPieces { get; private set; } = [];
    public IReadOnlyList<Placed<NewPieceRow>> NewPieces { get; private set; } = [];
    public IReadOnlyList<Placed<FitRuleRow>> FitRules { get; private set; } = [];
    public IReadOnlyList<Placed<uint>> SkinColors { get; private set; } = [];
    public IReadOnlyList<Placed<SkinSlotRow>> SkinSlots { get; private set; } = [];
    public IReadOnlyList<ColorGroup> ColorGroups => _groups;

    /// <summary>Rows that could not be read. They are missing in the lists.</summary>
    public IReadOnlyList<GearProblem> Problems => _problems;

    /// <exception cref="InvalidDataException">The text is not TOML.</exception>
    public static GearToml Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var document = Toml.Parse(text);
        if (document.Diagnostics.FirstOrDefault(message => message.Kind == DiagnosticMessageKind.Error) is { } error)
        {
            throw new InvalidDataException($"Line {error.Span.Start.Line + 1}: {error.Message}");
        }
        var source = new GearToml(text);
        source.ReadLists(document);
        return source;
    }

    private void ReadLists(DocumentSyntax document)
    {
        foreach (var entry in document.KeyValues)
        {
            var name = NameOf(entry.Key);
            if (!Lists.Contains(name))
            {
                Report($"Line {LineOf(entry)}: {name} is not known.");
            }
            else if (entry.Value is ArraySyntax list)
            {
                _lists[name] = list;
            }
            else
            {
                Report($"Line {LineOf(entry)}: {name} has to be a list.");
            }
        }
        foreach (var name in Lists.Where(name => !_lists.ContainsKey(name)))
        {
            Report($"The list {name} is missing.");
        }

        Camos = ReadRows("camos", (row, where) => ReadTable(row, where, ["texture", "name"], []) is { } keys
            ? new CamoRow(ReadNumber(keys["texture"], $"{where} texture", LargestHash, 1), ReadName(keys["name"], where))
            : null);
        CamoPieces = ReadRows("camo_pieces", ReadCamoPiece);
        NewPieces = ReadRows("new_pieces", ReadNewPiece);
        FitRules = ReadRows("fit_rules", (row, where) => ReadTable(row, where, ["like", "model"], []) is { } keys
            ? new FitRuleRow(ReadModel(keys["like"], where), ReadModel(keys["model"], where))
            : null);
        SkinColors = ReadRows("skin_colors", (row, where) => new Box<uint>(ReadNumber(row, where, LargestHash, 1)))
            .Select(row => new Placed<uint>(row.Row.Value, row.Start, row.End, row.Note)).ToArray();
        SkinSlots = ReadRows("skin_slots", (row, where) => ReadTable(row, where, [], ["base", "plain"]) is { } keys
            ? new SkinSlotRow(
                keys.TryGetValue("base", out var texture) ? ReadNumber(texture, where, LargestHash) : null,
                keys.TryGetValue("plain", out var plain) ? ReadNumber(plain, where, LargestHash) : null)
            : null);

        foreach (var table in document.Tables)
        {
            if (table is TableArraySyntax && NameOf(table.Name) == "colors")
            {
                ReadColorGroup(table);
            }
            else
            {
                Report($"Line {LineOf(table)}: the table {NameOf(table.Name)} is not known.");
            }
        }
    }

    private CamoPieceRow? ReadCamoPiece(SyntaxNode row, string where)
    {
        if (ReadTable(row, where, ["piece", "first_color"], Genders) is not { } keys)
        {
            return null;
        }
        var (male, female) = ReadGenders(keys, where, (side, place) =>
            ReadTable(side, place, ["model_texture"], ["page", "swap"]) is { } values
                ? new CamoSide(
                    values.TryGetValue("page", out var page) ? (int)ReadNumber(page, $"{place} page", ushort.MaxValue) : 0,
                    ReadNumber(values["model_texture"], $"{place} model_texture", LargestHash, 1),
                    values.TryGetValue("swap", out var swap) ? ReadSwap(swap, place, allowsCamo: true) : [])
                : null);
        return new CamoPieceRow(
            (int)ReadNumber(keys["piece"], $"{where} piece", byte.MaxValue),
            (int)ReadNumber(keys["first_color"], $"{where} first_color", GearCompiler.LastMenuColor), male, female);
    }

    private NewPieceRow? ReadNewPiece(SyntaxNode row, string where)
    {
        if (ReadTable(row, where, ["piece", "like"], Genders) is not { } keys)
        {
            return null;
        }
        var (male, female) = ReadGenders(keys, where, (side, place) =>
            ReadTable(side, place, ["model", "slot"], ["kind"]) is { } values
                ? new NewPieceSide(
                    ReadModel(values["model"], $"{place} model"),
                    (int)ReadNumber(values["slot"], $"{place} slot", ushort.MaxValue),
                    values.TryGetValue("kind", out var kind) ? (int)ReadNumber(kind, $"{place} kind", 3) : null)
                : null);
        return new NewPieceRow(
            (int)ReadNumber(keys["piece"], $"{where} piece", byte.MaxValue),
            (int)ReadNumber(keys["like"], $"{where} like", byte.MaxValue), male, female);
    }

    private void ReadColorGroup(TableSyntaxBase table)
    {
        var where = $"The colors in line {LineOf(table)}";
        if (ReadKeys(table.Items, table, where, ["piece", "list"], Genders) is not { } keys)
        {
            return;
        }
        if (keys["list"] is not ArraySyntax list)
        {
            Report($"{where}: list has to be a list.");
            return;
        }
        var colors = ReadRows(list, "colors", ReadColor);
        _groups.Add(new ColorGroup(
            (int)ReadNumber(keys["piece"], $"{where} piece", byte.MaxValue), ReadTexture("male"), ReadTexture("female"),
            colors, table.Span.Start.Offset, EndOf(list)));

        uint ReadTexture(string gender) =>
            keys.TryGetValue(gender, out var texture) || keys.TryGetValue("both", out texture)
                ? ReadNumber(texture, $"{where} {gender}", LargestHash)
                : 0;
    }

    private ColorRow? ReadColor(SyntaxNode row, string where)
    {
        if (ReadTable(row, where, ["color"], ["name", "icon", .. Genders]) is not { } keys)
        {
            return null;
        }
        var hasName = keys.TryGetValue("name", out var name);
        var hasIcon = keys.TryGetValue("icon", out var icon);
        if (hasName == hasIcon)
        {
            Report($"{where}: a color needs a name, or the icon of one of the game's own.");
            return null;
        }
        var (male, female) = ReadGenders(keys, where, (side, place) =>
            ReadTable(side, place, [], ["page", "texture", "swap", "hue", "shade"]) is { } values
                ? new ColorSide(
                    (int?)Find(values, "page", place, ushort.MaxValue), Find(values, "texture", place, LargestHash),
                    values.TryGetValue("swap", out var swap) ? ReadSwap(swap, place, allowsCamo: false) : null,
                    (int?)Find(values, "hue", place, 1000), (int?)Find(values, "shade", place, 1000))
                : null);
        return new ColorRow(
            (int)ReadNumber(keys["color"], $"{where} color", byte.MaxValue),
            hasName ? ReadName(name!, where) : null,
            hasIcon ? (int)ReadNumber(icon!, $"{where} icon", GearBin.FirstIcon - 1) : null, male, female);

        uint? Find(Dictionary<string, SyntaxNode> values, string key, string place, uint highest) =>
            values.TryGetValue(key, out var value) ? ReadNumber(value, $"{place} {key}", highest) : null;
    }

    private (T? Male, T? Female) ReadGenders<T>(
        Dictionary<string, SyntaxNode> keys, string where, Func<SyntaxNode, string, T?> read) where T : class
    {
        var hasBoth = keys.TryGetValue("both", out var both);
        if (hasBoth && (keys.ContainsKey("male") || keys.ContainsKey("female")))
        {
            Report($"{where}: use either both, or male and female.");
        }
        if (hasBoth)
        {
            var side = read(both!, where);
            return (side, side);
        }
        if (!keys.ContainsKey("male") && !keys.ContainsKey("female"))
        {
            Report($"{where}: needs male, female or both.");
        }
        return (keys.TryGetValue("male", out var male) ? read(male, $"{where} male") : null,
            keys.TryGetValue("female", out var female) ? read(female, $"{where} female") : null);
    }

    private IReadOnlyList<Placed<T>> ReadRows<T>(string name, Func<SyntaxNode, string, T?> read) where T : class =>
        _lists.TryGetValue(name, out var list) ? ReadRows(list, name, read) : [];

    private List<Placed<T>> ReadRows<T>(ArraySyntax list, string name, Func<SyntaxNode, string, T?> read) where T : class
    {
        var rows = new List<Placed<T>>();
        foreach (var item in list.Items)
        {
            if (item.Value is { } value && read(value, $"{name}, line {LineOf(value)}") is { } row)
            {
                var end = EndOf(value);
                rows.Add(new Placed<T>(row, value.Span.Start.Offset, end, ReadNote(end)));
            }
        }
        return rows;
    }

    /// <summary>The comment after a row, up to the end of its line.</summary>
    private string ReadNote(int end)
    {
        var rest = Text.AsSpan(end);
        var line = rest[..(rest.IndexOf('\n') is >= 0 and var length ? length : rest.Length)].TrimStart(", \t");
        return line.StartsWith("#") ? line[1..].Trim().ToString() : string.Empty;
    }

    private Dictionary<string, SyntaxNode>? ReadTable(SyntaxNode node, string where, string[] required, string[] optional)
    {
        if (node is InlineTableSyntax table)
        {
            return ReadKeys(table.Items.Select(item => item.KeyValue).OfType<KeyValueSyntax>(), table, where, required, optional);
        }
        Report($"{where}: expected {{ … }}.");
        return null;
    }

    private Dictionary<string, SyntaxNode>? ReadKeys(
        IEnumerable<KeyValueSyntax> entries, SyntaxNode table, string where, string[] required, string[] optional)
    {
        var keys = entries.Where(entry => entry.Value != null)
            .ToDictionary(entry => NameOf(entry.Key), entry => (SyntaxNode)entry.Value!);
        var missing = required.Where(key => !keys.ContainsKey(key)).ToArray();
        var unknown = keys.Keys.Except(required).Except(optional).ToArray();
        if (missing.Length > 0)
        {
            Report($"{where}: {string.Join(", ", missing)} is missing.");
        }
        if (unknown.Length > 0)
        {
            Report($"{where}: {string.Join(", ", unknown)} is not known.");
        }
        return missing.Length + unknown.Length == 0 ? keys : null;
    }

    private List<uint> ReadSwap(SyntaxNode node, string where, bool allowsCamo)
    {
        if (node is not ArraySyntax list || list.Items.ChildrenCount is not (0 or 2 or 4))
        {
            Report($"{where}: swap is [from, to] or [from, to, from, to].");
            return [];
        }
        return list.Items.Select((item, index) =>
            allowsCamo && index % 2 == 1 && item.Value is StringValueSyntax { Value: Camo }
                ? GearBin.CamoTexture
                : ReadNumber(item.Value!, $"{where} swap", LargestHash)).ToList();
    }

    private uint ReadNumber(SyntaxNode node, string where, uint highest, uint lowest = 0)
    {
        if (node is IntegerValueSyntax { Value: var number } && number >= lowest && number <= highest)
        {
            return (uint)number;
        }
        Report($"{where}: expected a number from 0x{lowest:X} to 0x{highest:X}.");
        return 0;
    }

    private GearModelName ReadModel(SyntaxNode node, string where)
    {
        if (node is not StringValueSyntax { Value: { Length: > 0 } name })
        {
            return ReadNumber(node, where, LargestHash);
        }
        if (name.All(char.IsAscii))
        {
            return new GearModelName(name, Utils.String.HashString(name));
        }
        Report($"{where}: the name of a model has only plain characters.");
        return 0;
    }

    private string ReadName(SyntaxNode node, string where)
    {
        if (node is StringValueSyntax { Value: { } name } && IsName(name))
        {
            return name;
        }
        Report($"{where}: a name has 1 to {GearCompiler.LongestName} plain characters.");
        return "?";
    }

    /// <summary>Whether both games can show a name.</summary>
    public static bool IsName(string name) =>
        name.Length is > 0 and <= GearCompiler.LongestName && name.All(letter => letter is >= ' ' and <= '~');

    private void Report(string text) => _problems.Add(new GearProblem(IsError: true, text));

    private static string NameOf(KeySyntax? key) => key?.ToString().Trim() ?? string.Empty;
    private static int LineOf(SyntaxNode node) => node.Span.Start.Line + 1;
    private static int EndOf(SyntaxNode node) => node.Span.End.Offset + 1;

    private sealed record Box<T>(T Value);
}
