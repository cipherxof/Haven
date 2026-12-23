using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Geo;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>The ground of a stage with its materials, to find where plants can grow.</summary>
public sealed class GrassGround
{
    private const float CellSize = 2000;

    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, uint Material);

    private readonly Dictionary<(int X, int Z), List<Triangle>> _cells = [];

    /// <param name="materials">Only ground of these materials is needed. 0 stands for all.</param>
    public GrassGround(GeomFile geometry, IReadOnlySet<uint> materials)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(materials);
        foreach (var (group, blocks) in geometry.GeomGroupBlocks)
        {
            foreach (var block in blocks)
            {
                var lists = geometry.BlockMaterialData.GetValueOrDefault(block) ??
                    geometry.GroupMaterialData.GetValueOrDefault(group);
                if (!geometry.BlockFaceData.TryGetValue(block, out var faces) ||
                    !geometry.BlockVertexData.TryGetValue(block, out var vertices) ||
                    lists?.Materials.Any(materials.Contains) != true && !materials.Contains(0) ||
                    !GeomMeshDecoder.TryDecodeBlock(vertices, faces, out var mesh))
                {
                    continue;
                }
                for (var triangle = 0; triangle < mesh.TriangleCount; triangle++)
                {
                    var face = faces[mesh.PrimitiveIndices[triangle]];
                    var place = GeoSurface.Unpack(face.Poly![mesh.PolygonIndices[triangle]].Attribute).Material;
                    var material = lists != null && place < lists.Materials.Count ? lists.Materials[place] : 0;
                    if ((face.Attribute & GeoCollisionAttributes.Player) != 0 &&
                        (materials.Contains(material) || materials.Contains(0)))
                    {
                        Add(new Triangle(Corner(0), Corner(1), Corner(2), material));
                    }

                    Vector3 Corner(int corner)
                    {
                        var vertex = (int)mesh.Indices[triangle * 3 + corner] * 3;
                        return new Vector3(mesh.Positions[vertex], mesh.Positions[vertex + 1], mesh.Positions[vertex + 2]);
                    }
                }
            }
        }
    }

    /// <summary>The highest ground at a place between two heights, or null when nothing grows there.</summary>
    /// <param name="material">The material that it has to have, or 0 for any.</param>
    public float? FindHeight(float x, float z, float lowest, float highest, uint material)
    {
        float? found = null;
        foreach (var triangle in _cells.GetValueOrDefault((CellOf(x), CellOf(z))) ?? [])
        {
            if ((material == 0 || triangle.Material == material) && HeightAt(triangle, x, z) is { } height &&
                height >= lowest && height <= highest && !(found >= height))
            {
                found = height;
            }
        }
        return found;
    }

    private void Add(Triangle triangle)
    {
        var min = Vector3.ComponentMin(triangle.A, Vector3.ComponentMin(triangle.B, triangle.C));
        var max = Vector3.ComponentMax(triangle.A, Vector3.ComponentMax(triangle.B, triangle.C));
        for (var x = CellOf(min.X); x <= CellOf(max.X); x++)
        {
            for (var z = CellOf(min.Z); z <= CellOf(max.Z); z++)
            {
                if (!_cells.TryGetValue((x, z), out var cell))
                {
                    _cells[(x, z)] = cell = [];
                }
                cell.Add(triangle);
            }
        }
    }

    private static int CellOf(float value) => (int)MathF.Floor(value / CellSize);

    private static float? HeightAt(Triangle triangle, float x, float z)
    {
        var (a, b, c) = (triangle.A, triangle.B, triangle.C);
        var area = (b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z);
        if (area == 0)
        {
            return null;
        }
        var second = ((x - a.X) * (c.Z - a.Z) - (c.X - a.X) * (z - a.Z)) / area;
        var third = ((b.X - a.X) * (z - a.Z) - (x - a.X) * (b.Z - a.Z)) / area;
        return second < 0 || third < 0 || second + third > 1
            ? null
            : a.Y + second * (b.Y - a.Y) + third * (c.Y - a.Y);
    }
}
