using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Lit;

public sealed class LitGroup
{
    /// <summary>The game can switch the lights of the group by name, for example when a lamp is shot.</summary>
    public const uint TypeSwitchable = 0x100;

    /// <summary>The game skips the group.</summary>
    public const uint TypeSkipped = 0x4000;

    public Vector4 BoundsMax { get; set; }
    public Vector4 BoundsMin { get; set; }
    public uint Type { get; set; }

    /// <summary>What kind of records the group has: the type without the switches.</summary>
    public uint Kind => GetKind(Type);
    public uint LitOffset { get; internal set; }

    /// <summary>For character lights, their layer from 0 to 7. A higher layer covers those below it.</summary>
    public uint Pad { get; set; }
    public List<LitLight> Lights { get; } = [];

    public static uint GetKind(uint type) => type & 0xFF;

    /// <summary>The bounds of all character lights in the group. Null for a group of other lights.</summary>
    public (Vector3 Min, Vector3 Max)? CharacterBounds
    {
        get
        {
            var areas = Lights.OfType<LitCharacterLight>().Select(light => light.Area).ToArray();
            return areas.Length == 0
                ? null
                : (areas.Select(area => area.BoundsMin.Xyz).Aggregate(Vector3.ComponentMin),
                    areas.Select(area => area.BoundsMax.Xyz).Aggregate(Vector3.ComponentMax));
        }
    }

    /// <summary>
    /// Makes the bounds as large as those of the character lights in the group, as in the files of the game. Other
    /// lights can lie outside of the bounds, so nothing happens to their groups.
    /// </summary>
    public void FitCharacterLights()
    {
        if (CharacterBounds is var (min, max))
        {
            BoundsMin = new Vector4(min, BoundsMin.W);
            BoundsMax = new Vector4(max, BoundsMax.W);
        }
    }

    public bool Contains(Vector3 point) =>
        point.X >= BoundsMin.X && point.X <= BoundsMax.X &&
        point.Y >= BoundsMin.Y && point.Y <= BoundsMax.Y &&
        point.Z >= BoundsMin.Z && point.Z <= BoundsMax.Z;
}
