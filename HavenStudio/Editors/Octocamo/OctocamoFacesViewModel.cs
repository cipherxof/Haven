using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using HavenStudio.Formats.Geo;

namespace HavenStudio.Editors;

public sealed record OctocamoMaterialChoice(uint Hash, string Name, uint Pattern, string PatternName);

public sealed record OctocamoColourChoice(uint Hash, string Name, IBrush Preview);

public sealed class OctocamoPatternChoice(uint hash, OctocamoPatterns patterns)
{
    public uint Hash => hash;
    public string Name => OctocamoStage.GetName(hash);
    public IImage? Preview => patterns.GetImage(hash);
}

/// <summary>What the inspector shows about the camo of the selected polygons, one or many.</summary>
public sealed class OctocamoFacesViewModel
{
    private readonly OctocamoStage _stage;
    private readonly OctocamoPatterns? _patterns;
    private readonly IReadOnlyList<CollisionGeoPrimViewModel> _polygons;
    private readonly Action<IReadOnlyList<(CollisionGeoPrimViewModel Polygon, ushort Attribute)>> _setAttributes;
    private readonly Action<uint, uint> _setPattern;
    private readonly uint? _material;
    private readonly uint? _colour;

    /// <param name="polygons">
    /// The selected polygons, and all others that are stored in the same place of the GEOM.
    /// </param>
    /// <param name="selected">How many of them the user selected.</param>
    public OctocamoFacesViewModel(
        OctocamoStage stage,
        OctocamoPatterns? patterns,
        IReadOnlyList<CollisionGeoPrimViewModel> polygons,
        int selected,
        Action<IReadOnlyList<(CollisionGeoPrimViewModel Polygon, ushort Attribute)>> setAttributes,
        Action<uint, uint> setPattern)
    {
        _stage = stage;
        _polygons = polygons;
        _setAttributes = setAttributes;
        _setPattern = setPattern;
        Count = selected;

        var surfaces = polygons.Select(stage.Resolve).ToArray();
        _material = Common(surfaces.Select(surface => surface.Material));
        _colour = Common(surfaces.Select(surface => surface.Colour));

        Materials = SharedChoices(lists => lists.Materials).Select(hash =>
        {
            var pattern = stage.Table.GetPattern(hash);
            return new OctocamoMaterialChoice(hash, OctocamoStage.GetName(hash), pattern,
                stage.Table.IsAmbiguous(hash) ? "two different rows"
                : pattern == 0 ? "no pattern"
                : OctocamoStage.GetName(pattern));
        }).ToArray();
        Colours = SharedChoices(lists => lists.Colors).Select(hash =>
        {
            var known = stage.Table.TryGetColour(hash, out var rgb);
            var color = known ? ToColor(rgb.X, rgb.Y, rgb.Z) : Colors.Magenta;
            return new OctocamoColourChoice(hash, OctocamoStage.GetName(hash), new ImmutableSolidColorBrush(color));
        }).ToArray();

        if (patterns != null && _material is { } material && stage.Table.CanMap(material))
        {
            Patterns = patterns.Hashes.Where(stage.Table.CanUsePattern)
                .Select(hash => new OctocamoPatternChoice(hash, patterns))
                .OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        _patterns = patterns;
    }

    public int Count { get; }
    public IReadOnlyList<OctocamoMaterialChoice> Materials { get; }
    public IReadOnlyList<OctocamoColourChoice> Colours { get; }
    public IReadOnlyList<OctocamoPatternChoice> Patterns { get; } = [];
    public IImage? PatternPreview => _patterns?.GetImage(ShownPattern);
    public bool HasPatternPreview => _patterns?.GetPixels(ShownPattern) != null;
    public bool CanSetPattern => Patterns.Count > 0;
    public string PatternScope => _material is { } material
        ? $"Pattern of every {OctocamoStage.GetName(material)} surface in this stage"
        : string.Empty;

    public OctocamoMaterialChoice? Material
    {
        get => Materials.FirstOrDefault(choice => choice.Hash == _material);
        set
        {
            if (value != null && value.Hash != _material)
            {
                Change(value.Hash, lists => lists.Materials, GeoSurfaceField.Material);
            }
        }
    }

    public OctocamoColourChoice? Colour
    {
        get => Colours.FirstOrDefault(choice => choice.Hash == _colour);
        set
        {
            if (value != null && value.Hash != _colour)
            {
                Change(value.Hash, lists => lists.Colors, GeoSurfaceField.Colour);
            }
        }
    }

    public OctocamoPatternChoice? Pattern
    {
        get => _material is { } material
            ? Patterns.FirstOrDefault(choice => choice.Hash == _stage.Table.GetPattern(material))
            : null;
        set
        {
            if (value != null && _material is { } material && value.Hash != _stage.Table.GetPattern(material))
            {
                _setPattern(material, value.Hash);
            }
        }
    }

    private uint ShownPattern => _material is { } material ? _stage.Table.GetPattern(material) : 0;

    private enum GeoSurfaceField
    {
        Material,
        Colour
    }

    private void Change(uint hash, Func<GeoMaterialHeader, List<uint>> list, GeoSurfaceField field)
    {
        _setAttributes(_polygons.Select(polygon =>
        {
            var slot = list(Lists(polygon)!).IndexOf(hash);
            var (material, colour) = GeoSurface.Unpack(polygon.Poly!.Attribute);
            (material, colour) = field == GeoSurfaceField.Material ? (slot, colour) : (material, slot);
            // Only the bits of the two places change.
            var rest = polygon.Poly.Attribute & ~GeoSurface.PlaceMask;
            return (polygon, (ushort)(rest | GeoSurface.Pack(material, colour)));
        }).ToArray());
    }

    /// <summary>
    /// The entries that every polygon has in its list. Polygons stored in the same place must have them at the same
    /// position, because they share one number.
    /// </summary>
    private IEnumerable<uint> SharedChoices(Func<GeoMaterialHeader, List<uint>> list)
    {
        if (_polygons.Any(polygon => Lists(polygon) == null))
        {
            return [];
        }
        var shared = _polygons.GroupBy(OctocamoStage.GetStorageKey).ToArray();
        return list(Lists(_polygons[0])!)
            .Take(GeoSurface.MaximumPerList)
            .Where(hash => hash != 0)
            .Distinct()
            .Where(hash => shared.All(group =>
            {
                var slots = group.Select(polygon => list(Lists(polygon)!).IndexOf(hash)).Distinct().ToArray();
                return slots is [>= 0 and < GeoSurface.MaximumPerList];
            }))
            .ToArray();
    }

    private GeoMaterialHeader? Lists(CollisionGeoPrimViewModel polygon) =>
        polygon.ParentPrim.ParentBlock is { } block ? _stage.GetLists(block.Block) : null;

    private static uint? Common(IEnumerable<uint> values) =>
        values.Distinct().Take(2).ToArray() is [var only] && only != 0 ? only : null;

    private static Color ToColor(float red, float green, float blue) =>
        Color.FromRgb(Channel(red), Channel(green), Channel(blue));

    private static byte Channel(float value) => (byte)Math.Clamp((int)MathF.Round(value * 255), 0, 255);
}
