using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Rendering;
using HavenStudio.Formats.Lit;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>
/// The light from all around that the game gives a character or an object at a place. Boxes of one layer that overlap
/// are mixed, higher layers cover lower ones, and what no box covers is the light of the script.
/// </summary>
public static class CharacterLightSampler
{
    /// <param name="stage">The light of the script.</param>
    /// <returns>Null where no light for characters shines.</returns>
    public static StageHemisphere? Sample(IEnumerable<LitFile> files, Vector3 place, StageHemisphere stage)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(stage);
        var layers = new Sum[LitCharacterLight.LayerCount];
        foreach (var group in files.SelectMany(file => file.Groups))
        {
            if (group.Pad >= layers.Length)
            {
                continue;
            }
            foreach (var light in group.Lights.OfType<LitCharacterLight>().Where(light => light.ShinesOnCharacters))
            {
                if (light.Area.GetStrength(place) is > 0 and var strength)
                {
                    layers[group.Pad] = layers[group.Pad].Add(light, strength);
                }
            }
        }

        StageHemisphere? result = null;
        var (cover, total) = (0f, 0f);
        foreach (var layer in layers.Reverse().Where(layer => layer.Strength > 0))
        {
            var light = layer.GetAverage();
            result = result == null ? light : Mix(light, result, cover);
            cover += layer.Strength - layer.Strength * cover;
            total += layer.Strength;
            if (total >= 1)
            {
                return result;
            }
        }
        return result == null ? null : Mix(stage, result, cover);
    }

    /// <summary>What a character light gives on its own.</summary>
    public static StageHemisphere GetLight(LitCharacterLight light)
    {
        ArgumentNullException.ThrowIfNull(light);
        return new StageHemisphere
        {
            Direction = Normalize(light.Direction.Xyz),
            FrontColor = light.Color.ToVector3() * light.Color.A,
            BackColor = light.BackColor.ToVector3() * light.BackColor.A
        };
    }

    private static StageHemisphere Mix(StageHemisphere from, StageHemisphere to, float amount) => new()
    {
        Direction = Normalize(Vector3.Lerp(from.Direction, to.Direction, amount)),
        FrontColor = Vector3.Lerp(from.FrontColor, to.FrontColor, amount),
        BackColor = Vector3.Lerp(from.BackColor, to.BackColor, amount)
    };

    /// <summary>Two lights that shine against each other have no direction. The game does not check that.</summary>
    private static Vector3 Normalize(Vector3 direction) =>
        direction.LengthSquared > 1e-8f ? Vector3.Normalize(direction) : -Vector3.UnitY;

    private readonly record struct Sum(Vector3 Direction, Vector3 Front, Vector3 Back, float Strength)
    {
        public Sum Add(LitCharacterLight light, float strength)
        {
            var own = GetLight(light);
            return new Sum(
                Direction + own.Direction * strength,
                Front + own.FrontColor * strength,
                Back + own.BackColor * strength,
                Strength + strength);
        }

        public StageHemisphere GetAverage() => new()
        {
            Direction = Normalize(Direction), FrontColor = Front / Strength, BackColor = Back / Strength
        };
    }
}
