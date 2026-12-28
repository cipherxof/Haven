using System;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Lit;

/// <summary>
/// The light from all around on characters and objects that are in a box. A side that faces the light gets
/// <see cref="Color"/>, the opposite side gets <see cref="BackColor"/>, and the sides between them get a mix. Only
/// prefixed files have it.
/// </summary>
public sealed class LitCharacterLight : LitLight
{
    public const int RecordSize = 160;

    /// <summary>How many layers the game mixes. See <see cref="LitGroup.Pad"/>.</summary>
    public const int LayerCount = 8;

    public LitCharacterArea Area { get; set; }

    /// <summary>Where the light of <see cref="Color"/> goes. It does not turn with the box.</summary>
    public Vector4 Direction { get; set; }

    public LitColor Color { get; set; }
    public LitColor BackColor { get; set; }
}

/// <summary>The box in which a <see cref="LitCharacterLight"/> shines.</summary>
public readonly record struct LitCharacterArea
{
    /// <summary>The files of the game have this much room around everything that the light reaches.</summary>
    private const float Margin = 0.5f;

    /// <summary>A box along the axes of the world around everything that the light reaches. The game looks only in there.</summary>
    public Vector4 BoundsMax { get; init; }
    public Vector4 BoundsMin { get; init; }

    public Vector4 Center { get; init; }

    /// <summary>Half the size of the box along its own axes. In there the light is full.</summary>
    public Vector4 HalfSize { get; init; }

    /// <summary>
    /// How fast the light fades beyond the ends of the box: one divided by the distance where it reaches zero. A hard
    /// edge is infinite.
    /// </summary>
    public Vector4 FadeMax { get; init; }

    /// <summary>The same for the ends with the smaller coordinates.</summary>
    public Vector4 FadeMin { get; init; }

    /// <summary>The quaternion that turns a direction of the world to the axes of the box.</summary>
    public Vector4 Rotation { get; init; }

    /// <summary>Turns a direction along the axes of the box to the world.</summary>
    public Matrix3 Axes
    {
        get => Matrix3.Transpose(Matrix3.CreateFromQuaternion(new Quaternion(Rotation.Xyz, Rotation.W)));
        init
        {
            // OpenTK reads a matrix the other way around than it makes one, so this is already the way to the box.
            var turn = Quaternion.FromMatrix(value).Normalized();
            Rotation = new Vector4(turn.Xyz, turn.W);
        }
    }

    /// <summary>The ends of what the light reaches along the axes of the box, from its center.</summary>
    public (Vector3 Min, Vector3 Max) Reach => (
        -HalfSize.Xyz - Vector3.Divide(Vector3.One, FadeMin.Xyz),
        HalfSize.Xyz + Vector3.Divide(Vector3.One, FadeMax.Xyz));

    /// <summary>How much of the light arrives at a place: 1 in the box, and less where it fades.</summary>
    public float GetStrength(Vector3 place)
    {
        for (var axis = 0; axis < 3; axis++)
        {
            if (place[axis] <= BoundsMin[axis] || place[axis] >= BoundsMax[axis])
            {
                return 0;
            }
        }
        var inside = (place - Center.Xyz) * Matrix3.Transpose(Axes);
        var lost = 0f;
        for (var axis = 0; axis < 3; axis++)
        {
            var outside = MathF.Abs(inside[axis]) - HalfSize[axis];
            if (outside > 0)
            {
                lost = MathF.Max(lost, outside * (inside[axis] > 0 ? FadeMax : FadeMin)[axis]);
            }
        }
        return 1 - MathF.Min(lost, 1);
    }

    /// <summary>The same box with bounds that fit it, which is needed after every change.</summary>
    public LitCharacterArea WithBounds()
    {
        var (min, max) = Reach;
        var axes = Axes;
        var corners = Enumerable.Range(0, 8)
            .Select(corner => new Vector3(
                (corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z) * axes)
            .ToArray();
        return this with
        {
            BoundsMin = new Vector4(Center.Xyz + corners.Aggregate(Vector3.ComponentMin) - new Vector3(Margin), BoundsMin.W),
            BoundsMax = new Vector4(Center.Xyz + corners.Aggregate(Vector3.ComponentMax) + new Vector3(Margin), BoundsMax.W)
        };
    }
}
