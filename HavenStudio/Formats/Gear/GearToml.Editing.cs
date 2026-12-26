using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HavenStudio.Formats.Gear;

public sealed partial class GearToml
{
    private const string Indent = "  ";

    public GearToml Add(CamoRow row) => AddRow("camos", Format(row), string.Empty);
    public GearToml Add(CamoPieceRow row, string note) => AddRow("camo_pieces", Format(row), note);
    public GearToml Add(NewPieceRow row, string note) => AddRow("new_pieces", Format(row), note);
    public GearToml Add(FitRuleRow row, string note) => AddRow("fit_rules", Format(row), note);
    public GearToml AddSkinColor(uint texture, string note) => AddRow("skin_colors", Hash(texture), note);

    /// <summary>Adds a color, and the list for the piece when it has none yet.</summary>
    /// <param name="male">The texture of the model that the colors of a new list replace or tint.</param>
    public GearToml Add(int piece, ColorRow row, uint male = 0, uint female = 0, string note = "")
    {
        if (ColorGroups.FirstOrDefault(group => group.Piece == piece) is { } known)
        {
            var close = Text.LastIndexOf(']', known.End - 1);
            return Read(InsertRow(known.Colors.LastOrDefault()?.End, close, Format(row), string.Empty));
        }
        var text = new StringBuilder(Text.TrimEnd()).Append("\n\n");
        if (note.Length > 0)
        {
            text.Append("# ").Append(note).Append('\n');
        }
        text.Append("[[colors]]\n").Append(FormatGroup(piece, male, female))
            .Append("list = [\n").Append(Indent).Append(Format(row)).Append(",\n]\n");
        return Read(KeepLineEnds(text.ToString()));
    }

    /// <summary>Says which texture of the model the colors of a piece replace or tint.</summary>
    public GearToml SetModelTextures(ColorGroup group, uint male, uint female)
    {
        var list = Text.IndexOf("list", Text.IndexOf(']', group.Start), StringComparison.Ordinal);
        var piece = Text.IndexOf("piece", group.Start, StringComparison.Ordinal);
        return Read(KeepLineEnds(Text[..piece] + FormatGroup(group.Piece, male, female) + Text[list..]));
    }

    public GearToml Replace(Placed<CamoRow> old, CamoRow row) => ReplaceRow(old, Format(row), old.Note);
    public GearToml Replace(Placed<CamoPieceRow> old, CamoPieceRow row) => ReplaceRow(old, Format(row), old.Note);
    public GearToml Replace(Placed<NewPieceRow> old, NewPieceRow row, string note) => ReplaceRow(old, Format(row), note);
    public GearToml Replace(Placed<ColorRow> old, ColorRow row) => ReplaceRow(old, Format(row), old.Note);
    public GearToml Replace(Placed<FitRuleRow> old, FitRuleRow row) => ReplaceRow(old, Format(row), old.Note);

    /// <summary>Removes a row with its comment.</summary>
    public GearToml Remove<T>(Placed<T> row)
    {
        var start = StartOfLine(row.Start);
        var end = EndOfLine(row.End);
        var isAlone = string.IsNullOrWhiteSpace(Text[start..row.Start]) &&
                      Text[row.End..end].TrimStart(',', ' ', '\t') is var rest && (rest.Length == 0 || rest[0] is '#' or '\r' or '\n');
        if (!isAlone)
        {
            (start, end) = (row.Start, row.End);
            while (end < Text.Length && Text[end] is ' ' or '\t')
            {
                end++;
            }
            if (end < Text.Length && Text[end] == ',')
            {
                end++;
            }
        }
        return Read(Text.Remove(start, end - start));
    }

    /// <summary>Removes a color. The list of the piece goes with its last one.</summary>
    public GearToml Remove(ColorGroup group, Placed<ColorRow> color) =>
        group.Colors.Count > 1 ? Remove(color) : Remove(group);

    /// <summary>Removes all colors of a piece, with the comment right above them.</summary>
    public GearToml Remove(ColorGroup group)
    {
        var start = StartOfLine(group.Start);
        while (start > 0 && StartOfLine(start - 1) is var above && Text[above..start].StartsWith('#'))
        {
            start = above;
        }
        var end = EndOfLine(group.End);
        if (end < Text.Length && EndOfLine(end) is var blank && string.IsNullOrWhiteSpace(Text[end..blank]))
        {
            end = blank;
        }
        var text = Text.Remove(start, end - start);
        return Read(start == text.Length ? text.TrimEnd() + LineEnd : text);
    }

    private string LineEnd => Text.Contains("\r\n") ? "\r\n" : "\n";

    private GearToml AddRow(string name, string row, string note)
    {
        var list = _lists[name];
        return Read(InsertRow(
            list.Items.LastOrDefault()?.Value is { } last ? EndOf(last) : null, EndOf(list) - 1, row, note));
    }

    /// <param name="last">Where the last row ends.</param>
    /// <param name="close">The bracket at the end of the list.</param>
    private string InsertRow(int? last, int close, string row, string note)
    {
        var text = Text;
        if (last is { } end && !text[end..close].Split('\n')[0].TrimStart().StartsWith(','))
        {
            text = text.Insert(end, ",");
            close++;
        }
        var line = $"{Indent}{row},{(note.Length > 0 ? $" # {note}" : string.Empty)}{LineEnd}";
        var start = StartOfLine(text, close);
        return string.IsNullOrWhiteSpace(text[start..close])
            ? text.Insert(start, line)
            : text.Insert(close, LineEnd + line);
    }

    private GearToml ReplaceRow<T>(Placed<T> old, string row, string note)
    {
        var text = Text;
        if (note != old.Note)
        {
            var end = EndOfLine(old.End);
            var line = text[old.End..end];
            var comma = line.TrimStart().StartsWith(',') ? "," : string.Empty;
            text = text.Remove(old.End, line.Length)
                .Insert(old.End, $"{comma}{(note.Length > 0 ? $" # {note}" : string.Empty)}{LineEnd}");
        }
        return Read(text.Remove(old.Start, old.End - old.Start).Insert(old.Start, row));
    }

    private string KeepLineEnds(string text) => text.ReplaceLineEndings(LineEnd);
    private int StartOfLine(int position) => StartOfLine(Text, position);
    private static int StartOfLine(string text, int position) => position == 0 ? 0 : text.LastIndexOf('\n', position - 1) + 1;
    private int EndOfLine(int position) => Text.IndexOf('\n', position) is >= 0 and var end ? end + 1 : Text.Length;

    private static string FormatGroup(int piece, uint male, uint female)
    {
        var text = new StringBuilder($"piece = {Number(piece)}\n");
        if (male != 0)
        {
            text.Append($"male = {Hash(male)}\n");
        }
        if (female != 0)
        {
            text.Append($"female = {Hash(female)}\n");
        }
        return text.ToString();
    }

    private static string Format(CamoRow row) => $"{{ texture = {Hash(row.Texture)}, name = {Quote(row.Name)} }}";

    private static string Format(CamoPieceRow row) => Table(
        [$"piece = {Number(row.Piece)}", $"first_color = {Number(row.FirstColor)}", .. Sides(row.Male, row.Female, side => Table(
            [
                .. side.Page != 0 ? new[] { $"page = {Number(side.Page)}" } : [],
                $"model_texture = {Hash(side.ModelTexture)}",
                .. side.Swap.Count > 0 ? new[] { $"swap = {Swap(side.Swap)}" } : []
            ]))]);

    private static string Format(NewPieceRow row) => Table(
        [$"piece = {Number(row.Piece)}", $"like = {Number(row.Like)}", .. Sides(row.Male, row.Female, side => Table(
            [
                $"model = {Model(side.Model)}", $"slot = {side.Page}",
                .. side.Kind is { } kind ? new[] { $"kind = {kind}" } : []
            ]))]);

    private static string Format(ColorRow row) => Table(
        [
            $"color = {Number(row.Color)}",
            row.Name != null ? $"name = {Quote(row.Name)}" : $"icon = {Number(row.Icon ?? 0)}",
            .. Sides(row.Male, row.Female, side => Table(
            [
                .. side.Page is { } page ? new[] { $"page = {Number(page)}" } : [],
                .. side.Texture is { } texture ? new[] { $"texture = {Hash(texture)}" } : [],
                .. side.Swap is { Count: > 0 } swap ? new[] { $"swap = {Swap(swap)}" } : [],
                .. side.Hue is { } hue ? new[] { $"hue = {hue}" } : [],
                .. side.Shade is { } shade ? new[] { $"shade = {shade}" } : []
            ]))
        ]);

    private static string Format(FitRuleRow row) => $"{{ like = {Model(row.Like)}, model = {Model(row.Model)} }}";

    private static IEnumerable<string> Sides<T>(T? male, T? female, Func<T, string> format) where T : class
    {
        if (male != null && male.Equals(female))
        {
            return [$"both = {format(male)}"];
        }
        return new[] { ("male", male), ("female", female) }
            .Where(side => side.Item2 != null)
            .Select(side => $"{side.Item1} = {format(side.Item2!)}");
    }

    private static string Table(IReadOnlyCollection<string> entries) =>
        entries.Count == 0 ? "{}" : $"{{ {string.Join(", ", entries)} }}";

    private static string Swap(IEnumerable<uint> textures) =>
        $"[{string.Join(", ", textures.Select(texture => texture == GearBin.CamoTexture ? $"\"{Camo}\"" : Hash(texture)))}]";

    private static string Model(GearModelName model) => model.Name is { } name ? Quote(name) : Hash(model.Hash);
    private static string Quote(string text) => $"\"{text.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
    private static string Number(int number) => $"0x{number:X2}";
    private static string Hash(uint hash) => $"0x{hash:X6}";
}
