using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Services;

/// <summary>
/// The lines with which SaveMGO for the Arcade version shows a map at the right place. The scale of the maps is part of
/// the program and not of the stage.
/// </summary>
/// <param name="FullMap">For kPluginPlacements in src/features/menus/briefing.cpp.</param>
/// <param name="SmallMap">For kStageMaps in src/features/hud/minimap.cpp. Null without the size markers of the stage.</param>
/// <param name="Hint">What else a new stage needs, or empty.</param>
public sealed record MinimapCode(string FullMap, string? SmallMap, string Hint)
{
    /// <summary>The radius of the round map in the units of the HUD, from its layout second_sonar_map.la2.</summary>
    private const double DiscRadius = 1712;
    private const double UsualZoom = 0.033;
    private const double NearZoom = 0.052;
    /// <summary>Smaller maps are shown from nearer, such as n007a.</summary>
    private const double SmallMapSize = 75000;
    /// <summary>What the game takes for the height of a player is this far above the ground.</summary>
    private const float PlayerHeight = 850;

    private static readonly string[] NearMaps = ["n006a", "n007a", "n009a", "n010a"];

    /// <param name="size">The size markers of the stage, or null.</param>
    /// <param name="centre">The marker in the middle of the stage.</param>
    /// <param name="extent">How large the drawn map is.</param>
    public static MinimapCode Create(
        string stage,
        MinimapSet set,
        MinimapProjection projection,
        Vector2? size,
        Vector2? centre,
        Vector2 extent,
        float lowest,
        float highest)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(set);
        var name = stage.Length < 5 ? stage : stage[..5].ToLowerInvariant();
        // Only the small map takes the variants of a map for the first one.
        var family = MinimapSet.IsMap(name) && name[0] == 'n' ? name[..4] + "a" : name;
        var full = $"{{\"{name}\", {Number(projection.ScaleX)}, {Number(projection.ScaleZ)}, " +
            $"{Number(projection.OffsetX)}, {Number(projection.OffsetZ)}}},";
        var hint = MinimapSet.Find(stage) != null ? string.Empty
            : $"PluginMapStage in briefing.cpp also has to return \"{(set.Map == "moses" ? "n018a" : set.Map)}\" for {name}, because it uses those pictures.";
        if (size is not { X: > 0, Y: > 0 } stageSize || centre is not { } middle)
        {
            return new MinimapCode(full, null, hint);
        }

        // The round map shows a part of the picture, e wide, around the player: u = (c + x - centre) / (a * size) + 0.5 + f.
        var isNear = NearMaps.Contains(family) || Math.Max(extent.X, extent.Y) < SmallMapSize;
        var isHalf = set.Width > set.Height;
        var perUnitX = projection.ScaleX / projection.CanvasWidth;
        var perUnitZ = projection.ScaleZ / projection.CanvasHeight;
        var window = 2 * DiscRadius / (isNear ? NearZoom : UsualZoom) * perUnitZ;
        double[] values =
        [
            1 / (perUnitX * stageSize.X),
            1 / (perUnitZ * stageSize.Y),
            middle.X + projection.OffsetX,
            middle.Y + projection.OffsetZ,
            window,
            isHalf ? -0.25 - window / 4 : -window / 2,
            0.5 - window / 2
        ];
        var small = $"{{\"{family}\", {{{Names(false)}}}, {{{Names(true)}}}, Alphas::{set.Alphas}, " +
            $"{string.Join(", ", values.Select(Number))}, {(isNear ? "kScaleNear" : "kScaleDefault")}, " +
            $"{(isHalf ? "true" : "false")}, {Height(highest)}, {Height(lowest)}}},";
        return new MinimapCode(full, small, hint);

        string Names(bool forFewPlayers) => string.Join(", ", set.Names
            .Where(picture => picture.Contains("_mini_", StringComparison.Ordinal) == forFewPlayers)
            .Select(picture => $"\"{picture}\""));
    }

    private static string Number(double value) => value.ToString("0.0####", CultureInfo.InvariantCulture) + "f";

    private static string Height(float ground) => MathF.Round(ground + PlayerHeight).ToString(CultureInfo.InvariantCulture);
}
