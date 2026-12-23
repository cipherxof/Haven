using System;
using System.Collections.Generic;
using System.Linq;

namespace HavenStudio.Services;

/// <summary>
/// Draws the picture that lies over the full map, as the maps of the game have it: a faint frame with a cross at every
/// corner of its fields, letters on top and numbers on the left.
/// </summary>
public static class MinimapGrid
{
    private const byte Line = 48;
    private const byte Label = 141;
    /// <summary>How many fields the longer side has.</summary>
    private const int MostFields = 5;
    private const int Margin = 6;
    private const int Arm = 3;
    private const int LetterSize = 5;
    private const int LabelDistance = 3;

    private static readonly string[][] Letters =
    [
        [" ### ", "    #", " ####", "#   #", " ####"],
        ["#    ", "#    ", "#### ", "#   #", "#### "],
        [" ####", "#    ", "#    ", "#    ", " ####"],
        ["    #", "    #", " ####", "#   #", " ####"],
        [" ### ", "#   #", "#####", "#    ", " ####"]
    ];

    private static readonly string[][] Numbers =
    [
        ["  #  ", " ##  ", "  #  ", "  #  ", " ### "],
        ["#### ", "    #", " ### ", "#    ", "#####"],
        ["#### ", "    #", " ### ", "    #", "#### "],
        ["#   #", "#   #", " ####", "    #", "    #"],
        ["#####", "#    ", "#### ", "    #", "#### "]
    ];

    /// <param name="floors">How opaque the pictures of the map are, which the frame goes around.</param>
    public static byte[] Paint(int width, int height, IReadOnlyCollection<byte[]> floors)
    {
        ArgumentNullException.ThrowIfNull(floors);
        var drawn = Enumerable.Range(0, width * height).Where(pixel => floors.Any(floor => floor[pixel] != 0)).ToArray();
        var left = Math.Max(0, drawn.Select(pixel => pixel % width).DefaultIfEmpty(0).Min() - Margin);
        var right = Math.Min(width - 1, drawn.Select(pixel => pixel % width).DefaultIfEmpty(width).Max() + Margin);
        var top = Math.Max(0, drawn.Select(pixel => pixel / width).DefaultIfEmpty(0).Min() - Margin);
        var bottom = Math.Min(height - 1, drawn.Select(pixel => pixel / width).DefaultIfEmpty(height).Max() + Margin);

        var field = Math.Max(right - left, bottom - top) / (float)MostFields;
        var columns = Divide(left, right);
        var rows = Divide(top, bottom);
        var picture = new byte[width * height];
        foreach (var x in new[] { left, right })
        {
            Draw(x, top, x, bottom);
        }
        foreach (var y in new[] { top, bottom })
        {
            Draw(left, y, right, y);
        }
        foreach (var x in columns)
        {
            foreach (var y in rows)
            {
                Draw(x - Arm, y, x + Arm, y);
                Draw(x, y - Arm, x, y + Arm);
            }
        }
        for (var column = 0; column < columns.Length - 1; column++)
        {
            Write(Letters[column], (columns[column] + columns[column + 1] - LetterSize) / 2, top + LabelDistance);
        }
        for (var row = 0; row < rows.Length - 1; row++)
        {
            Write(Numbers[row], left + LabelDistance, (rows[row] + rows[row + 1] - LetterSize) / 2);
        }
        return picture;

        // The fields are about as wide as they are high.
        int[] Divide(int from, int to)
        {
            var count = Math.Clamp((int)MathF.Round((to - from) / field), 1, MostFields);
            return Enumerable.Range(0, count + 1).Select(index => from + (to - from) * index / count).ToArray();
        }

        void Draw(int fromX, int fromY, int toX, int toY)
        {
            for (var y = Math.Max(top, fromY); y <= Math.Min(bottom, toY); y++)
            {
                for (var x = Math.Max(left, fromX); x <= Math.Min(right, toX); x++)
                {
                    picture[y * width + x] = Line;
                }
            }
        }

        void Write(string[] shape, int x, int y)
        {
            for (var pixel = 0; pixel < LetterSize * LetterSize; pixel++)
            {
                var (column, row) = (x + pixel % LetterSize, y + pixel / LetterSize);
                if (shape[pixel / LetterSize][pixel % LetterSize] == '#' && column < right && row < bottom)
                {
                    picture[row * width + column] = Label;
                }
            }
        }
    }
}
