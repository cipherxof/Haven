using System;
using System.Collections.Generic;
using System.Linq;

namespace HavenStudio.Formats.Gear;

public enum GearGender
{
    Male,
    Female
}

/// <summary>What the colors of a piece do.</summary>
public static class GearColorKind
{
    public const int None = 0;
    public const int Texture = 1;
    public const int Tint = 3;
}

/// <summary>Where a piece is worn. The game has a range of piece numbers for each place.</summary>
/// <param name="PageFile">The slot file with the models. Null for those that are always loaded.</param>
/// <param name="ColorFile">The slot file with the textures of the colors.</param>
public sealed record GearPlace(
    string Name, string? PageFile, string? ColorFile, (int First, int Last) Numbers, (int First, int Last)? MoreNumbers = null)
{
    public static readonly GearPlace Face = new("Face", null, "facepaint", (0x00, 0x0A));

    public static readonly IReadOnlyList<GearPlace> All =
    [
        new("Head", "head", "head_color", (0x1C, 0x2D), (0x80, 0x9F)),
        new("Upper body", null, "upper_color", (0x0B, 0x15)),
        new("Lower body", null, null, (0x16, 0x1B)),
        new("Chest", "chest", "chest_color", (0x44, 0x55), (0xC0, 0xD7)),
        new("Waist", "waist", "waist_color", (0x56, 0x65), (0xD8, 0xEF)),
        new("Hands", "hand", null, (0x2E, 0x38), (0xA0, 0xAF)),
        new("Feet", "foot", "foot_color", (0x39, 0x43), (0xB0, 0xBF)),
        new("Accessory", "etc", null, (0x66, 0x7F), (0xF0, 0xFF)),
        Face
    ];

    public static GearPlace? Of(int piece) => All.FirstOrDefault(place => place.Contains(piece));

    public bool Contains(int piece) => piece >= Numbers.First && piece <= Numbers.Last ||
                                       piece >= MoreNumbers?.First && piece <= MoreNumbers?.Last;

    /// <summary>The numbers that a new piece can have, the ones that the updates of the game use first.</summary>
    public IEnumerable<int> AllNumbers => new[] { MoreNumbers, Numbers }
        .OfType<(int First, int Last)>()
        .SelectMany(range => Enumerable.Range(range.First, range.Last - range.First + 1));

    public override string ToString() => Name;
}

/// <summary>A piece of gear for one gender.</summary>
/// <param name="Model">The hash of the model's name.</param>
/// <param name="Page">The page with the model in the slot file of its place. 0 when it is always loaded.</param>
/// <param name="Kind">A <see cref="GearColorKind"/>.</param>
public sealed record GearPiece(int Number, uint Model, int Page, int Kind, string Name);

/// <summary>A color of a piece, in the form that the game has it.</summary>
/// <param name="Icon">Stands for the name.</param>
/// <param name="Page">The page with the textures in the slot file for the colors.</param>
public sealed record GearColor(
    int Piece, int Number, int Icon, int Page, uint ModelTexture, uint Texture, uint From1, uint To1, uint From2, uint To2)
{
    /// <summary>The textures that the color replaces. A tint has none.</summary>
    public IEnumerable<(uint From, uint To)> Replacements =>
        new (uint From, uint To)[] { (ModelTexture, Texture), (From1, To1), (From2, To2) }
            .Where(pair => pair is { From: not 0, To: not 0 });
}

/// <summary>Something in gear.toml that is wrong or will not work.</summary>
/// <param name="IsError">Errors keep gear.bin from being built.</param>
/// <param name="Piece">The piece that it is about.</param>
public sealed record GearProblem(bool IsError, string Text, int? Piece = null);
