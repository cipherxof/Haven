using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <param name="Direction">Where the sunlight goes.</param>
/// <param name="DirectionalColor">The color of the sun on the stage. Characters have their own color.</param>
public sealed record SceneLightSettings(
    Vector3 Direction,
    Vector3 DirectionalColor,
    Vector3? AmbientColor);

public static class GcxSystemLightParser
{
    public static SceneLightSettings? Parse(IEnumerable<string> decompiledScripts)
    {
        ArgumentNullException.ThrowIfNull(decompiledScripts);
        return ScriptCommandReader
            .Find(decompiledScripts, StageLookParser.SunCommand, Utils.String.HashString("NewSystemLightSet"))
            .Select(Read)
            .FirstOrDefault(settings => settings != null);
    }

    private static SceneLightSettings? Read(ScriptCommandReader command)
    {
        if (command.Read(Hash("dir"), 3) is not { } direction ||
            command.Read(Hash("color"), 3) is not { } color ||
            ToVector(direction).LengthSquared <= 0.000001f)
        {
            return null;
        }

        Vector3? ambient = null;
        if (command.Read(Hash("hemispherelight_frontcolor"), 4) is { } front &&
            command.Read(Hash("hemispherelight_backcolor"), 4) is { } back)
        {
            ambient = ToVector(front) / 1000 * MathF.Max(0, front[3] / 1000) +
                ToVector(back) / 1000 * MathF.Max(0, back[3] / 1000);
        }
        return new SceneLightSettings(Vector3.Normalize(ToVector(direction)), ToVector(color) / 1000, ambient);
    }

    private static Vector3 ToVector(float[] values) => new(values[0], values[1], values[2]);

    private static uint Hash(string name) => Utils.String.HashString(name);
}
