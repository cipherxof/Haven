using System;
using HavenStudio.Formats.Lit;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>The box of a light for characters: its size, how it is turned, where it fades and its layer.</summary>
public sealed partial record LightEntity
{
    /// <summary>A box cannot be smaller, so that it can still be seen and grabbed.</summary>
    private const float SmallestSize = 10;

    public bool IsCharacterLight => Light is LitCharacterLight;

    public string ColorLabel => IsCharacterLight ? "Side towards the light" : "Color";
    public string AmbientLabel => IsCharacterLight ? "Side away from the light" : "Ambient";

    /// <summary>Null for lights of other kinds.</summary>
    public LitCharacterArea? Area
    {
        get => (Light as LitCharacterLight)?.Area;
        set
        {
            if (Area is { } before && value is { } after)
            {
                Edit("edit light box", before, after, SetArea);
            }
        }
    }

    public float SizeX { get => GetSize(0); set => SetSize(0, value); }
    public float SizeY { get => GetSize(1); set => SetSize(1, value); }
    public float SizeZ { get => GetSize(2); set => SetSize(2, value); }

    /// <summary>In degrees.</summary>
    public float TurnX { get => GetTurn(0); set => SetTurn(0, value); }
    public float TurnY { get => GetTurn(1); set => SetTurn(1, value); }
    public float TurnZ { get => GetTurn(2); set => SetTurn(2, value); }

    public float FadeMinX { get => GetFade(0, isMax: false); set => SetFade(0, isMax: false, value); }
    public float FadeMinY { get => GetFade(1, isMax: false); set => SetFade(1, isMax: false, value); }
    public float FadeMinZ { get => GetFade(2, isMax: false); set => SetFade(2, isMax: false, value); }
    public float FadeMaxX { get => GetFade(0, isMax: true); set => SetFade(0, isMax: true, value); }
    public float FadeMaxY { get => GetFade(1, isMax: true); set => SetFade(1, isMax: true, value); }
    public float FadeMaxZ { get => GetFade(2, isMax: true); set => SetFade(2, isMax: true, value); }

    /// <summary>All lights of a group are in one layer. A higher one covers those below it.</summary>
    public int Layer
    {
        get => IsCharacterLight ? (int)Group!.Pad : 0;
        set
        {
            if (IsCharacterLight)
            {
                var group = Group!;
                Edit(
                    "edit light layer",
                    group.Pad,
                    (uint)Math.Clamp(value, 0, LitCharacterLight.LayerCount - 1),
                    layer => group.Pad = layer);
            }
        }
    }

    /// <summary>The angles of the box in radians, as models have them.</summary>
    internal Vector3 Angles => Area is { } area ? EulerRotation.FromMatrix(area.Axes) : Vector3.Zero;

    // Leaving a field writes its text back. The texts are rounded, and that must not change the box.
    private float GetSize(int axis) => MathF.Round((Area?.HalfSize[axis] ?? 0) * 2, 1);

    private void SetSize(int axis, float value)
    {
        if (Area is { } area && float.IsFinite(value) && value != GetSize(axis))
        {
            var half = area.HalfSize;
            half[axis] = MathF.Max(value, SmallestSize) / 2;
            Area = (area with { HalfSize = half }).WithBounds();
        }
    }

    /// <summary>Adding zero makes a plain zero of a negative one.</summary>
    private float GetTurn(int axis) => MathF.Round(MathHelper.RadiansToDegrees(Angles[axis]), 2) + 0f;

    private void SetTurn(int axis, float value)
    {
        if (Area is { } area && float.IsFinite(value) && value != GetTurn(axis))
        {
            var angles = Angles;
            angles[axis] = MathHelper.DegreesToRadians(value);
            Area = (area with { Axes = EulerRotation.ToMatrix(angles) }).WithBounds();
        }
    }

    /// <summary>The distance in which the light gets from full to zero. A hard edge has none.</summary>
    private float GetFade(int axis, bool isMax) => Area is { } area
        ? MathF.Round(1 / (isMax ? area.FadeMax : area.FadeMin)[axis], 1)
        : 0;

    private void SetFade(int axis, bool isMax, float value)
    {
        if (Area is { } area && float.IsFinite(value) && value != GetFade(axis, isMax))
        {
            var fade = isMax ? area.FadeMax : area.FadeMin;
            fade[axis] = value <= 0 ? float.PositiveInfinity : 1 / value;
            Area = (isMax ? area with { FadeMax = fade } : area with { FadeMin = fade }).WithBounds();
        }
    }

    private void SetArea(LitCharacterArea area)
    {
        ((LitCharacterLight)Light!).Area = area;
        Group!.FitCharacterLights();
    }
}

/// <summary>Where a light is and where it shines to, for lights that are moved or turned.</summary>
/// <param name="Direction">Null for a light without one.</param>
/// <param name="Area">Null for all lights but those for characters.</param>
internal readonly record struct LightPlace(Vector3 Position, Vector3? Direction, LitCharacterArea? Area)
{
    /// <param name="turn">How far the light turns around an axis of the world. Null leaves its direction alone.</param>
    public LightPlace MoveTo(Vector3 position, (Vector3 Axis, float Angle)? turn)
    {
        var matrix = turn is var (axis, angle) ? Matrix3.CreateFromAxisAngle(axis, angle) : Matrix3.Identity;
        var area = Area;
        if (area is { } box && (position != Position || turn != null))
        {
            box = box with { Center = new Vector4(position, box.Center.W) };
            area = (turn == null ? box : box with { Axes = box.Axes * matrix }).WithBounds();
        }
        return new LightPlace(position, turn == null ? Direction : Direction * matrix, area);
    }
}
