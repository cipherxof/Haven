using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HavenStudio.Formats.Geo;
using HavenStudio.Navigation;
using OpenTK.Mathematics;

namespace HavenStudio.Services;

/// <summary>Finds a scale with which a map fills its picture. The game only has values for its own maps.</summary>
public static class MinimapFit
{
    /// <summary>The free part on each side of the map, where the grid has its letters: 8 of 256 pixels.</summary>
    private const double Margin = 1 / 32.0;
    /// <summary>The ground is first looked for on a picture that is larger than the size markers by this factor.</summary>
    private const double FirstSize = 1.3;
    /// <summary>
    /// Markers can lie outside of a map that is right: n022a has a fifth of them there. A map that lies somewhere else
    /// has almost all of them there.
    /// </summary>
    private const double SmallestShare = 0.5;

    /// <summary>Whether most places where players and items start are on the picture.</summary>
    public static bool IsOnPicture(IReadOnlyCollection<Vector3> spawns, MinimapPlane plane)
    {
        ArgumentNullException.ThrowIfNull(spawns);
        var inside = spawns.Count(spawn => plane.U(spawn.X) is >= 0 and <= 1 && plane.V(spawn.Z) is >= 0 and <= 1);
        return spawns.Count > 0 && inside >= spawns.Count * SmallestShare;
    }

    /// <param name="canvasWidth">The size of the picture in the units of the game.</param>
    public static MinimapProjection Find(
        IReadOnlyList<NavTriangle> collision,
        IReadOnlyList<GeoEffect> effects,
        IReadOnlyList<Vector3> spawns,
        int width,
        int height,
        double canvasWidth,
        double canvasHeight,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collision);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(spawns);
        var markers = MinimapSpawns.FindSize(effects) is { } size
            ? new[] { size.Middle - size.Size / 2, size.Middle + size.Size / 2 }
            : [];
        Vector2[] known = [.. spawns.Select(spawn => spawn.Xz), .. markers];
        if (known.Length == 0)
        {
            known = [new Vector2(-50000), new Vector2(50000)];
        }
        var (from, to) = (known.Aggregate(Vector2.ComponentMin), known.Aggregate(Vector2.ComponentMax));

        var first = Fill(from, to, 1 / FirstSize);
        var plane = MinimapSpawns.GetPlane([], first);
        var ground = MinimapGround.Find(collision, spawns, plane, width, height, cancellationToken);
        var cells = ground.Areas.Where(area => area.IsPlayable).SelectMany(area => area.Cells).Select(place => place.Cell).ToArray();
        if (cells.Length == 0)
        {
            return first;
        }
        var (left, right) = (cells.Min(cell => cell % ground.Columns), cells.Max(cell => cell % ground.Columns) + 1);
        var (top, bottom) = (cells.Min(cell => cell / ground.Columns), cells.Max(cell => cell / ground.Columns) + 1);
        // Ground that goes on beyond the picture has no end that could be shown.
        return Fill(
            new Vector2(left == 0 ? from.X : XOf(left), top == 0 ? from.Y : ZOf(top)),
            new Vector2(right == ground.Columns ? to.X : XOf(right), bottom == ground.Rows ? to.Y : ZOf(bottom)),
            1);

        float XOf(int column) => (float)(((double)column / ground.Columns - plane.OffsetU) / plane.ScaleU);
        float ZOf(int row) => (float)(((double)row / ground.Rows - plane.OffsetV) / plane.ScaleV);

        MinimapProjection Fill(Vector2 min, Vector2 max, double part)
        {
            var extent = Vector2.ComponentMax(max - min, new Vector2(1000));
            var margin = Margin * Math.Min(width, height);
            var scale = part * Math.Min(
                canvasWidth * (1 - 2 * margin / width) / extent.X, canvasHeight * (1 - 2 * margin / height) / extent.Y);
            // Short numbers, because people copy them.
            scale = Math.Max(0.001, Math.Floor(scale * 1000) / 1000);
            var middle = (min + max) / 2;
            return new MinimapProjection(
                scale, scale, 0 - Math.Round(middle.X / 10.0) * 10, 0 - Math.Round(middle.Y / 10.0) * 10, canvasWidth, canvasHeight);
        }
    }
}
