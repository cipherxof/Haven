using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia3DControl.Core.Models;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>Which nodes and links of a graph the camera can see.</summary>
public sealed record NavigationSight(IReadOnlyList<bool> Nodes, IReadOnlyList<bool> Links)
{
    /// <summary>Nodes lie on the floor, so a point a little higher is looked for.</summary>
    private static readonly Vector3 AboveFloor = new(0, 300, 0);

    /// <summary>Slow for a whole stage, so call it in the background.</summary>
    public static NavigationSight Find(NavigationGraph graph, SightBlockers blockers, Vector3 eye)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(blockers);
        var points = graph.Nodes.Select(node => node.Position)
            .Concat(graph.Links.Select(link => (graph.Nodes[link.From].Position + graph.Nodes[link.To].Position) / 2))
            .Select(point => point + AboveFloor)
            .ToArray();
        var isVisible = blockers.FindVisible(eye, points);
        return new NavigationSight(
            isVisible[..graph.Nodes.Count],
            graph.Links
                .Select((link, i) => isVisible[graph.Nodes.Count + i] && (isVisible[link.From] || isVisible[link.To]))
                .ToArray());
    }
}

/// <summary>
/// The solid models of a scene, to test what they hide. This follows rays on the processor, because OpenGL ES can't
/// read the depth buffer back.
/// </summary>
public sealed class SightBlockers
{
    /// <summary>A point this close to a surface still counts as visible.</summary>
    private const float Tolerance = 250;

    private readonly IReadOnlyList<Blocker> _blockers;

    private SightBlockers(IReadOnlyList<Blocker> blockers)
    {
        _blockers = blockers;
    }

    public static SightBlockers None { get; } = new([]);

    /// <summary>
    /// Collects the models that are solid and shown. Returns <paramref name="previous"/> if nothing changed since then.
    /// </summary>
    public static SightBlockers Collect(IEnumerable<Model3D> models, SightBlockers previous)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(previous);
        var known = previous._blockers.ToDictionary(blocker => blocker.Model);
        // Glass, decals and textures with holes, such as fences, can be looked through.
        var blockers = models
            .Where(model => model is { Visible: true, IsDecoration: false, BlendEnabled: false, Alpha: >= 0.99f, AlphaTestRef: 0 })
            .Select(model => known.TryGetValue(model, out var blocker) && blocker.IsCurrent
                ? blocker
                : new Blocker(model, model.Positions, model.Indices, model.GetModelMatrix()))
            .ToArray();
        return blockers.SequenceEqual(previous._blockers) ? previous : new SightBlockers(blockers);
    }

    public bool[] FindVisible(Vector3 eye, IReadOnlyList<Vector3> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var isVisible = new bool[points.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.ForEach(_blockers, options, blocker => blocker.Prepare());
        Parallel.For(0, points.Count, options, i =>
        {
            var line = points[i] - eye;
            var distance = line.Length;
            isVisible[i] = distance <= Tolerance || !IsBlocked(eye, line / distance, distance - Tolerance);
        });
        return isVisible;
    }

    private bool IsBlocked(Vector3 eye, Vector3 direction, float distance)
    {
        foreach (var blocker in _blockers)
        {
            if (blocker.Blocks(eye, direction, distance))
            {
                return true;
            }
        }
        return false;
    }

    private sealed class Blocker(Model3D model, float[] positions, uint[] indices, Matrix4 matrix)
    {
        private Vector3[]? _corners;
        private Vector3 _min;
        private Vector3 _max;

        public Model3D Model => model;

        public bool IsCurrent => ReferenceEquals(model.Positions, positions) &&
            ReferenceEquals(model.Indices, indices) && model.GetModelMatrix() == matrix;

        /// <summary>Moves the triangles to where they are in the scene, once.</summary>
        public void Prepare()
        {
            if (_corners != null)
            {
                return;
            }
            var corners = new List<Vector3>(indices.Length);
            var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            for (var i = 0; i + 2 < indices.Length; i += 3)
            {
                if (Math.Max(indices[i], Math.Max(indices[i + 1], indices[i + 2])) * 3L + 2 >= positions.Length)
                {
                    continue;
                }
                for (var corner = 0; corner < 3; corner++)
                {
                    var at = indices[i + corner] * 3;
                    var point = Vector3.TransformPosition(
                        new Vector3(positions[at], positions[at + 1], positions[at + 2]), matrix);
                    corners.Add(point);
                    min = Vector3.ComponentMin(min, point);
                    max = Vector3.ComponentMax(max, point);
                }
            }
            (_min, _max) = (min, max);
            _corners = [.. corners];
        }

        public bool Blocks(Vector3 eye, Vector3 direction, float distance)
        {
            if (_corners is not { Length: > 0 } corners ||
                !SelectionRaycaster.RayIntersectsAabb(eye, direction, _min, _max, out var entry) || entry > distance)
            {
                return false;
            }
            for (var i = 0; i < corners.Length; i += 3)
            {
                if (SelectionRaycaster.RayIntersectsTriangle(
                        eye, direction, corners[i], corners[i + 1], corners[i + 2], out var hit) && hit < distance)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
