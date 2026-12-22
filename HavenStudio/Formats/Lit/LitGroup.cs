using System.Collections.Generic;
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
    public uint Pad { get; set; }
    public List<LitLight> Lights { get; } = [];

    public static uint GetKind(uint type) => type & 0xFF;

    public bool Contains(Vector3 point) =>
        point.X >= BoundsMin.X && point.X <= BoundsMax.X &&
        point.Y >= BoundsMin.Y && point.Y <= BoundsMax.Y &&
        point.Z >= BoundsMin.Z && point.Z <= BoundsMax.Z;
}
