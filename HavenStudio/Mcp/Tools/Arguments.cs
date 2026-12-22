using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Mcp.Tools;

/// <summary>Reads what agents pass to the tools, and writes values the way they read them.</summary>
internal static class Arguments
{
    public const int MostResults = 500;

    public static Vector3 ReadVector(float[] values, string name) =>
        values.Length == 3 && values.All(float.IsFinite)
            ? new Vector3(values[0], values[1], values[2])
            : throw new ToolException($"{name} needs three numbers: [x, y, z].");

    /// <summary>Rotations are in degrees here and in radians everywhere else.</summary>
    public static Vector3 ReadRotation(float[] values)
    {
        var degrees = ReadVector(values, "rotation");
        return new Vector3(Angle.ToRadians(degrees.X), Angle.ToRadians(degrees.Y), Angle.ToRadians(degrees.Z));
    }

    /// <param name="text">A hash such as 0x12AB34, or the name that it is made of.</param>
    public static uint ReadHash(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            throw new ToolException("A name or a hash is missing.");
        }
        if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return Utils.String.HashFileName(text);
        }
        return uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash)
            ? hash
            : throw new ToolException($"{text} is not a hash. Hashes look like 0x12AB34.");
    }

    public static string Write(uint hash) => $"0x{hash:X6}";

    public static float[] Write(Vector3 value) => [Round(value.X), Round(value.Y), Round(value.Z)];

    public static float[] WriteRotation(Vector3 radians) =>
        [Round(Angle.ToDegrees(radians.X)), Round(Angle.ToDegrees(radians.Y)), Round(Angle.ToDegrees(radians.Z))];

    // Adding zero turns -0 into 0.
    private static float Round(float value) => MathF.Round(value, 2) + 0f;

    public static bool Matches(string? text, params string?[] values) =>
        string.IsNullOrWhiteSpace(text) ||
        values.Any(value => value?.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>Keeps what is close enough, nearest first. Without a place everything stays in its order.</summary>
    public static IEnumerable<T> Near<T>(
        this IEnumerable<T> items, float[]? near, float? radius, Func<T, float[]?> getPosition)
    {
        if (near == null)
        {
            return radius == null ? items : throw new ToolException("A radius needs a place. Pass near, too.");
        }
        var center = ReadVector(near, "near");
        return items
            .Select(item => (Item: item, Distance: getPosition(item) is [var x, var y, var z]
                ? (new Vector3(x, y, z) - center).Length
                : float.PositiveInfinity))
            .Where(item => item.Distance <= (radius ?? float.MaxValue))
            .OrderBy(item => item.Distance)
            .Select(item => item.Item);
    }

    public static Page<T> Take<T>(IEnumerable<T> items, int limit)
    {
        var all = items.ToArray();
        var shown = all.Take(Math.Clamp(limit, 1, MostResults)).ToArray();
        return new Page<T>(all.Length, shown);
    }
}

/// <param name="Total">How many there are. The list can be shorter.</param>
public sealed record Page<T>(int Total, IReadOnlyList<T> Items);
