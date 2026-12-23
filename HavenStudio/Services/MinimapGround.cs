using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Formats.Geo;
using HavenStudio.Navigation;
using OpenTK.Mathematics;

namespace HavenStudio.Services;

/// <summary>A part of the map that players can walk through without climbing.</summary>
/// <param name="cells">Where it is, and how high: a cell of the map and a step of the height.</param>
public sealed class MinimapArea(IReadOnlyList<(int Cell, short Step)> cells, float lowest, float highest, int spawns)
{
    internal IReadOnlyList<(int Cell, short Step)> Cells { get; } = cells;
    public float Lowest { get; } = lowest;
    public float Highest { get; } = highest;

    /// <summary>How many places the area has where players or items start.</summary>
    public int Spawns { get; } = spawns;

    /// <summary>Whether players are meant to get here.</summary>
    public bool IsPlayable { get; internal set; }

    internal bool IsFlat => Highest - Lowest <= FlatHeight;

    private const float FlatHeight = 200;
}

/// <summary>
/// Finds where players can stand from the collision. The map is cut into cells that are smaller than a pixel of the
/// picture. Every cell has a bit for each step of the height, for the solid parts and for the floors.
/// </summary>
public sealed class MinimapGround
{
    /// <summary>The height of a step in units of the game, which are millimetres.</summary>
    internal const float StepHeight = 100;
    private const int MostSteps = 512;
    private const int BitsOfWord = 64;

    /// <summary>A player walks up this much, which is more than the steps of stairs.</summary>
    private const int WalkSteps = 3;
    /// <summary>Things below the knee do not stop a player.</summary>
    private const int KneeSteps = 5;
    /// <summary>The room that a player who crouches needs.</summary>
    private const int HeadSteps = 12;
    /// <summary>The slope of a floor: how much its normal points up.</summary>
    private const float FlattestWall = 0.6f;
    /// <summary>How far below a marker the ground can be.</summary>
    private const int MarkerSteps = 12;
    private const int SmallestArea = 60;
    /// <summary>
    /// Roofs have no spawns, but a marker can be on one by accident. A flat part needs this share of the markers that
    /// the best part has.
    /// </summary>
    private const float SmallestShare = 0.01f;
    /// <summary>Pictures of the usual size get this many cells for a pixel in each direction.</summary>
    private const int FineDetail = 4;
    private const int UsualPixels = 256 * 256;

    /// <summary>A triangle has up to four more corners after it was cut to a cell.</summary>
    private const int MostCorners = 7;
    /// <summary>A part of a cell that is too small to count.</summary>
    private const float Sliver = 0.001f;

    private static readonly uint[] SpawnGroups =
        [.. new[] { "START", "RES", "RULE", "ITEM" }.Select(name => Utils.String.HashString(name))];

    private readonly ulong[] _solid;
    private readonly ulong[] _floor;
    private readonly HashSet<int> _stairs;
    private readonly int _words;

    private MinimapGround(int width, int height, int detail, float bottom, int words)
    {
        (Width, Height, Detail, Bottom, _words) = (width, height, detail, bottom, words);
        (Columns, Rows) = (width * detail, height * detail);
        _solid = new ulong[Columns * Rows * words];
        _floor = new ulong[Columns * Rows * words];
        _stairs = [];
    }

    /// <summary>The size of the picture.</summary>
    public int Width { get; }
    public int Height { get; }
    /// <summary>The largest first.</summary>
    public IReadOnlyList<MinimapArea> Areas { get; private set; } = [];

    internal int Detail { get; }
    internal int Columns { get; }
    internal int Rows { get; }
    internal float Bottom { get; }

    /// <summary>The positions of the markers where players and items start.</summary>
    public static IReadOnlyList<Vector3> FindSpawns(IEnumerable<GeoEffect> rootEffects)
    {
        ArgumentNullException.ThrowIfNull(rootEffects);
        return Utils.TreeTraversal.Flatten(rootEffects, effect => effect.Children)
            .Where(effect => SpawnGroups.Contains((uint)effect.Name))
            .SelectMany(group => Utils.TreeTraversal.Flatten(group.Children, effect => effect.Children))
            .Distinct()
            .Where(effect => GeoEffectLayout.GetPositionSlot(effect.Index) != 0)
            .Select(effect => new Vector3(effect.X, effect.Y, effect.Z))
            .ToArray();
    }

    /// <param name="plane">How the world lies on the picture.</param>
    public static MinimapGround Find(
        IReadOnlyList<NavTriangle> collision,
        IReadOnlyList<Vector3> spawns,
        MinimapPlane plane,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collision);
        ArgumentNullException.ThrowIfNull(spawns);
        var triangles = collision.Where(triangle => (triangle.Attribute & GeoCollisionAttributes.Player) != 0).ToArray();
        var heights = triangles.SelectMany(triangle => new[] { triangle.Y0, triangle.Y1, triangle.Y2 }).DefaultIfEmpty();
        var bottom = MathF.Floor(heights.Min() / StepHeight - 1) * StepHeight;
        var steps = Math.Clamp((int)((heights.Max() - bottom) / StepHeight) + HeadSteps + 2, 1, MostSteps);

        var ground = new MinimapGround(
            width, height, width * height > UsualPixels ? FineDetail / 2 : FineDetail, bottom, (steps - 1) / BitsOfWord + 1);
        ground.Draw(triangles, plane, cancellationToken);
        ground.Areas = ground.FindAreas(spawns, plane, cancellationToken);
        return ground;
    }

    internal bool IsStairs(int cell) => _stairs.Contains(cell);

    internal float HeightOf(int step) => Bottom + step * StepHeight;

    /// <summary>How high something solid goes on above a floor, or 0 when nothing starts below a height.</summary>
    internal float FindTop(int cell, float floor, float startsBelow)
    {
        var step = (int)((floor - Bottom) / StepHeight);
        var top = 0;
        // Most things are hollow. A gap that nobody fits into is part of the thing.
        for (var above = 1; above <= Math.Max(startsBelow / StepHeight, top + KneeSteps); above++)
        {
            if (Has(_solid, cell, step + above))
            {
                top = above;
            }
        }
        return top * StepHeight;
    }

    private bool Has(ulong[] bits, int cell, int step) =>
        step >= 0 && step < _words * BitsOfWord &&
        (bits[cell * _words + step / BitsOfWord] >> (step % BitsOfWord) & 1) != 0;

    private bool CanStand(int cell, int step)
    {
        if (!Has(_floor, cell, step) || Has(_floor, cell, step + 1))
        {
            return false;
        }
        for (var above = KneeSteps; above <= HeadSteps; above++)
        {
            if (Has(_solid, cell, step + above))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Fills the cells that every triangle goes through. Only the part of it on the picture takes time, because a new map
    /// can stand on ground that is far larger.
    /// </summary>
    private void Draw(NavTriangle[] triangles, MinimapPlane plane, CancellationToken cancellationToken)
    {
        var stairs = new bool[Columns * Rows];
        Parallel.ForEach(triangles, new ParallelOptions { CancellationToken = cancellationToken }, triangle =>
        {
            var corner = new Vector3(triangle.X0, triangle.Y0, triangle.Z0);
            var normal = Vector3.Cross(
                new Vector3(triangle.X1, triangle.Y1, triangle.Z1) - corner, new Vector3(triangle.X2, triangle.Y2, triangle.Z2) - corner);
            if (normal.Length < 1)
            {
                return;
            }
            var isFloor = Math.Abs(normal.Y) / normal.Length > FlattestWall;
            var isStairs = isFloor && (triangle.Attribute & GeoCollisionAttributes.Stairway) != 0;

            // In cells and steps from here on.
            Span<Vector3> corners =
            [
                ToCells(triangle.X0, triangle.Y0, triangle.Z0),
                ToCells(triangle.X1, triangle.Y1, triangle.Z1),
                ToCells(triangle.X2, triangle.Y2, triangle.Z2)
            ];
            Span<Vector3> strip = stackalloc Vector3[MostCorners];
            Span<Vector3> part = stackalloc Vector3[MostCorners];
            Span<Vector3> spare = stackalloc Vector3[MostCorners];
            var (top, bottom) = FindRange(corners, 2, Rows);
            for (var row = top; row <= bottom; row++)
            {
                var stripLength = Clip(corners, strip, spare, 2, row);
                if (stripLength == 0)
                {
                    continue;
                }
                var (left, right) = FindRange(strip[..stripLength], 0, Columns);
                for (var column = left; column <= right; column++)
                {
                    var length = Clip(strip[..stripLength], part, spare, 0, column);
                    // A floor that only touches a cell with its edge is not in it.
                    if (length == 0 || isFloor && (Extent(part[..length], 0) < Sliver || Extent(part[..length], 2) < Sliver))
                    {
                        continue;
                    }
                    var cell = row * Columns + column;
                    var (lowest, highest) = FindRange(part[..length], 1, _words * BitsOfWord);
                    for (var step = lowest; step <= highest; step++)
                    {
                        Set(_solid, cell, step);
                        if (isFloor)
                        {
                            Set(_floor, cell, step);
                        }
                    }
                    if (isStairs)
                    {
                        stairs[cell] = true;
                    }
                }
            }
        });
        _stairs.UnionWith(Enumerable.Range(0, stairs.Length).Where(cell => stairs[cell]));

        Vector3 ToCells(float x, float y, float z) => new(
            (float)(plane.U(x) * Columns), (y - Bottom) / StepHeight, (float)(plane.V(z) * Rows));

        void Set(ulong[] bits, int cell, int step)
        {
            ref var word = ref bits[cell * _words + step / BitsOfWord];
            var bit = 1UL << (step % BitsOfWord);
            if ((word & bit) == 0)
            {
                Interlocked.Or(ref word, bit);
            }
        }
    }

    /// <summary>The whole numbers from the first to the last that a shape reaches, within 0 and a number.</summary>
    private static (int First, int Last) FindRange(ReadOnlySpan<Vector3> shape, int axis, int count)
    {
        var (min, max) = (float.MaxValue, float.MinValue);
        foreach (var corner in shape)
        {
            (min, max) = (Math.Min(min, corner[axis]), Math.Max(max, corner[axis]));
        }
        return ((int)Math.Max(0, MathF.Floor(min)), (int)Math.Min(count - 1, MathF.Floor(max)));
    }

    private static float Extent(ReadOnlySpan<Vector3> shape, int axis)
    {
        var (min, max) = (float.MaxValue, float.MinValue);
        foreach (var corner in shape)
        {
            (min, max) = (Math.Min(min, corner[axis]), Math.Max(max, corner[axis]));
        }
        return max - min;
    }

    /// <summary>Cuts out the part of a shape between a whole number and the next one.</summary>
    /// <returns>How many corners the part has.</returns>
    private static int Clip(ReadOnlySpan<Vector3> shape, Span<Vector3> result, Span<Vector3> spare, int axis, int from)
    {
        var length = Cut(shape, spare, axis, from, 1);
        return Cut(spare[..length], result, axis, from + 1 - Sliver, -1);

        // What is on one side of a plane stays.
        static int Cut(ReadOnlySpan<Vector3> shape, Span<Vector3> result, int axis, float place, int side)
        {
            var count = 0;
            for (var index = 0; index < shape.Length; index++)
            {
                var (corner, next) = (shape[index], shape[(index + 1) % shape.Length]);
                var (distance, nextDistance) = ((corner[axis] - place) * side, (next[axis] - place) * side);
                if (distance >= 0)
                {
                    result[count++] = corner;
                }
                if (distance > 0 && nextDistance < 0 || distance < 0 && nextDistance > 0)
                {
                    result[count++] = Vector3.Lerp(corner, next, distance / (distance - nextDistance));
                }
            }
            return count;
        }
    }

    private IReadOnlyList<MinimapArea> FindAreas(
        IReadOnlyList<Vector3> spawns, MinimapPlane plane, CancellationToken cancellationToken)
    {
        var starts = new HashSet<(int Cell, short Step)>();
        foreach (var spawn in spawns)
        {
            var column = (int)Math.Floor(plane.U(spawn.X) * Columns);
            var row = (int)Math.Floor(plane.V(spawn.Z) * Rows);
            var step = (int)((spawn.Y - Bottom) / StepHeight);
            if (column >= 0 && row >= 0 && column < Columns && row < Rows &&
                Enumerable.Range(0, MarkerSteps).Select(down => step + 2 - down)
                    .FirstOrDefault(place => CanStand(row * Columns + column, place), -1) is >= 0 and var ground)
            {
                starts.Add((row * Columns + column, (short)ground));
            }
        }

        var areas = new List<MinimapArea>();
        var visited = new ulong[_floor.Length];
        var waiting = new Queue<(int Cell, short Step)>();
        for (var cell = 0; cell < Columns * Rows; cell++)
        {
            if (cell % Columns == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            for (var word = 0; word < _words; word++)
            {
                for (var bits = _floor[cell * _words + word] & ~visited[cell * _words + word]; bits != 0; bits &= bits - 1)
                {
                    var step = word * BitsOfWord + System.Numerics.BitOperations.TrailingZeroCount(bits);
                    if (CanStand(cell, step) && !Has(visited, cell, step))
                    {
                        var cells = Walk(cell, step);
                        if (cells.Count >= SmallestArea)
                        {
                            areas.Add(new MinimapArea(
                                cells,
                                HeightOf(cells.Min(place => place.Step)),
                                HeightOf(cells.Max(place => place.Step)),
                                cells.Count(starts.Contains)));
                        }
                    }
                }
            }
        }
        var most = areas.Select(area => area.Spawns).DefaultIfEmpty().Max();
        foreach (var area in areas)
        {
            area.IsPlayable = area.Spawns > (area.IsFlat ? most * SmallestShare : 0);
        }
        return areas.OrderByDescending(area => area.Cells.Count).ToArray();

        List<(int Cell, short Step)> Walk(int firstCell, int firstStep)
        {
            var cells = new List<(int Cell, short Step)>();
            Visit(firstCell, firstStep);
            while (waiting.TryDequeue(out var place))
            {
                var (row, column) = Math.DivRem(place.Cell, Columns);
                Try(column > 0, place.Cell - 1);
                Try(column < Columns - 1, place.Cell + 1);
                Try(row > 0, place.Cell - Columns);
                Try(row < Rows - 1, place.Cell + Columns);

                void Try(bool isInside, int next)
                {
                    for (var step = place.Step - WalkSteps; isInside && step <= place.Step + WalkSteps; step++)
                    {
                        if (CanStand(next, step) && !Has(visited, next, step))
                        {
                            Visit(next, step);
                        }
                    }
                }
            }
            return cells;

            void Visit(int cell, int step)
            {
                visited[cell * _words + step / BitsOfWord] |= 1UL << (step % BitsOfWord);
                cells.Add((cell, (short)step));
                waiting.Enqueue((cell, (short)step));
            }
        }
    }
}
