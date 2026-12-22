using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;

namespace HavenStudio.Navigation;

/// <summary>The result of one navigation generation pass: the graph, the effective
/// build options, and both serialized files.</summary>
public readonly record struct NavigationOutput(NavGraph Graph, NavBuildOptions Options, byte[] Zon, byte[] Nv2);

/// <summary>
/// End-to-end enemy navigation generation from a parsed GEOM: extracts the flagged
/// collision triangles, builds the clearance-checked grid graph, then writes the
/// ZON movement graph and NV2 spatial container that the stage expects.
/// </summary>
public static class NavigationGenerator
{
    private const int MaxNodeStride = 512;

    /// <summary>
    /// Runs the full generation pass. Passing <paramref name="buildOptions"/> as null
    /// derives stage-appropriate Y bands from the geometry, so any .geom works
    /// without hand-tuned heights; explicit options override that derivation.
    /// </summary>
    public static NavigationOutput Generate(
        GeomFile geometry,
        NavBuildOptions? buildOptions = null,
        ZonGenerateOptions? zonOptions = null,
        Nv2GenerateOptions? nv2Options = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        var triangles = NavigationSource.Extract(geometry);
        var (graph, options) = BuildWithAutoStride(triangles, buildOptions ?? DeriveBuildOptions(triangles));
        return new NavigationOutput(
            graph,
            options,
            ZonGenerator.Generate(graph, zonOptions),
            Nv2Generator.Generate(graph, nv2Options));
    }

    /// <summary>
    /// Builds the grid graph at the requested node stride; stage-scale maps outgrow
    /// the 256-node cap, so the stride doubles (up to <see cref="MaxNodeStride"/>)
    /// and the build retries instead of forcing the caller to hand-tune it.
    /// </summary>
    internal static (NavGraph Graph, NavBuildOptions Options) BuildWithAutoStride(
        NavTriangle[] triangles,
        NavBuildOptions? buildOptions = null)
    {
        ArgumentNullException.ThrowIfNull(triangles);
        NavBuildOptions options = buildOptions ?? new NavBuildOptions();
        int stride = options.NodeStride;
        while (true)
        {
            try
            {
                var graph = NavigationGridBuilder.Build(triangles, options with { NodeStride = stride });
                return (graph, options with { NodeStride = stride });
            }
            catch (NavNodeLimitExceededException ex)
            {
                if (stride * 2 > MaxNodeStride)
                {
                    throw new InvalidDataException(
                        $"The navigation graph still needs {ex.NodeCount} nodes at the maximum node stride {stride}; " +
                        "narrow the floor Y band or reference an existing ZON to limit the walkable levels.");
                }
                stride *= 2;
            }
        }
    }

    /// <summary>
    /// Stage-scale defaults. Authored MGS4 collision data is not centred on Y=0
    /// (most stages sit near Y≈20000), so the floor/obstacle bands are re-based on
    /// the dominant flagged floor level instead of assuming a local origin.
    /// </summary>
    internal static NavBuildOptions DeriveBuildOptions(NavTriangle[] triangles)
    {
        if (triangles.Length == 0) return new NavBuildOptions();

        const int BucketUnits = 1000;
        double minY = double.MaxValue, maxY = double.MinValue;
        double floorMax = double.MinValue;
        var bucketCounts = new Dictionary<int, int>();
        foreach (var tri in triangles)
        {
            double yMin = Math.Min(tri.Y0, Math.Min(tri.Y1, tri.Y2));
            double yMax = Math.Max(tri.Y0, Math.Max(tri.Y1, tri.Y2));
            minY = Math.Min(minY, yMin);
            maxY = Math.Max(maxY, yMax);
            if (!tri.IsFloor) continue;
            floorMax = Math.Max(floorMax, yMax);
            int bucket = (int)Math.Floor(yMin / BucketUnits);
            bucketCounts[bucket] = bucketCounts.GetValueOrDefault(bucket) + 1;
        }

        if (bucketCounts.Count == 0)
        {
            // No floor-flagged triangles: cover the whole collision range and let
            // the per-cell dominant-floor logic decide what is walkable.
            return new NavBuildOptions
            {
                FloorYMin = (float)(minY - 1000),
                FloorYMax = (float)(maxY + 1000),
                ObstacleYMin = (float)(minY - 700),
                ObstacleYMax = (float)(maxY + 7000),
            };
        }

        int dominant = int.MinValue;
        int dominantCount = -1;
        foreach (var (bucket, count) in bucketCounts)
        {
            int tie = count.CompareTo(dominantCount);
            if (tie > 0 || (tie == 0 && Math.Abs(bucket) < Math.Abs(dominant)))
            {
                dominant = bucket;
                dominantCount = count;
            }
        }
        float baseLevel = (float)(dominant * BucketUnits);
        return new NavBuildOptions
        {
            FloorYMin = baseLevel - 2000,
            FloorYMax = Math.Max(baseLevel + 6000, (float)floorMax + 1000),
            ObstacleYMin = baseLevel - 700,
            ObstacleYMax = baseLevel + 7000,
        };
    }

    /// <summary>
    /// Derives the floor Y band from an authored ZON movement graph, so generated
    /// navigation stays on the levels the game actually uses instead of guessing
    /// from the collision geometry's height histogram (which stage-scale grounds
    /// with deep basements or high ceilings skew badly).
    /// </summary>
    public static NavBuildOptions FromReferenceZon(ZonFile reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var ys = reference.Zones.SelectMany(zone => zone.Nodes).Select(node => node.Position.Y).ToList();
        if (ys.Count == 0) return new NavBuildOptions();
        return new NavBuildOptions
        {
            FloorYMin = (float)ys.Min() - 1000,
            FloorYMax = (float)ys.Max() + 1000,
        };
    }

    /// <summary>Loads a GEOM byte array and runs the full generation pass.</summary>
    public static NavigationOutput GenerateFromBytes(
        byte[] geomBytes,
        Endianness endianness,
        NavBuildOptions? buildOptions = null,
        ZonGenerateOptions? zonOptions = null,
        Nv2GenerateOptions? nv2Options = null)
    {
        ArgumentNullException.ThrowIfNull(geomBytes);
        var geometry = new GeomFile(new MemoryStream(geomBytes, writable: false), endianness);
        try
        {
            return Generate(geometry, buildOptions, zonOptions, nv2Options);
        }
        finally
        {
            geometry.CloseStream();
        }
    }
}
