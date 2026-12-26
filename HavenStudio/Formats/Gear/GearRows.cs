using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HavenStudio.Utils;

namespace HavenStudio.Formats.Gear;

/// <summary>A model by its name, or by the hash of a name that is not known.</summary>
public readonly record struct GearModelName(string? Name, uint Hash)
{
    public static implicit operator GearModelName(uint hash) => new(null, hash);

    /// <summary>Reads what a user typed: a number such as 0xB09BA1, or a name.</summary>
    public static GearModelName? Parse(string? text)
    {
        text = text?.Trim() ?? string.Empty;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hash) &&
                   hash <= GearToml.LargestHash
                ? new GearModelName(null, hash)
                : null;
        }
        return text.Length > 0 && text.All(char.IsAscii) ? new GearModelName(text, Utils.String.HashString(text)) : null;
    }

    public override string ToString() => Name ?? $"0x{Hash:X6}";
}

/// <summary>A row of gear.toml, with the place where it is written.</summary>
/// <param name="End">The first character after the row.</param>
/// <param name="Note">The comment behind the row.</param>
public sealed record Placed<T>(T Row, int Start, int End, string Note);

/// <summary>A pattern that many pieces can wear.</summary>
public sealed record CamoRow(uint Texture, string Name);

/// <param name="Swap">Two or four textures: what to replace, and its replacement.</param>
public sealed record CamoSide(int Page, uint ModelTexture, IReadOnlyList<uint> Swap)
{
    public bool Equals(CamoSide? other) => other != null && Page == other.Page && ModelTexture == other.ModelTexture &&
                                           Swap.SequenceEqual(other.Swap);
    public override int GetHashCode() => HashCode.Combine(Page, ModelTexture, Swap.Count);
}

/// <summary>A piece that can wear every camo. The first one gets the color <paramref name="FirstColor"/>.</summary>
public sealed record CamoPieceRow(int Piece, int FirstColor, CamoSide? Male, CamoSide? Female)
{
    public CamoSide? this[GearGender gender] => gender == GearGender.Male ? Male : Female;
}

/// <param name="Kind">A <see cref="GearColorKind"/>. Null keeps the one of the piece that is copied.</param>
public sealed record NewPieceSide(GearModelName Model, int Page, int? Kind = null);

/// <summary>A copy of the piece <paramref name="Like"/> with another model.</summary>
public sealed record NewPieceRow(int Piece, int Like, NewPieceSide? Male, NewPieceSide? Female)
{
    public NewPieceSide? this[GearGender gender] => gender == GearGender.Male ? Male : Female;
}

/// <summary>What a color does to a model: it replaces textures, or it tints one.</summary>
/// <param name="Hue">Thousandths.</param>
/// <param name="Shade">Thousandths.</param>
public sealed record ColorSide(
    int? Page = null, uint? Texture = null, IReadOnlyList<uint>? Swap = null, int? Hue = null, int? Shade = null)
{
    public bool IsTint => Hue != null || Shade != null;

    public bool Equals(ColorSide? other) => other != null && Page == other.Page && Texture == other.Texture &&
                                            Hue == other.Hue && Shade == other.Shade &&
                                            (Swap ?? []).SequenceEqual(other.Swap ?? []);
    public override int GetHashCode() => HashCode.Combine(Page, Texture, Hue, Shade, Swap?.Count ?? 0);
}

/// <summary>A color of one piece. It has a name of its own, or the icon of a color that the game has a name for.</summary>
public sealed record ColorRow(int Color, string? Name, int? Icon, ColorSide? Male, ColorSide? Female)
{
    public ColorSide? this[GearGender gender] => gender == GearGender.Male ? Male : Female;
}

/// <summary>The colors of one piece, except for camos.</summary>
/// <param name="Male">The texture of the model that the colors replace or tint.</param>
public sealed record ColorGroup(
    int Piece, uint Male, uint Female, IReadOnlyList<Placed<ColorRow>> Colors, int Start, int End)
{
    public uint this[GearGender gender] => gender == GearGender.Male ? Male : Female;
}

/// <summary>Lets a new model hide and show the same parts of the body as another one.</summary>
public sealed record FitRuleRow(GearModelName Like, GearModelName Model);

/// <summary>The texture that a weapon skin replaces, and what is shown without a skin.</summary>
public sealed record SkinSlotRow(uint? Base, uint? Plain);
