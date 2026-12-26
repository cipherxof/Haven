using System;
using System.Collections.Generic;
using HavenStudio.Formats.Geo;

namespace HavenStudio.Navigation;

/// <summary>
/// A decoded collision triangle with the attribute of its part.
/// 0x10 (player) / 0x20 (enemy) mark navigation surfaces; 0x04 marks floor height.
/// </summary>
public readonly record struct NavTriangle(
    float X0, float Y0, float Z0,
    float X1, float Y1, float Z1,
    float X2, float Y2, float Z2,
    ulong Attribute)
{
    public const ulong CollisionMask = 0x30;
    public const ulong FloorMask = 0x04;

    public bool IsCollision => (Attribute & CollisionMask) != 0;
    public bool IsFloor => (Attribute & FloorMask) != 0;
}

/// <summary>
/// Extracts navigation triangles from a parsed GEOM using the shared mesh decoder,
/// so the attribute word and vertex handling stay identical to rendering and exchange.
/// </summary>
public static class NavigationSource
{
    public static NavTriangle[] Extract(GeomFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Extract(file, file.GeomBlocks);
    }

    /// <param name="blocks">Blocks of the ground, or of a mesh that objects refer to. The latter are around the object.</param>
    public static NavTriangle[] Extract(GeomFile file, IEnumerable<GeoBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(blocks);

        var triangles = new List<NavTriangle>();
        foreach (var block in blocks)
        {
            if (!file.BlockFaceData.TryGetValue(block, out var faces) || faces.Count == 0 ||
                !file.BlockVertexData.TryGetValue(block, out var vertices) ||
                !GeomMeshDecoder.TryDecodeBlock(vertices, faces, out var mesh))
            {
                continue;
            }

            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                var face = faces[mesh.PrimitiveIndices[t]];
                var position = new float[9];
                for (int j = 0; j < 3; j++)
                {
                    int vertex = (int)mesh.Indices[t * 3 + j] * 3;
                    position[j * 3] = mesh.Positions[vertex];
                    position[j * 3 + 1] = mesh.Positions[vertex + 1];
                    position[j * 3 + 2] = mesh.Positions[vertex + 2];
                }

                triangles.Add(new NavTriangle(
                    position[0], position[1], position[2],
                    position[3], position[4], position[5],
                    position[6], position[7], position[8],
                    face.Attribute));
            }
        }

        return triangles.ToArray();
    }
}
