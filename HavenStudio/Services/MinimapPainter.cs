using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace HavenStudio.Services;

/// <summary>
/// Draws a floor in the way of the maps that came with the game. Those are white, and everything in them is a matter of
/// how opaque they are: ground is faint and gets stronger with every storey, walls are lines of one pixel, the main floor
/// has an outline of two, things that a player can look over have a weaker line, and stairs are hatched.
/// </summary>
public static class MinimapPainter
{
    private const byte Wall = 255;
    private const byte LowThing = 84;
    private static readonly byte[] Storeys = [26, 65, 116, 169];

    private const float StoreyHeight = 4000;
    /// <summary>The part of a storey in which the strength changes, for ramps and hills.</summary>
    private const float Blend = 0.3f;
    /// <summary>A step that players do not walk up is a line.</summary>
    private const float Ledge = 600;
    /// <summary>Players can look over things that are not higher.</summary>
    private const float EyeHeight = 1500;
    private const float SmallestClimb = 150;
    private const int StairSpacing = 3;

    private enum Place : byte
    {
        Unknown,
        Ground,
        LowThing,
        Wall,
        Outside
    }

    /// <param name="range">The heights that belong to the floor.</param>
    /// <param name="level">The height that is drawn weakest.</param>
    /// <param name="isMain">Whether it is the floor with the outline of the map.</param>
    /// <returns>How opaque every pixel is, from the top left.</returns>
    public static byte[] Paint(
        MinimapGround ground,
        IEnumerable<MinimapArea> areas,
        MinimapRange range,
        float level,
        bool isMain,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ground);
        ArgumentNullException.ThrowIfNull(areas);
        var heights = FindHeights(ground, areas, range);
        cancellationToken.ThrowIfCancellationRequested();
        var places = FindPlaces(ground, heights);
        cancellationToken.ThrowIfCancellationRequested();

        var (width, height, detail) = (ground.Width, ground.Height, ground.Detail);
        var half = detail * detail / 2;
        var kinds = new Place[width * height];
        var means = new float[width * height];
        var isLine = new bool[width * height];
        var stairs = new bool[width * height];
        for (var pixel = 0; pixel < kinds.Length; pixel++)
        {
            var counts = new int[5];
            var (sum, thin, ledges, steps) = (0f, 0, 0, 0);
            foreach (var cell in CellsOf(pixel))
            {
                counts[(int)places[cell]]++;
                if (places[cell] == Place.Ground)
                {
                    sum += heights[cell];
                    steps += ground.IsStairs(cell) ? 1 : 0;
                    ledges += IsLedge(cell, 1) || IsLedge(cell, ground.Columns) ? 1 : 0;
                }
                else if (places[cell] != Place.LowThing && (IsThin(cell, 1) || IsThin(cell, ground.Columns)))
                {
                    thin++;
                }
            }
            var (walked, low) = (counts[(int)Place.Ground], counts[(int)Place.LowThing]);
            means[pixel] = walked > 0 ? sum / walked : float.NaN;
            kinds[pixel] = walked >= half ? Place.Ground
                : walked + low >= half ? Place.LowThing
                : counts[(int)Place.Outside] >= half ? Place.Outside : Place.Wall;
            isLine[pixel] = kinds[pixel] == Place.Ground && (thin * 2 >= detail || ledges * 4 >= detail * 3);
            stairs[pixel] = walked >= half && steps * 2 >= walked;
        }

        var picture = new byte[width * height];
        for (var pixel = 0; pixel < picture.Length; pixel++)
        {
            picture[pixel] = kinds[pixel] switch
            {
                Place.Ground when isLine[pixel] || IsStep(pixel) => Wall,
                Place.Ground => GetStrength(means[pixel] - level),
                Place.LowThing => HasNeighbor(pixel, near => kinds[near] == Place.Ground)
                    ? LowThing
                    : Neighbors(pixel).Select(near => picture[near]).DefaultIfEmpty(Storeys[0]).Min(),
                _ when HasNeighbor(pixel, near => kinds[near] is Place.Ground or Place.LowThing) => Wall,
                _ => 0
            };
        }
        if (!isMain)
        {
            return picture;
        }
        var outline = Enumerable.Range(0, picture.Length)
            .Where(pixel => picture[pixel] == 0 && kinds[pixel] == Place.Outside &&
                            HasNeighbor(pixel, near => picture[near] == Wall && kinds[near] == Place.Outside))
            .ToArray();
        foreach (var pixel in outline)
        {
            picture[pixel] = Wall;
        }
        return picture;

        IEnumerable<int> CellsOf(int pixel)
        {
            var (row, column) = Math.DivRem(pixel, width);
            for (var y = row * detail; y < (row + 1) * detail; y++)
            {
                for (var x = column * detail; x < (column + 1) * detail; x++)
                {
                    yield return y * ground.Columns + x;
                }
            }
        }

        IEnumerable<int> Neighbors(int pixel)
        {
            var (row, column) = Math.DivRem(pixel, width);
            for (var y = Math.Max(0, row - 1); y <= Math.Min(height - 1, row + 1); y++)
            {
                for (var x = Math.Max(0, column - 1); x <= Math.Min(width - 1, column + 1); x++)
                {
                    if (x != column || y != row)
                    {
                        yield return y * width + x;
                    }
                }
            }
        }

        bool HasNeighbor(int pixel, Func<int, bool> matches) => Neighbors(pixel).Any(matches);

        bool IsLedge(int cell, int next) =>
            cell + next < heights.Length && places[cell + next] == Place.Ground &&
            MathF.Abs(heights[cell + next] - heights[cell]) > Ledge;

        // A wall that is thinner than a pixel, with ground on both sides.
        bool IsThin(int cell, int next)
        {
            var before = 1;
            while (before < detail && cell - before * next >= 0 && places[cell - before * next] != Place.Ground)
            {
                before++;
            }
            var after = 1;
            while (before + after <= detail && cell + after * next < places.Length &&
                   places[cell + after * next] != Place.Ground)
            {
                after++;
            }
            return before + after <= detail && cell - before * next >= 0 && cell + after * next < places.Length;
        }

        // The lines lie across the way up.
        bool IsStep(int pixel)
        {
            if (!stairs[pixel])
            {
                return false;
            }
            var (row, column) = Math.DivRem(pixel, width);
            var across = Climb(column > 0 ? pixel - 1 : pixel, column < width - 1 ? pixel + 1 : pixel);
            var down = Climb(row > 0 ? pixel - width : pixel, row < height - 1 ? pixel + width : pixel);
            return Math.Max(across, down) > SmallestClimb && (across >= down ? column : row) % StairSpacing == 0;
        }

        float Climb(int from, int to) =>
            float.IsNaN(means[from]) || float.IsNaN(means[to]) ? 0 : MathF.Abs(means[to] - means[from]);
    }

    private static byte GetStrength(float height)
    {
        var storey = Math.Clamp(height / StoreyHeight, 0, Storeys.Length - 1);
        var index = Math.Min((int)storey, Storeys.Length - 2);
        var part = Math.Clamp((storey - index - (1 - Blend) / 2) / Blend, 0, 1);
        return (byte)MathF.Round(Storeys[index] + (Storeys[index + 1] - Storeys[index]) * part);
    }

    /// <summary>The height of the ground in every cell. Where two places are above each other, the upper one counts.</summary>
    private static float[] FindHeights(MinimapGround ground, IEnumerable<MinimapArea> areas, MinimapRange range)
    {
        var heights = new float[ground.Columns * ground.Rows];
        Array.Fill(heights, float.NaN);
        foreach (var (cell, step) in areas.SelectMany(area => area.Cells))
        {
            var height = ground.HeightOf(step);
            if (range.Contains(height) && !(heights[cell] >= height))
            {
                heights[cell] = height;
            }
        }

        // Single cells between others come from small bumps in the collision.
        var filled = (float[])heights.Clone();
        for (var cell = ground.Columns; cell < heights.Length - ground.Columns; cell++)
        {
            if (float.IsNaN(heights[cell]))
            {
                float[] around =
                [
                    heights[cell - 1], heights[cell + 1], heights[cell - ground.Columns], heights[cell + ground.Columns]
                ];
                if (around.Count(height => !float.IsNaN(height)) >= 3)
                {
                    filled[cell] = around.Where(height => !float.IsNaN(height)).Average();
                }
            }
        }
        return filled;
    }

    /// <summary>What the cells without ground are.</summary>
    private static Place[] FindPlaces(MinimapGround ground, float[] heights)
    {
        var places = Array.ConvertAll(heights, height => float.IsNaN(height) ? Place.Unknown : Place.Ground);
        var (columns, rows) = (ground.Columns, ground.Rows);
        for (var cell = 0; cell < places.Length; cell++)
        {
            if (places[cell] != Place.Unknown)
            {
                continue;
            }
            // All cells that belong together, first as a wall, so that none is visited twice.
            var cells = new List<int>();
            var (isOutside, floor, borders) = (false, 0f, 0);
            Visit(cell);
            for (var index = 0; index < cells.Count; index++)
            {
                var (row, column) = Math.DivRem(cells[index], columns);
                isOutside |= row == 0 || column == 0 || row == rows - 1 || column == columns - 1;
                Look(column > 0, cells[index] - 1);
                Look(column < columns - 1, cells[index] + 1);
                Look(row > 0, cells[index] - columns);
                Look(row < rows - 1, cells[index] + columns);
            }
            var kind = isOutside ? Place.Outside : Place.Wall;
            if (!isOutside && borders > 0)
            {
                var low = cells.Count(hole => ground.FindTop(hole, floor / borders, EyeHeight) is > 0 and <= EyeHeight);
                kind = low * 2 > cells.Count ? Place.LowThing : Place.Wall;
            }
            foreach (var hole in cells)
            {
                places[hole] = kind;
            }

            void Visit(int next)
            {
                places[next] = Place.Wall;
                cells.Add(next);
            }

            void Look(bool isInside, int next)
            {
                if (!isInside)
                {
                    return;
                }
                if (places[next] == Place.Unknown)
                {
                    Visit(next);
                }
                else if (!float.IsNaN(heights[next]))
                {
                    floor += heights[next];
                    borders++;
                }
            }
        }
        return places;
    }
}
