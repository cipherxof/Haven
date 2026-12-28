using System;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Lit;

public enum LitVariant
{
    Raw,
    Prefixed
}

public readonly record struct LitColor(byte R, byte G, byte B, byte A)
{
    public Vector3 ToVector3() => new(R / 255f, G / 255f, B / 255f);

    public static LitColor FromVector3(Vector3 color, byte alpha = 0) => new(
        (byte)Math.Clamp((int)MathF.Round(color.X * 255f), 0, 255),
        (byte)Math.Clamp((int)MathF.Round(color.Y * 255f), 0, 255),
        (byte)Math.Clamp((int)MathF.Round(color.Z * 255f), 0, 255),
        alpha);
}

public abstract class LitLight
{
    /// <summary>The light shines on characters and objects.</summary>
    public const uint FlagCharacters = 0x100;

    /// <summary>The light shines on the stage. A light without it is for something else, mostly for characters.</summary>
    public const uint FlagStage = 0x200;

    /// <summary>The light is off. The game sets this for a lamp that was shot.</summary>
    public const uint FlagOff = 0x8000;

    /// <summary>The bytes of a prefixed record that have no name here. They are written back as they were.</summary>
    public byte[] VariantExtra { get; set; } = [];

    public uint Flag { get; set; }

    /// <summary>The game uses this light when it computes the vertex colors of the stage.</summary>
    public bool ShinesOnStage => (Flag & (FlagStage | FlagOff)) == FlagStage;

    /// <summary>The game uses this light for characters and objects.</summary>
    public bool ShinesOnCharacters => (Flag & (FlagCharacters | FlagOff)) == FlagCharacters;

    public LitLight Clone()
    {
        var copy = (LitLight)MemberwiseClone();
        copy.VariantExtra = [.. VariantExtra];
        return copy;
    }
}

public sealed class LitPointLight : LitLight
{
    public Vector4 Point { get; set; }

    /// <summary>In prefixed files the fourth byte multiplies the other three.</summary>
    public LitColor Color { get; set; }

    /// <summary>The distance at which the light reaches zero.</summary>
    public float Range { get; set; }

    /// <summary>Half the side of the box around the point outside which the light does nothing.</summary>
    public float BoxRange { get; set; }
}

public sealed class LitSpotLight : LitLight
{
    public Vector4 BoundsMax { get; set; }
    public Vector4 BoundsMin { get; set; }
    public Vector4 Point { get; set; }
    public Vector4 Direction { get; set; }
    public LitColor Color { get; set; }

    /// <summary>The cosine of the angle inside which the light is full.</summary>
    public float Umbra { get; set; }

    /// <summary>The cosine of the angle outside which there is no light.</summary>
    public float Penumbra { get; set; }

    /// <summary>The distance at which the light reaches zero. Raw files do not have it.</summary>
    public float Range { get; set; }
}

public sealed class LitLineLight : LitLight
{
    public Vector4 BoundsMax { get; set; }
    public Vector4 BoundsMin { get; set; }

    /// <summary>One end of the line.</summary>
    public Vector4 Point { get; set; }

    /// <summary>Where the line goes from the point, not where the light shines.</summary>
    public Vector4 Direction { get; set; }
    public LitColor Color { get; set; }

    /// <summary>The length of the line. Raw files do not have it.</summary>
    public float Length { get; set; }

    /// <summary>The distance from the line at which the light reaches zero.</summary>
    public float Range { get; set; }
    public uint Pad { get; set; }
}

public sealed class LitBlackPoint : LitLight
{
    public Vector4 BoundsMax { get; set; }
    public Vector4 BoundsMin { get; set; }
    public Vector4 Point { get; set; }
    public float Range { get; set; }
    public uint Pad0 { get; set; }
    public uint Pad1 { get; set; }
}

/// <summary>
/// A light without a place. The stage takes only <see cref="Ambient"/> from it, for the vertices in its box.
/// </summary>
public sealed class LitParallelLight : LitLight
{
    public Vector4 BoundsMax { get; set; }
    public Vector4 BoundsMin { get; set; }
    public Vector4 Direction { get; set; }
    public LitColor Color { get; set; }
    public LitColor Ambient { get; set; }
    public float Force { get; set; }
}

public sealed class LitRawLight : LitLight
{
    public LitRawLight(byte[] data)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
    }

    public byte[] Data { get; set; }
}
