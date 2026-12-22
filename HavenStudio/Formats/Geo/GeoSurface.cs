using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace HavenStudio.Formats.Geo;

/// <summary>
/// What a collision polygon is made of: a material, which decides the sound of steps and the effect of hits, and a
/// colour for dust and debris. A GEOM stores the hashes of both names in a list per group, and each polygon stores
/// its place in the two lists.
/// </summary>
public readonly partial record struct GeoSurface(uint Material, uint Colour)
{
    /// <summary>A list has an end marker, and a polygon has five bits for its place in it.</summary>
    public const int MaximumPerList = 31;

    private const int MaterialShift = 6;
    private const int ColourShift = 11;
    private const int IndexMask = 0x1F;

    /// <summary>The bits of a polygon's attribute that hold the two places.</summary>
    public const ushort PlaceMask = IndexMask << MaterialShift | IndexMask << ColourShift;

    /// <summary>The colour that nearly all polygons of the game have. Its name is not known.</summary>
    public const uint DefaultColour = 0x61C291;

    /// <summary>The materials that the stages of the game use.</summary>
    public static readonly IReadOnlyList<string> MaterialNames =
    [
        "AIR_A", "AIR_A1", "BRIC_A", "CLOT_A", "CLOT_B", "CLOT_C", "CONC_A", "CONC_B", "CONC_W", "FENC_A", "FENC_B",
        "FENC_C", "FWOD_A", "GLAS_A", "GLAS_B", "GLAS_C", "GRAS_A", "GRAS_B", "GRAS_C", "GRAV_A", "GRIL_A", "ICED_A",
        "IRON_A", "IRON_B", "IRON_C", "IRON_E", "IRON_W", "LEAF_A", "PAPE_A", "PAPE_B", "PAPE_C", "PLAS_A", "PLAS_B",
        "RLEF_A", "ROCK_A", "ROCK_B", "RUBB_A", "RUST_A", "RUST_B", "RUST_W", "SAND_A", "SHAT_A", "SNOW_A", "SNOW_B",
        "SNOW_C", "SOIL_A", "SOIL_B", "SOIL_C", "SOIL_W", "TILE_A", "TILE_B", "TILE_C", "TILE_D", "TILE_E", "TILE_F",
        "TIN_A", "TLRF_A", "TURF_A", "VINL_A", "WATE_A", "WATE_B", "WOOD_A", "WOOD_B", "WOOD_C", "WOOD_D"
    ];

    /// <summary>The colours that the stages of the game use, as far as their names are known.</summary>
    public static readonly IReadOnlyList<string> ColourNames =
    [
        "CBLK", "CBLU", "CBRW", "CDBL", "CDBR", "CDGR", "CDGY", "CDOL", "CDRD", "CGLD", "CGRN", "CGRY", "CLBR", "CLGR",
        "CLGY", "CLOL", "COLV", "CRED", "CSLV", "CWHT", "CYLW"
    ];

    public static GeoSurface Default { get; } = new(Hash("CONC_A"), DefaultColour);

    /// <summary>
    /// Reads the surface behind the attribute in the name of a Blender material: "attr_0x20A000834 SAND_A CLBR".
    /// Both names can be left out, and a hash such as 0x228D72 can stand for a name.
    /// </summary>
    /// <exception cref="InvalidDataException">The game does not have the material or the colour.</exception>
    public static GeoSurface Parse(string materialName)
    {
        ArgumentNullException.ThrowIfNull(materialName);
        // Blender adds .001 to the name of a copy.
        var words = CopySuffix().Replace(materialName, string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 3)
        {
            throw new InvalidDataException(
                $"Material '{materialName}' has more than an attribute, a surface and a colour in its name.");
        }
        return new GeoSurface(
            words.Length > 1 ? Resolve(words[1], MaterialNames, "surface") : Default.Material,
            words.Length > 2 ? Resolve(words[2], ColourNames, "colour") : Default.Colour);

        uint Resolve(string word, IReadOnlyList<string> names, string kind)
        {
            if (word.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(word.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hash) &&
                hash != 0)
            {
                return hash;
            }
            if (names.FirstOrDefault(name => name.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                return Hash(known);
            }
            throw new InvalidDataException($"Material '{materialName}' names the unknown {kind} '{word}'.");
        }
    }

    /// <summary>The name of an object or material, and the number that Blender gave its copy: 0 for the first.</summary>
    internal static (string Name, int Copy) SplitCopySuffix(string name)
    {
        var suffix = CopySuffix().Match(name);
        return suffix.Success && int.TryParse(suffix.ValueSpan[1..], CultureInfo.InvariantCulture, out var copy)
            ? (name[..suffix.Index], copy)
            : (name, 0);
    }

    public static ushort Pack(int materialIndex, int colourIndex)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)materialIndex, (uint)MaximumPerList);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)colourIndex, (uint)MaximumPerList);
        return (ushort)(materialIndex << MaterialShift | colourIndex << ColourShift);
    }

    public static (int Material, int Colour) Unpack(ushort polygonAttribute) =>
        (polygonAttribute >> MaterialShift & IndexMask, polygonAttribute >> ColourShift);

    private static uint Hash(string name) => Utils.String.HashString(name);

    [GeneratedRegex(@"\.\d{3,}$")]
    private static partial Regex CopySuffix();
}
