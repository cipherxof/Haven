using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HavenStudio.Services;

/// <summary>Which heights a picture of the map shows.</summary>
public readonly record struct MinimapRange(float From, float To)
{
    public bool Contains(float height) => height >= From && height < To;
}

/// <summary>Finds heights that separate the floors of a map.</summary>
public static partial class MinimapFloors
{
    /// <summary>The size of a step between heights that are tried.</summary>
    private const int Step = 250;
    /// <summary>Two places above each other are different floors when this fits between them.</summary>
    private const float SmallestStorey = 1500;

    /// <summary>
    /// The floor that the name of a picture has, such as 2 for map_n005a_2F_alp and -1 for map_n005a_B1F_alp. A picture
    /// without one shows the ground.
    /// </summary>
    public static int GetStorey(string name) =>
        StoreyPattern().Match(name) is { Success: true } match
            ? int.Parse(match.Groups[2].Value) * (match.Groups[1].Length > 0 ? -1 : 1)
            : 1;

    /// <summary>
    /// Cuts the map into floors, from the lowest to the highest. A cut is good when it separates many places that are
    /// above each other, and bad when people walk through it.
    /// </summary>
    public static IReadOnlyList<MinimapRange> Suggest(
        MinimapGround ground, IEnumerable<MinimapArea> areas, int count)
    {
        ArgumentNullException.ThrowIfNull(ground);
        ArgumentNullException.ThrowIfNull(areas);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var places = areas
            .SelectMany(area => area.Cells)
            .GroupBy(place => place.Cell, place => ground.HeightOf(place.Step))
            .Select(heights => heights.Order().ToArray())
            .ToArray();
        if (places.Length == 0)
        {
            return Enumerable.Repeat(new MinimapRange(0, 0), count).ToArray();
        }

        var bottom = MathF.Floor(places.Min(heights => heights[0]) / Step) * Step;
        var top = (MathF.Floor(places.Max(heights => heights[^1]) / Step) + 1) * Step;
        var steps = (int)((top - bottom) / Step);
        var walkers = new int[steps + 1];
        var pairs = new Dictionary<(int Low, int High), int>();
        foreach (var heights in places)
        {
            foreach (var height in heights)
            {
                walkers[(int)((height - bottom) / Step)]++;
            }
            foreach (var (low, high) in heights.Zip(heights.Skip(1)).Where(pair => pair.Second - pair.First > SmallestStorey))
            {
                var key = ((int)((low - bottom) / Step), (int)((high - bottom) / Step));
                pairs[key] = pairs.GetValueOrDefault(key) + 1;
            }
        }

        var cuts = FindCuts([]).Cuts.Select(cut => bottom + cut * Step).ToArray();
        float[] borders = [bottom, .. cuts, .. Enumerable.Repeat(top, count - cuts.Length)];
        return borders.Zip(borders.Skip(1), (from, to) => new MinimapRange(from, to)).ToArray();

        (long Score, int[] Cuts) FindCuts(int[] cuts)
        {
            var best = (Score: Rate(cuts), Cuts: cuts);
            if (cuts.Length < count - 1)
            {
                for (var cut = cuts.LastOrDefault() + 1; cut < steps; cut++)
                {
                    var tried = FindCuts([.. cuts, cut]);
                    best = tried.Score > best.Score ? tried : best;
                }
            }
            return best;
        }

        long Rate(int[] cuts) =>
            pairs.Where(pair => cuts.Any(cut => pair.Key.Low < cut && cut <= pair.Key.High)).Sum(pair => (long)pair.Value) -
            cuts.Sum(cut => (long)walkers[cut - 1] + walkers[cut]);
    }

    /// <summary>
    /// Gives the floors of a map to its pictures. A map can have fewer floors than pictures. Its largest floor is then on
    /// the main picture if possible, and the pictures that are left stay empty.
    /// </summary>
    /// <param name="main">Which of the pictures, from the lowest floor up, is the main one.</param>
    public static IReadOnlyList<MinimapRange> Assign(
        MinimapGround ground, IReadOnlyCollection<MinimapArea> areas, int count, int main)
    {
        var suggested = Suggest(ground, areas, count);
        var floors = suggested.Where(range => range.To > range.From).ToArray();
        if (floors.Length is 0 || floors.Length == count)
        {
            return suggested;
        }
        var places = areas.SelectMany(area => area.Cells).Select(place => ground.HeightOf(place.Step)).ToArray();
        var largest = Array.IndexOf(floors, floors.MaxBy(floor => places.Count(floor.Contains)));
        var first = Math.Clamp(main - largest, 0, count - floors.Length);
        return Enumerable.Range(0, count)
            .Select(picture => picture < first ? new MinimapRange(floors[0].From, floors[0].From)
                : picture < first + floors.Length ? floors[picture - first]
                : new MinimapRange(floors[^1].To, floors[^1].To))
            .ToArray();
    }

    /// <summary>
    /// The height that a floor is drawn weakest at: its ground, without single deep places. The floors above the main one
    /// are drawn stronger, but a basement starts again.
    /// </summary>
    public static float FindLevel(
        MinimapGround ground, IReadOnlyCollection<MinimapArea> areas, MinimapRange main, MinimapRange range)
    {
        var level = FindGround(main);
        return range.To <= main.To && FindGround(range) < level - SmallestStorey ? FindGround(range) : level;

        float FindGround(MinimapRange floor)
        {
            var heights = areas.SelectMany(area => area.Cells)
                .Select(place => ground.HeightOf(place.Step))
                .Where(floor.Contains)
                .Order()
                .ToArray();
            return heights.Length == 0 ? floor.From : heights[heights.Length / 20];
        }
    }

    [GeneratedRegex(@"_(B?)(\d)F", RegexOptions.IgnoreCase)]
    private static partial Regex StoreyPattern();
}
