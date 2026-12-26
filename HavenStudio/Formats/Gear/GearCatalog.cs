using System.Collections.Generic;
using System.Linq;

namespace HavenStudio.Formats.Gear;

public enum GearOrigin
{
    Game,
    Camo,
    Custom
}

/// <summary>A color as the game shows it.</summary>
/// <param name="IsHidden">The game has a color with the same number, so this one is never shown.</param>
public sealed record GearColorEntry(GearColor Color, string Name, GearOrigin Origin, bool IsHidden = false);

/// <summary>All gear that players can have: the one that comes with the game, and the one of gear.toml.</summary>
public sealed class GearCatalog
{
    private readonly StockGear _stock;
    private readonly GearToml _source;
    private readonly GearBin _bin;
    private readonly Dictionary<GearGender, Dictionary<int, GearPiece>> _newPieces = [];

    public GearCatalog(StockGear stock, GearToml source, GearBin bin)
    {
        (_stock, _source, _bin) = (stock, source, bin);
        foreach (var gender in new[] { GearGender.Male, GearGender.Female })
        {
            _newPieces[gender] = source.NewPieces
                .Where(placed => placed.Row[gender] != null)
                .DistinctBy(placed => placed.Row.Piece)
                .ToDictionary(placed => placed.Row.Piece, placed => ToPiece(placed.Row, placed.Note, gender)!);
        }
    }

    public IEnumerable<int> Numbers => _stock.GetPieces(GearGender.Male).Keys
        .Concat(_stock.GetPieces(GearGender.Female).Keys)
        .Concat(_source.NewPieces.Select(placed => placed.Row.Piece))
        .Distinct();

    /// <summary>Null when this gender cannot wear the piece.</summary>
    public GearPiece? GetPiece(GearGender gender, int number) =>
        _stock.GetPieces(gender).TryGetValue(number, out var piece) ? piece : _newPieces[gender].GetValueOrDefault(number);

    /// <summary>What a row of gear.toml adds for a gender.</summary>
    public GearPiece? ToPiece(NewPieceRow row, string note, GearGender gender) => row[gender] is { } side
        ? new GearPiece(
            row.Piece, side.Model.Hash, side.Page,
            side.Kind ?? _stock.GetPieces(gender).GetValueOrDefault(row.Like)?.Kind ?? GearColorKind.None, note)
        : null;

    /// <summary>The colors of a piece by their numbers.</summary>
    public IReadOnlyList<GearColorEntry> GetColors(GearGender gender, int piece)
    {
        var colors = _stock.GetColors(gender, piece)
            .Select(color => new GearColorEntry(color, NameOf(color.Icon, piece), GearOrigin.Game))
            .ToList();
        foreach (var row in _source.CamoPieces.Select(placed => placed.Row).Where(row => row.Piece == piece))
        {
            if (row[gender] is { } side)
            {
                colors.AddRange(_source.Camos.Select((camo, index) => Entry(
                    ToColor(piece, row.FirstColor + index, side, camo.Row.Texture), camo.Row.Name, GearOrigin.Camo)));
            }
        }
        foreach (var group in _source.ColorGroups.Where(group => group.Piece == piece))
        {
            colors.AddRange(group.Colors.Select(placed => placed.Row)
                .Where(row => row[gender] != null)
                .Select(row => Entry(
                    ToColor(piece, row, group[gender], gender), row.Name ?? NameOf(row.Icon ?? 0, piece), GearOrigin.Custom)));
        }
        return colors.OrderBy(color => color.Color.Number).ToList();

        GearColorEntry Entry(GearColor color, string name, GearOrigin origin) =>
            new(color, name, origin, _stock.HasColor(gender, piece, color.Number));
    }

    public static GearColor ToColor(int piece, int number, CamoSide side, uint camo)
    {
        var swap = side.Swap.Select(texture => texture == GearBin.CamoTexture ? camo : texture).Concat(new uint[4]).ToArray();
        return new GearColor(piece, number, 0, side.Page, side.ModelTexture, camo, swap[0], swap[1], swap[2], swap[3]);
    }

    public static GearColor ToColor(int piece, ColorRow row, uint modelTexture, GearGender gender)
    {
        var side = row[gender] ?? new ColorSide();
        var values = side.IsTint
            ? [(uint)(side.Hue ?? 0), (uint)(side.Shade ?? 0), 0, 0]
            : (side.Swap ?? []).Concat(new uint[4]).ToArray();
        return new GearColor(
            piece, row.Color, row.Icon ?? 0, side.Page ?? 0, modelTexture, side.Texture ?? 0, values[0], values[1], values[2], values[3]);
    }

    /// <summary>The name that the game shows for an icon.</summary>
    public string NameOf(int icon, int piece) => icon >= GearBin.FirstIcon
        ? _bin.Names.ElementAtOrDefault(icon - GearBin.FirstIcon) ?? string.Empty
        : (GearPlace.Face.Contains(piece) ? _stock.FacePaintNames : _stock.ColorNames).GetValueOrDefault(icon, string.Empty);
}
