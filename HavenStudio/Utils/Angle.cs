using System;
using OpenTK.Mathematics;

namespace HavenStudio.Utils;

/// <summary>Angles as people read them.</summary>
public static class Angle
{
    /// <summary>Rounded to two digits. The game stores half a turn as a negative angle.</summary>
    public static float ToDegrees(float radians) =>
        MathF.Round(MathHelper.RadiansToDegrees(radians), 2) is var degrees && degrees == -180 ? 180 : degrees;

    public static float ToRadians(float degrees) => MathHelper.DegreesToRadians(degrees);
}
