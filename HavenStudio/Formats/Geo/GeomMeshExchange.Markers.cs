using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HavenStudio.Extensions;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Geo;

/// <summary>
/// Places the markers of a GEOM (spawns, bases, pickups) where a glTF has nodes without a mesh with their names.
/// Blender exports its empties as such nodes.
/// </summary>
public static partial class GeomMeshExchange
{
    private const string MarkerPrefix = "PRP_";

    /// <summary>
    /// Markers without a node stay where they are. Several markers can have one name: they take the nodes "NAME",
    /// "NAME.001" and so on in that order.
    /// </summary>
    /// <returns>How many markers were placed, and what could not be placed.</returns>
    public static (int Placed, IReadOnlyList<string> Warnings) PlaceMarkers(
        GeomFile geometry,
        Stream gltf,
        string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(gltf);
        using var reader = new GltfReader(gltf, baseDirectory);
        var nodes = ReadMarkerNodes(reader.Root);
        var warnings = new List<string>();
        if (nodes.Count == 0)
        {
            return (0, warnings);
        }

        var markers = Flatten(geometry.GeoEffects)
            .Where(effect => GeoEffectLayout.GetPositionSlot(effect.Index) != 0)
            .GroupBy(effect => (uint)effect.Name)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var layout = geometry.GetChunkFromType(GeoChunkType.PROPS) == null
            ? null
            : GeoEffectChunkBuilder.Capture(geometry.GeomChunk6, geometry.GeoEffects, geometry.Reader.Endianness);
        var placed = 0;
        foreach (var group in nodes.GroupBy(node => node.Name, StringComparer.Ordinal))
        {
            var sources = group.OrderBy(node => node.Copy).ToArray();
            var targets = layout == null
                ? []
                : markers.GetValueOrDefault(Utils.String.HashString(group.Key), []);
            foreach (var (target, source) in targets.Zip(sources))
            {
                (target.X, target.Y, target.Z) = source.Position;
                if (GeoEffectLayout.GetRotationSlot(target.Index) != 0 || MathF.Abs(source.Yaw) > 0.001f)
                {
                    target.Index = GeoEffectLayout.WithRotationSlot(target.Index);
                    target.RotationX = target.RotationZ = 0f;
                    target.RotationY = source.Yaw;
                }
                placed++;
            }
            // Other empties are helpers of the author, for example parents of meshes.
            if (sources.Length > targets.Length && group.Key.StartsWith(MarkerPrefix, StringComparison.Ordinal))
            {
                warnings.Add(targets.Length == 0
                    ? $"The stage has no marker '{group.Key}'."
                    : $"The stage has only {targets.Length} of the marker '{group.Key}', the glTF has {sources.Length}.");
            }
        }
        if (placed != 0)
        {
            geometry.GeomChunk6 = layout!.Rebuild(geometry.GeoEffects);
        }
        return (placed, warnings);

        static IEnumerable<GeoEffect> Flatten(IEnumerable<GeoEffect> effects) =>
            effects.SelectMany(effect => Flatten(effect.Children).Prepend(effect));
    }

    private static List<MarkerNode> ReadMarkerNodes(JsonElement root)
    {
        var result = new List<MarkerNode>();
        if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
        {
            return result;
        }
        var childNodes = nodes.EnumerateArray()
            .Where(node => node.TryGetProperty("children", out _))
            .SelectMany(node => node.GetProperty("children").EnumerateArray())
            .Select(index => index.GetInt32())
            .ToHashSet();
        foreach (var index in GetSceneRoots(root, nodes, childNodes))
        {
            Visit(index, Transform4.Identity, 0);
        }
        return result;

        void Visit(int index, Transform4 parent, int depth)
        {
            if ((uint)index >= (uint)nodes.GetArrayLength() || depth > nodes.GetArrayLength())
            {
                throw new InvalidDataException("The glTF has an invalid node hierarchy.");
            }
            var node = nodes[index];
            var transform = Transform4.Multiply(parent, ReadNodeTransform(node));
            if (!node.TryGetProperty("mesh", out _) &&
                node.TryGetProperty("name", out var nameProperty) && nameProperty.GetString() is { Length: > 0 } name)
            {
                var position = transform.TransformPoint(Vector3.Zero);
                // Players look along +Z of the game, which is -Y in Blender.
                var forward = transform.TransformPoint(Vector3.UnitZ) - position;
                var (baseName, copy) = GeoSurface.SplitCopySuffix(name);
                result.Add(new MarkerNode(baseName, copy, position, MathF.Atan2(forward.X, forward.Z)));
            }
            if (node.TryGetProperty("children", out var children))
            {
                foreach (var child in children.EnumerateArray())
                {
                    Visit(child.GetInt32(), transform, depth + 1);
                }
            }
        }
    }

    private sealed record MarkerNode(string Name, int Copy, Vector3 Position, float Yaw);
}
