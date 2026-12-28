using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapChanges;

/// <param name="Marker">The marker that it stands on, or 0 when the script has the position.</param>
public readonly record struct ObjectKey(string Script, uint Command, uint Marker, uint Model);

/// <summary>An object of a script. Two are equal when nothing changed.</summary>
/// <param name="Rest">
/// All other bytes of its command, or of its row in the data of a loop. They hold the name of the object.
/// </param>
/// <param name="Position">Null for an object on a marker. It goes where the marker goes.</param>
/// <param name="Collision">0 for none.</param>
public sealed record ObjectState(ObjectKey Key, string Rest, Vector3? Position, Vector3 Rotation, uint Collision)
{
    private const int NameSize = 3;

    public static ObjectState Of(PlacedModelReference placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var binding = placement.Binding;
        var hasPlace = HasOwnPlace(placement);
        return new ObjectState(
            new ObjectKey(
                binding?.ScriptName ?? string.Empty,
                binding?.Site.CommandHash ?? 0,
                placement.EffectHash ?? placement.PropertyPositionHash ?? 0,
                placement.ModelHash),
            binding == null ? string.Empty : ReadRest(binding),
            hasPlace ? placement.Position : null,
            hasPlace ? GcxPlacementWriter.RoundRotation(placement.Rotation ?? Vector3.Zero) : Vector3.Zero,
            placement.CollisionReferenceHash ?? 0);
    }

    /// <summary>Whether the script says where it is, and not a marker.</summary>
    public static bool HasOwnPlace(PlacedModelReference placement) =>
        placement is { EffectHash: null, PropertyPositionHash: null };

    private static string ReadRest(GcxPlacementBinding binding)
    {
        var (script, site) = (binding.Script.Bytes, binding.Site);
        var row = binding.ForeachRowIndex is { } index ? site.Foreach?.Rows.ElementAtOrDefault(index) : null;
        var (start, end) = row != null
            ? (row.Offset, row.Offset + row.Length)
            : (site.CommandOffset, site.CommandOffset + site.CommandLength);
        if (start < 0 || start >= end || end > script.Length)
        {
            throw new InvalidDataException("An object is not where the script had it.");
        }
        if (row == null)
        {
            // The size of the command is in front of it, and changes with the numbers.
            start += (script[start] & 0x0F) switch { 0x0D => 2, 0x0E => 3, _ => 1 };
        }

        var known = new (int? Offset, int? Length)[]
        {
            (site.Position?.ParameterOffset, site.Position?.ParameterLength),
            (site.Direction?.ParameterOffset, site.Direction?.ParameterLength),
            (site.CollisionReference?.ParameterOffset, site.CollisionReference?.ParameterLength),
            (binding.CollisionReferenceSite?.ValueOffset, NameSize),
            (binding.ModelSite?.ValueOffset, NameSize),
            (binding.TransformSourceSite?.ValueOffset, NameSize)
        };
        var rest = new StringBuilder();
        foreach (var (offset, length) in known.Where(part => part.Offset < end).OrderBy(part => part.Offset).Append((end, 0)))
        {
            if (offset > start)
            {
                rest.Append(Convert.ToHexString(script.AsSpan(start..offset.Value)));
            }
            start = Math.Max(start, offset!.Value + length!.Value);
        }
        return rest.ToString();
    }
}

/// <param name="Site">Its command. An edit of the script makes a new one, so this one belongs to the compared script.</param>
internal sealed record ObjectItem(PlacedModelReference Placement, ObjectState State, GcxPlacementSite? Site, Vector3? Position)
{
    public ObjectTarget Target { get; } = new(Placement, Placement.ModelHash, Placement.Position);

    /// <summary>Whether it has a command of its own, and is not one of many in a loop.</summary>
    public bool HasOwnCommand => Site is { IsNested: false };

    public static IReadOnlyList<ObjectItem> ReadAll(IEnumerable<PlacedModelReference> placements)
    {
        var known = new HashSet<(object?, int?, int?)>();
        return placements
            // Such a command places one object at every marker of a folder. The markers are compared on their own.
            .Where(placement => !placement.StandsOnPropertyChild || known.Add((
                placement.Binding?.Script, placement.Binding?.Site.CommandOffset, placement.Binding?.ForeachRowIndex)))
            .Select(placement => new ObjectItem(
                placement, ObjectState.Of(placement), placement.Binding?.Site, placement.Position))
            .ToArray();
    }
}

/// <summary>A marker of the GEOM. Two are equal when nothing changed.</summary>
/// <param name="Folder">The names of the markers that it is in.</param>
/// <param name="Layout">Tells which values the record has.</param>
/// <param name="Fourth">The number behind the position.</param>
public sealed record EffectState(
    string Folder, uint Name, int Layout, Vector3 Position, Vector3 Rotation, float Fourth)
{
    public bool HasPosition => GeoEffectLayout.GetPositionSlot(Layout) != 0;

    public static EffectState Of(GeoEffect marker, string folder)
    {
        ArgumentNullException.ThrowIfNull(marker);
        return new EffectState(
            folder,
            unchecked((uint)marker.Name),
            marker.Index,
            new Vector3(marker.X, marker.Y, marker.Z),
            // The file has less exact angles than an edit that was not saved yet.
            GcxPlacementWriter.RoundRotation(new Vector3(marker.RotationX, marker.RotationY, marker.RotationZ)),
            marker.W);
    }
}

internal sealed record EffectItem(GeoEffect Marker, EffectState State)
{
    public static IReadOnlyList<EffectItem> ReadAll(IEnumerable<GeoEffect> markers)
    {
        var items = new List<EffectItem>();
        Add(markers, string.Empty);
        return items;

        void Add(IEnumerable<GeoEffect> siblings, string folder)
        {
            foreach (var marker in siblings)
            {
                items.Add(new EffectItem(marker, EffectState.Of(marker, folder)));
                Add(marker.Children, $"{folder}/{marker.Name:X}");
            }
        }
    }
}

/// <summary>A light, or the sun of a file. Two are equal when nothing changed.</summary>
/// <param name="Rest">All values that Haven only keeps.</param>
public sealed record LightState(
    uint Kind,
    Vector3? Position,
    Vector3? Direction,
    LitColor? Color,
    LitColor? Ambient,
    float Range,
    float BoxRange,
    float Length,
    float Umbra,
    float Penumbra,
    float Force,
    (Vector3 Min, Vector3 Max)? Box,
    LitCharacterArea? Area,
    string Rest)
{
    public static LightState Of(LitFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new LightState(
            0, null, file.Direction.Xyz, file.Color, file.Ambient, 0, 0, 0, 0, 0, 0, null, null,
            $"{file.Direction.W} {file.HeaderPad} {Convert.ToHexString(file.Prefix)}");
    }

    /// <param name="type">The type of its group.</param>
    public static LightState Of(LitLight light, uint type)
    {
        ArgumentNullException.ThrowIfNull(light);
        var empty = new LightState(
            type, null, null, null, null, 0, 0, 0, 0, 0, 0, null, null, $"{light.Flag} {Convert.ToHexString(light.VariantExtra)}");
        return light switch
        {
            LitPointLight point => empty with
            {
                Position = point.Point.Xyz, Color = point.Color, Range = point.Range, BoxRange = point.BoxRange,
                Rest = $"{empty.Rest} {point.Point.W}"
            },
            LitSpotLight spot => empty with
            {
                Position = spot.Point.Xyz, Direction = spot.Direction.Xyz, Color = spot.Color, Range = spot.Range,
                Umbra = spot.Umbra, Penumbra = spot.Penumbra, Box = (spot.BoundsMin.Xyz, spot.BoundsMax.Xyz),
                Rest = $"{empty.Rest} {spot.Point.W} {spot.Direction.W} {spot.BoundsMin.W} {spot.BoundsMax.W}"
            },
            LitLineLight line => empty with
            {
                Position = line.Point.Xyz, Direction = line.Direction.Xyz, Color = line.Color, Range = line.Range,
                Length = line.Length, Box = (line.BoundsMin.Xyz, line.BoundsMax.Xyz),
                Rest = $"{empty.Rest} {line.Point.W} {line.Direction.W} {line.BoundsMin.W} {line.BoundsMax.W} {line.Pad}"
            },
            LitBlackPoint black => empty with
            {
                Position = black.Point.Xyz, Range = black.Range, Box = (black.BoundsMin.Xyz, black.BoundsMax.Xyz),
                Rest = $"{empty.Rest} {black.Point.W} {black.BoundsMin.W} {black.BoundsMax.W} {black.Pad0} {black.Pad1}"
            },
            LitParallelLight parallel => empty with
            {
                Direction = parallel.Direction.Xyz, Color = parallel.Color, Ambient = parallel.Ambient,
                Force = parallel.Force, Box = (parallel.BoundsMin.Xyz, parallel.BoundsMax.Xyz),
                Rest = $"{empty.Rest} {parallel.Direction.W} {parallel.BoundsMin.W} {parallel.BoundsMax.W}"
            },
            LitCharacterLight character => empty with
            {
                Position = character.Area.Center.Xyz, Direction = character.Direction.Xyz, Color = character.Color,
                Ambient = character.BackColor, Area = character.Area, Rest = $"{empty.Rest} {character.Direction.W}"
            },
            LitRawLight raw => empty with { Rest = $"{empty.Rest} {Convert.ToHexString(raw.Data)}" },
            _ => throw new NotSupportedException($"{light.GetType().Name} is not known.")
        };
    }
}

/// <param name="Group">Its place in the file.</param>
internal sealed record LightItem(MapTarget Target, LightState State, int Group);

/// <param name="Bounds">The lights of the group only shine in here.</param>
/// <param name="Pad">For character lights, their layer.</param>
/// <param name="FollowsLights">The bounds are those of the character lights in the group, and change with them.</param>
internal sealed record LightGroupItem(
    MapTarget? Target, uint Type, (Vector4 Min, Vector4 Max) Bounds, uint Pad, bool FollowsLights, int Index);

/// <summary>The lights of one file as they are now. Edits that come later do not change them.</summary>
internal sealed record LightFile(
    LightItem Global, IReadOnlyList<LightItem> Lights, IReadOnlyList<LightGroupItem> Groups)
{
    public static LightFile Read(LitFile file) => new(
        new LightItem(new GlobalLightTarget(file), LightState.Of(file), 0),
        file.Groups
            .SelectMany((group, index) => group.Lights
                .Select(light => new LightItem(new LightTarget(light), LightState.Of(light, group.Type), index)))
            .ToArray(),
        file.Groups
            .Select((group, index) => new LightGroupItem(
                group.Lights.Count > 0 ? new LightTarget(group.Lights[0]) : null,
                group.Type,
                (group.BoundsMin, group.BoundsMax),
                group.Pad,
                group.CharacterBounds == (group.BoundsMin.Xyz, group.BoundsMax.Xyz),
                index))
            .ToArray());
}
