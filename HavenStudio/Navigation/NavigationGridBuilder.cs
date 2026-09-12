using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HavenStudio.Navigation;

/// <summary>Tuning for the collision grid. Defaults mirror the proven N004A Gekko build.</summary>
public sealed record NavBuildOptions
{
    /// <summary>Grid cell edge in game units (1000 per metre).</summary>
    public int Step { get; init; } = 250;
    /// <summary>Static clearance radius eroded from hazards and boundaries.</summary>
    public float ClearanceRadius { get; init; } = 2000;
    /// <summary>Grid cells between candidate nodes on each axis.</summary>
    public int NodeStride { get; init; } = 4;
    /// <summary>Maximum cell distance for a direct link; longer hops would let the
    /// adjacent-node shortcut cut across the clearance margin.</summary>
    public float MaxLinkCells { get; init; } = 8.01f;
    public int MaxLinks { get; init; } = 12;
    public float FloorYMin { get; init; } = -1000;
    public float FloorYMax { get; init; } = 1000;
    /// <summary>Minimum |normal.y| for a surface to contribute floor height.</summary>
    public float FloorNormalY { get; init; } = 0.8f;
    /// <summary>Obstacle band: triangles entirely outside this Y range are ignored.</summary>
    public float ObstacleYMin { get; init; } = -700;
    public float ObstacleYMax { get; init; } = 7000;
    /// <summary>A triangle top above floor + this is walk-blocking.</summary>
    public float FloorStepLimit { get; init; } = 300;
    /// <summary>A triangle bottom below floor + this is walk-blocking.</summary>
    public float FloorStepCeiling { get; init; } = 6000;
    /// <summary>Axis neighbours with floor deltas above this are rejected.</summary>
    public float MaxFloorDelta { get; init; } = 300;
    /// <summary>Grid cell (z, x) that must have clearance; defaults to the largest component.</summary>
    public (int Z, int X)? SeedCell { get; init; } = null;
    public int MinNodes { get; init; } = 2;
    public int MaxNodes { get; init; } = 256;
}

/// <summary>A navigation node at floor height plus the node lift.</summary>
public readonly record struct NavNode(float X, float Y, float Z, float FloorY);

/// <summary>An undirected link; A is always the lower node index.</summary>
public readonly record struct NavEdge(int A, int B, int Distance);

/// <summary>
/// A connected navigation graph: node positions, direct links, and exact all-pairs
/// shortest costs in (a &lt; b) pair order. Costs are game units (1000 per metre).
/// </summary>
public sealed class NavGraph
{
    internal NavGraph(NavNode[] nodes, NavEdge[] edges, long[] pairCosts, NavEdge[] linkCandidates)
    {
        Nodes = nodes;
        Edges = edges;
        PairCosts = pairCosts;
        LinkCandidates = linkCandidates;
    }

    public NavNode[] Nodes { get; }
    public NavEdge[] Edges { get; }
    public long[] PairCosts { get; }

    /// <summary>
    /// All visible node pairs before the per-node link cap; the NV2 route table
    /// is built from this denser relation while ZON keeps only <see cref="Edges"/>.
    /// </summary>
    public NavEdge[] LinkCandidates { get; }

    public int[] NodeDegrees =>
        Edges.GroupBy(e => e.A).Concat(Edges.GroupBy(e => e.B)).Select(g => g.Count()).ToArray();

    public long MinPairCost => PairCosts.Length == 0 ? 0 : PairCosts.Min();
    public long MaxPairCost => PairCosts.Length == 0 ? 0 : PairCosts.Max();

    public int LinkCountForNode(int node)
    {
        int count = 0;
        foreach (var edge in Edges) count += edge.A == node || edge.B == node ? 1 : 0;
        return count;
    }
}

/// <summary>
/// Collision-checked navigation grid, a direct port of the proven N004A ground
/// generator: 0.25 m sampling grid, floor height field, obstacle band, clearance
/// erosion, component selection, visible-node linking and shortest-path costs.
/// </summary>
public static class NavigationGridBuilder
{
    private static readonly (int Dz, int Dx)[] NeighborUp = [(1, 0), (0, 1)];
    private static readonly (int Dz, int Dx)[] BFSNeighbors = [(0, 1), (0, -1), (1, 0), (-1, 0)];

    public static NavGraph Build(NavTriangle[] triangles, NavBuildOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(triangles);
        if (triangles.Length == 0)
        {
            throw new InvalidDataException("The GEOM contains no decodable collision triangles.");
        }

        NavBuildOptions opts = options ?? new NavBuildOptions();
        if (opts.Step <= 0 || opts.NodeStride < 1 || opts.MaxLinks < 1 ||
            opts.MinNodes < 2 || opts.MaxNodes <= opts.MinNodes)
        {
            throw new ArgumentException("Invalid navigation build options.", nameof(options));
        }

        // Grid extent: triangle bounding box snapped to the grid, plus one margin cell.
        double minX = double.MaxValue, maxX = double.MinValue;
        double minZ = double.MaxValue, maxZ = double.MinValue;
        foreach (var tri in triangles)
        {
            minX = Math.Min(minX, Math.Min(tri.X0, Math.Min(tri.X1, tri.X2)));
            maxX = Math.Max(maxX, Math.Max(tri.X0, Math.Max(tri.X1, tri.X2)));
            minZ = Math.Min(minZ, Math.Min(tri.Z0, Math.Min(tri.Z1, tri.Z2)));
            maxZ = Math.Max(maxZ, Math.Max(tri.Z0, Math.Max(tri.Z1, tri.Z2)));
        }

        int xMin = (int)Math.Floor(minX / opts.Step) - 1;
        int xMax = (int)Math.Ceiling(maxX / opts.Step) + 1;
        int zMin = (int)Math.Floor(minZ / opts.Step) - 1;
        int zMax = (int)Math.Ceiling(maxZ / opts.Step) + 1;
        int cols = checked(xMax - xMin + 1);
        int rows = checked(zMax - zMin + 1);
        double X0 = xMin * (double)opts.Step;
        double Z0 = zMin * (double)opts.Step;

        var floor = new float[rows * cols];
        Array.Fill(floor, float.NaN);
        var obstacle = new bool[rows * cols];

        // Floor height: the dominant floor level per cell. Stacked floor slabs
        // (several flagged levels covering the same cells) would make a lowest-|y|
        // map jagged, so each cell keeps the level with the most samples and ties
        // resolve to the level nearest y=0. Levels are quantized to 100-unit
        // buckets so a gentle slope does not split a single slab.
        const int FloorBucketUnits = 100;
        var levelBucket = new short[rows * cols];
        var levelCount = new short[rows * cols];
        var multiLevel = new Dictionary<int, Dictionary<short, int>>();
        foreach (var tri in triangles)
        {
            if (!tri.IsFloor) continue;
            double yMin = MinY(tri), yMax = MaxY(tri);
            if (yMin > opts.FloorYMax || yMax < opts.FloorYMin) continue;
            var samples = Sample(tri, X0, Z0, opts.Step, rows, cols);
            if (samples.Count == 0) continue;
            bool degenerate = double.IsNaN(samples[0].Y);
            if (degenerate) continue;
            (double Nx, double Ny, double Nz) = Normal(tri);
            double norm = Math.Sqrt(Nx * Nx + Ny * Ny + Nz * Nz);
            if (norm == 0 || Math.Abs(Ny) / norm < opts.FloorNormalY) continue;
            foreach (var cell in samples)
            {
                double yy = cell.Y;
                if (yy < opts.FloorYMin || yy > opts.FloorYMax) continue;
                int index = cell.Z * cols + cell.X;
                short bucket = checked((short)Math.Round(yy / FloorBucketUnits, MidpointRounding.AwayFromZero));
                float current = floor[index];
                if (float.IsNaN(current))
                {
                    floor[index] = (float)yy;
                    levelBucket[index] = bucket;
                    levelCount[index] = 1;
                    continue;
                }
                if (levelBucket[index] == bucket)
                {
                    if (levelCount[index] < short.MaxValue) levelCount[index]++;
                    continue;
                }
                if (!multiLevel.TryGetValue(index, out var byBucket))
                {
                    byBucket = new Dictionary<short, int> { [levelBucket[index]] = levelCount[index] };
                    multiLevel[index] = byBucket;
                }
                byBucket[bucket] = byBucket.GetValueOrDefault(bucket) + 1;
            }
        }

        for (int i = 0; i < floor.Length; i++)
        {
            if (float.IsNaN(floor[i]) || !multiLevel.TryGetValue(i, out var counts)) continue;
            short best = levelBucket[i];
            int bestCount = counts.GetValueOrDefault(best);
            foreach (var (bucket, count) in counts)
            {
                int tie = count.CompareTo(bestCount);
                if (tie > 0 || (tie == 0 && Math.Abs(bucket) < Math.Abs(best)))
                {
                    best = bucket;
                    bestCount = count;
                }
            }
            floor[i] = best * FloorBucketUnits;
        }

        // Obstacle band: any collision geometry rising above the local floor walk band.
        foreach (var tri in triangles)
        {
            double yMin = MinY(tri), yMax = MaxY(tri);
            if (yMax < opts.ObstacleYMin || yMin > opts.ObstacleYMax) continue;
            var samples = Sample(tri, X0, Z0, opts.Step, rows, cols);
            if (samples.Count == 0) continue;
            bool degenerate = double.IsNaN(samples[0].Y);
            foreach (var cell in samples)
            {
                double f = floor[cell.Z * cols + cell.X];
                bool bad = degenerate
                    ? yMax > f + opts.FloorStepLimit && yMin < f + opts.FloorStepCeiling
                    : cell.Y > f + opts.FloorStepLimit && cell.Y < f + opts.FloorStepCeiling;
                if (bad) obstacle[cell.Z * cols + cell.X] = true;
            }
        }

        var walkable = new bool[rows * cols];
        for (int i = 0; i < walkable.Length; i++)
        {
            walkable[i] = !float.IsNaN(floor[i]) && !obstacle[i];
        }

        // Reject abrupt floor changes; the shifted neighbour is the one already written.
        foreach ((int dz, int dx) in NeighborUp)
        {
            for (int z = 0; z < rows; z++)
            {
                for (int x = 0; x < cols; x++)
                {
                    int nz = z - dz, nx = x - dx;
                    if (nz < 0 || nx < 0) continue;
                    int index = z * cols + x;
                    double a = floor[index], b = floor[nz * cols + nx];
                    if (double.IsFinite(a) && double.IsFinite(b) && Math.Abs(a - b) > opts.MaxFloorDelta)
                    {
                        obstacle[index] = true;
                    }
                }
            }
        }

        for (int i = 0; i < walkable.Length; i++)
        {
            walkable[i] &= !obstacle[i];
        }

        // Erode: a cell is safe only if its whole clearance window is walkable.
        var window = new List<(int Dz, int Dx)>();
        for (int dz = -9; dz <= 9; dz++)
        {
            for (int dx = -9; dx <= 9; dx++)
            {
                if (Math.Sqrt(dx * dx + (double)dz * dz) * opts.Step <= opts.ClearanceRadius + opts.Step * 0.71)
                {
                    window.Add((dz, dx));
                }
            }
        }

        var safe = new bool[rows * cols];
        for (int z = 0; z < rows; z++)
        {
            for (int x = 0; x < cols; x++)
            {
                bool ok = true;
                foreach ((int dz, int dx) in window)
                {
                    int nz = z + dz, nx = x + dx;
                    if (nz < 0 || nz >= rows || nx < 0 || nx >= cols || !walkable[nz * cols + nx])
                    {
                        ok = false;
                        break;
                    }
                }
                safe[z * cols + x] = ok;
            }
        }

        int walkableCount = walkable.Count(v => v);
        int safeCount = safe.Count(v => v);

        // 4-connected components.
        var labels = new int[rows * cols];
        var componentSizes = new List<int>();
        for (int start = 0; start < labels.Length; start++)
        {
            if (!safe[start] || labels[start] != 0) continue;
            int label = componentSizes.Count + 1;
            labels[start] = label;
            var componentQueue = new Queue<int>();
            componentQueue.Enqueue(start);
            int size = 0;
            while (componentQueue.Count > 0)
            {
                int current = componentQueue.Dequeue();
                size++;
                int cz = current / cols, cx = current % cols;
                foreach ((int dz, int dx) in BFSNeighbors)
                {
                    int nz = cz + dz, nx = cx + dx;
                    if (nz < 0 || nz >= rows || nx < 0 || nx >= cols) continue;
                    int neighbor = nz * cols + nx;
                    if (safe[neighbor] && labels[neighbor] == 0)
                    {
                        labels[neighbor] = label;
                        componentQueue.Enqueue(neighbor);
                    }
                }
            }
            componentSizes.Add(size);
        }

        if (componentSizes.Count == 0)
        {
            throw new InvalidDataException(
                $"No walkable clearance cells survived erosion ({walkableCount} walkable of {rows * cols} cells); " +
                "lower the clearance radius, widen the floor band, or check the collision flags.");
        }

        int mainLabel;
        (double SeedZ, double SeedX) seed;
        if (opts.SeedCell is { } wanted)
        {
            if (wanted.Z < 0 || wanted.Z >= rows || wanted.X < 0 || wanted.X >= cols ||
                !safe[wanted.Z * cols + wanted.X])
            {
                throw new InvalidDataException(
                    $"Seed cell ({wanted.Z}, {wanted.X}) has no walkable clearance.");
            }

            mainLabel = labels[wanted.Z * cols + wanted.X];
            seed = (wanted.Z, wanted.X);
        }
        else
        {
            mainLabel = 1;
            for (int c = 2; c <= componentSizes.Count; c++)
            {
                if (componentSizes[c - 1] > componentSizes[mainLabel - 1]) mainLabel = c;
            }

            // Centroid of the chosen component as the implicit seed point.
            double sumZ = 0, sumX = 0;
            for (int i = 0; i < labels.Length; i++)
            {
                if (labels[i] == mainLabel) { sumZ += i / cols; sumX += i % cols; }
            }

            seed = (sumZ / componentSizes[mainLabel - 1], sumX / componentSizes[mainLabel - 1]);
        }

        var componentSafe = new bool[rows * cols];
        for (int i = 0; i < labels.Length; i++)
        {
            componentSafe[i] = labels[i] == mainLabel;
        }

        // Candidate nodes on the strided grid.
        var cells = new List<(int Z, int X)>();
        for (int z = 0; z < rows; z++)
        {
            if (z % opts.NodeStride != 0) continue;
            for (int x = 0; x < cols; x++)
            {
                if (x % opts.NodeStride != 0) continue;
                if (componentSafe[z * cols + x]) cells.Add((z, x));
            }
        }

        // The link range must always reach at least one node pitch, otherwise a
        // coarse stride leaves every node stranded beyond reach of its neighbours.
        double maxLinkCells = Math.Max(opts.MaxLinkCells, (double)opts.NodeStride + 0.01);
        var linkCandidates = new List<NavEdge>();
        for (int i = 0; i < cells.Count; i++)
        {
            for (int j = 0; j < i; j++)
            {
                double dCells = Math.Sqrt(
                    (cells[i].Z - cells[j].Z) * (cells[i].Z - cells[j].Z) +
                    (cells[i].X - cells[j].X) * (cells[i].X - cells[j].X));
                if (dCells > maxLinkCells) continue;
                if (!IsVisible(cells[j].Z, cells[j].X, cells[i].Z, cells[i].X, componentSafe, rows, cols)) continue;
                double dx = (cells[i].X - cells[j].X) * opts.Step;
                double dy = floor[cells[i].Z * cols + cells[i].X] - floor[cells[j].Z * cols + cells[j].X];
                double dz = (cells[i].Z - cells[j].Z) * opts.Step;
                int distance = (int)Math.Round(Math.Sqrt(dx * dx + dy * dy + dz * dz), MidpointRounding.ToEven);
                if (distance <= 0) continue;
                linkCandidates.Add(new NavEdge(j, i, distance));
            }
        }

        if (linkCandidates.Count == 0)
        {
            throw new InvalidDataException(
                "No two clearance cells are mutually visible; the map has no usable path. " +
                "If the floor Y band spans multiple storeys, narrow it or reference an existing ZON.");
        }

        // Enforce the per-node link cap, keeping the nearest links by distance.
        var kept = new HashSet<NavEdge>();
        for (int i = 0; i < cells.Count; i++)
        {
            var incident = linkCandidates
                .Where(e => e.A == i || e.B == i)
                .OrderBy(e => e.Distance)
                .ThenBy(e => e.A == i ? e.B : e.A)
                .Take(opts.MaxLinks)
                .ToList();
            foreach (var edge in incident) kept.Add(edge);
        }

        var edges = kept.OrderBy(e => e.A).ThenBy(e => e.B).ToList();

        // Keep only the connected component containing the nearest node to the seed.
        int seedNode = 0;
        double bestSeed = double.MaxValue;
        for (int i = 0; i < cells.Count; i++)
        {
            double dzs = cells[i].Z - seed.SeedZ, dxs = cells[i].X - seed.SeedX;
            double d = Math.Sqrt(dzs * dzs + dxs * dxs);
            if (d < bestSeed) { bestSeed = d; seedNode = i; }
        }

        var adjacency = new List<int>[cells.Count];
        for (int i = 0; i < cells.Count; i++) adjacency[i] = [];
        foreach (var edge in edges)
        {
            adjacency[edge.A].Add(edge.B);
            adjacency[edge.B].Add(edge.A);
        }

        var connected = new bool[cells.Count];
        var queue = new Queue<int>();
        connected[seedNode] = true;
        queue.Enqueue(seedNode);
        while (queue.Count > 0)
        {
            int current = queue.Dequeue();
            foreach (int next in adjacency[current])
            {
                if (!connected[next])
                {
                    connected[next] = true;
                    queue.Enqueue(next);
                }
            }
        }

        var keptCells = cells.Where((c, i) => connected[i]).ToList();
        int pruned = cells.Count - keptCells.Count;
        var cellIndex = new int[rows * cols];
        Array.Fill(cellIndex, -1);
        for (int i = 0; i < cells.Count; i++) cellIndex[cells[i].Z * cols + cells[i].X] = i;
        if (keptCells.Count <= 1)
        {
            throw new InvalidDataException(
                "The connected clearance region yields fewer than two navigation nodes; enlarge the walkable area or lower the clearance radius.");
        }

        var remap = new int[cells.Count];
        for (int i = 0; i < cells.Count; i++) remap[i] = -1;
        for (int i = 0; i < keptCells.Count; i++)
        {
            remap[cellIndex[keptCells[i].Z * cols + keptCells[i].X]] = i;
        }

        var finalEdges = new List<NavEdge>();
        foreach (var edge in edges)
        {
            if (remap[edge.A] < 0 || remap[edge.B] < 0) continue;
            finalEdges.Add(new NavEdge(Math.Min(remap[edge.A], remap[edge.B]), Math.Max(remap[edge.A], remap[edge.B]), edge.Distance));
        }

        finalEdges.Sort((a, b) => a.A != b.A ? a.A - b.A : a.B - b.B);

        var candidateEdges = new List<NavEdge>();
        foreach (var edge in linkCandidates)
        {
            int a = remap[edge.A], b = remap[edge.B];
            if (a < 0 || b < 0) continue;
            candidateEdges.Add(new NavEdge(Math.Min(a, b), Math.Max(a, b), edge.Distance));
        }

        candidateEdges.Sort((a, b) => a.A != b.A ? a.A - b.A : a.B - b.B);

        var nodes = new NavNode[keptCells.Count];
        for (int i = 0; i < keptCells.Count; i++)
        {
            double x = X0 + keptCells[i].X * opts.Step;
            double z = Z0 + keptCells[i].Z * opts.Step;
            float floorY = floor[keptCells[i].Z * cols + keptCells[i].X];
            nodes[i] = new NavNode((float)x, (float)(floorY + 500), (float)z, floorY);
        }

        if (nodes.Length > opts.MaxNodes)
        {
            throw new NavNodeLimitExceededException(
                $"The connected clearance region yields {nodes.Length} nodes, more than the {opts.MaxNodes}-node ZON limit; increase the node stride.",
                nodes.Length,
                opts.NodeStride);
        }
        // All-pairs shortest paths (long accumulators) plus the runtime hop check.
        const long unreachable = long.MaxValue / 4;
        var distances = new long[nodes.Length, nodes.Length];
        var graphAdj = new List<(int Other, int Distance)>[nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            graphAdj[i] = finalEdges
                .Where(e => e.A == i || e.B == i)
                .Select(e => (e.A == i ? e.B : e.A, e.Distance))
                .ToList();
        }

        for (int source = 0; source < nodes.Length; source++)
        {
            for (int i = 0; i < nodes.Length; i++) distances[source, i] = source == i ? 0 : unreachable;
            var pending = new PriorityQueue<int, long>();
            pending.Enqueue(source, 0);
            while (pending.TryDequeue(out int current, out long score))
            {
                if (score != distances[source, current]) continue;
                foreach (var (other, distance) in graphAdj[current])
                {
                    long candidate = checked(score + distance);
                    if (candidate < distances[source, other])
                    {
                        distances[source, other] = candidate;
                        pending.Enqueue(other, candidate);
                    }
                }
            }
        }

        for (int i = 0; i < nodes.Length; i++)
        {
            for (int j = 0; j < nodes.Length; j++)
            {
                if (distances[i, j] == unreachable)
                {
                    throw new InvalidDataException($"Navigation graph is disconnected: node {i} cannot reach node {j}.");
                }
            }
        }

        for (int i = 0; i < nodes.Length; i++)
        {
            for (int j = 0; j < nodes.Length; j++)
            {
                if (i == j) continue;
                long best = unreachable;
                int bestNext = -1;
                foreach (var (other, distance) in graphAdj[i])
                {
                    long score = checked(distance + distances[other, j]);
                    if (score < best) { best = score; bestNext = other; }
                }
                // Mirrors the game adjacent-node shortcut: the first hop must strictly progress.
                if (distances[bestNext, j] >= distances[i, j])
                {
                    throw new InvalidDataException(
                        $"Stored cost check failed for node {i} → {j}: no adjacent node progresses ({distances[bestNext, j]} ≥ {distances[i, j]}).");
                }
            }
        }

        var pairCosts = new long[nodes.Length * (nodes.Length - 1) / 2];
        int pair = 0;
        for (int a = 0; a < nodes.Length; a++)
        {
            for (int b = a + 1; b < nodes.Length; b++)
            {
                pairCosts[pair++] = distances[a, b];
            }
        }

        return new NavGraph(nodes, finalEdges.ToArray(), pairCosts, candidateEdges.ToArray());
    }

    private readonly record struct SampleCell(int Z, int X, double Y);

    /// <summary>
    /// Cell-interior test for one triangle. Y is NaN for degenerate (edge-like)
    /// triangles, where the membership is an edge-distance test instead.
    /// </summary>
    private static List<SampleCell> Sample(
        NavTriangle tri, double X0, double Z0, int step, int rows, int cols)
    {
        double minX = Math.Min(tri.X0, Math.Min(tri.X1, tri.X2));
        double maxX = Math.Max(tri.X0, Math.Max(tri.X1, tri.X2));
        double minZ = Math.Min(tri.Z0, Math.Min(tri.Z1, tri.Z2));
        double maxZ = Math.Max(tri.Z0, Math.Max(tri.Z1, tri.Z2));

        int ix0 = Math.Max(0, (int)Math.Floor((minX - X0) / step));
        int ix1 = Math.Min(cols - 1, (int)Math.Ceiling((maxX - X0) / step));
        int iz0 = Math.Max(0, (int)Math.Floor((minZ - Z0) / step));
        int iz1 = Math.Min(rows - 1, (int)Math.Ceiling((maxZ - Z0) / step));
        if (ix0 > ix1 || iz0 > iz1) return [];

        double ax = tri.X1 - tri.X0, az = tri.Z1 - tri.Z0;
        double bx = tri.X2 - tri.X0, bz = tri.Z2 - tri.Z0;
        double det = ax * bz - az * bx;
        bool degenerate = Math.Abs(det) < 1;
        double threshold = Math.Pow(step * 0.75, 2);

        var result = new List<SampleCell>();
        for (int iz = iz0; iz <= iz1; iz++)
        {
            double zz = Z0 + iz * step;
            for (int ix = ix0; ix <= ix1; ix++)
            {
                double xx = X0 + ix * step;
                bool inside;
                double y = double.NaN;
                if (degenerate)
                {
                    double d2 = double.MaxValue;
                    foreach (var (px, pz, qx, qz) in new[]
                    {
                        ((double)tri.X0, (double)tri.Z0, (double)tri.X1, (double)tri.Z1),
                        ((double)tri.X1, (double)tri.Z1, (double)tri.X2, (double)tri.Z2),
                        ((double)tri.X2, (double)tri.Z2, (double)tri.X0, (double)tri.Z0)
                    })
                    {
                        double dx = qx - px, dz = qz - pz;
                        double length = Math.Max(dx * dx + dz * dz, 1);
                        double t = Math.Clamp(((xx - px) * dx + (zz - pz) * dz) / length, 0, 1);
                        double ex = xx - px - t * dx, ez = zz - pz - t * dz;
                        d2 = Math.Min(d2, ex * ex + ez * ez);
                    }

                    inside = d2 <= threshold;
                }
                else
                {
                    double u = ((xx - tri.X0) * bz - (zz - tri.Z0) * bx) / det;
                    double w = (ax * (zz - tri.Z0) - az * (xx - tri.X0)) / det;
                    inside = u >= -0.001 && w >= -0.001 && u + w <= 1.001;
                    if (inside) y = tri.Y0 + u * (tri.Y1 - tri.Y0) + w * (tri.Y2 - tri.Y0);
                }

                if (inside) result.Add(new SampleCell(iz, ix, y));
            }
        }

        return result;
    }

    /// <summary>
    /// Supercover segment test: a link is visible while every cell the segment
    /// touches (both sides on grid boundaries) is safe.
    /// </summary>
    private static bool IsVisible(
        int za, int xa, int zb, int xb, bool[] safe, int rows, int cols)
    {
        double dzs = zb - za, dxs = xb - xa;
        int samples = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dzs * dzs + dxs * dxs) * 4)) + 1;
        for (int k = 0; k < samples; k++)
        {
            double t = (double)k / (samples - 1);
            double z = za + (zb - za) * t;
            double x = xa + (xb - xa) * t;
            int zz0 = (int)Math.Floor(z), zz1 = (int)Math.Ceiling(z);
            int xx0 = (int)Math.Floor(x), xx1 = (int)Math.Ceiling(x);
            for (int zz = zz0; zz <= zz1; zz++)
            {
                for (int xx = xx0; xx <= xx1; xx++)
                {
                    if (zz < 0 || zz >= rows || xx < 0 || xx >= cols || !safe[zz * cols + xx])
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static double MinY(NavTriangle tri) => Math.Min(tri.Y0, Math.Min(tri.Y1, tri.Y2));
    private static double MaxY(NavTriangle tri) => Math.Max(tri.Y0, Math.Max(tri.Y1, tri.Y2));
    private static (double Nx, double Ny, double Nz) Normal(NavTriangle tri)
    {
        double ux = tri.X1 - tri.X0, uy = tri.Y1 - tri.Y0, uz = tri.Z1 - tri.Z0;
        double vx = tri.X2 - tri.X0, vy = tri.Y2 - tri.Y0, vz = tri.Z2 - tri.Z0;
        return (uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx);
    }
}

/// <summary>
/// The connected clearance region outgrew the node cap at the requested stride.
/// Carries the failing stride so callers can coarsen the grid and retry.
/// </summary>
public sealed class NavNodeLimitExceededException : Exception
{
    public NavNodeLimitExceededException(string message, int nodeCount, int nodeStride)
        : base(message)
    {
        NodeCount = nodeCount;
        NodeStride = nodeStride;
    }

    public int NodeCount { get; }
    public int NodeStride { get; }
}
