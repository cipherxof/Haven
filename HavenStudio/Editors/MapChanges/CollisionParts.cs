using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapChanges;

/// <summary>A polygon of the collision, by its corners, what it stops and its surface.</summary>
internal readonly record struct CollisionPolygon(
    Vector3 A, Vector3 B, Vector3 C, Vector3 D, ulong Attribute, uint Name, ushort Surface);

/// <summary>
/// What a part of the collision consists of. The places in the file are left out, because one more block moves all others.
/// </summary>
/// <param name="Shapes">Boxes, lines and everything else that is not made of polygons.</param>
internal sealed record CollisionParts(
    IReadOnlyList<CollisionPolygon> Polygons, IReadOnlyList<string> Shapes, int Blocks)
{
    public static CollisionParts Read(GeomFile geometry, IEnumerable<GeoBlock> blocks)
    {
        var polygons = new List<CollisionPolygon>();
        var shapes = new List<string>();
        var count = 0;
        foreach (var block in blocks)
        {
            count++;
            if (!geometry.BlockFaceData.TryGetValue(block, out var faces))
            {
                continue;
            }
            shapes.AddRange(faces.Where(face => face.GetPrimType() != Geom.Primitive.GEO_POLY).Select(Describe));
            if (geometry.BlockVertexData.TryGetValue(block, out var vertices) &&
                GeomMeshDecoder.TryDecodeBlock(vertices, faces, out var mesh))
            {
                AddPolygons(mesh, faces, polygons);
            }
        }
        return new CollisionParts(polygons, shapes, count);
    }

    /// <summary>Counts what only one of two lists has.</summary>
    public static (int OnlyBefore, int OnlyNow) Count<T>(IReadOnlyList<T> before, IReadOnlyList<T> now) where T : notnull
    {
        var counts = new Dictionary<T, int>();
        foreach (var item in before)
        {
            counts[item] = counts.GetValueOrDefault(item) + 1;
        }
        var added = 0;
        foreach (var item in now)
        {
            if (counts.GetValueOrDefault(item) is var left and > 0)
            {
                counts[item] = left - 1;
            }
            else
            {
                added++;
            }
        }
        return (counts.Values.Sum(), added);
    }

    private static void AddPolygons(GeomDecodedMesh mesh, IReadOnlyList<Geom> faces, List<CollisionPolygon> polygons)
    {
        // Every polygon has two triangles, one after the other: A B C and A C D.
        for (var triangle = 0; triangle + 1 < mesh.TriangleCount; triangle += 2)
        {
            var face = faces[mesh.PrimitiveIndices[triangle]];
            polygons.Add(new CollisionPolygon(
                Corner(triangle * 3), Corner(triangle * 3 + 1), Corner(triangle * 3 + 2), Corner(triangle * 3 + 5),
                face.Attribute, face.Name, face.Poly![mesh.PolygonIndices[triangle]].Attribute));
        }

        Vector3 Corner(int index)
        {
            var offset = (int)mesh.Indices[index] * 3;
            return new Vector3(mesh.Positions[offset], mesh.Positions[offset + 1], mesh.Positions[offset + 2]);
        }
    }

    private static string Describe(Geom face)
    {
        using var data = new MemoryStream();
        using (var writer = new EndianBinaryWriter(data, Endianness.Little))
        {
            foreach (var dot in face.Dot ?? [])
            {
                dot.WriteTo(writer);
            }
            foreach (var line in face.Line ?? [])
            {
                line.WriteTo(writer);
            }
            foreach (var field in face.Field ?? [])
            {
                field.WriteTo(writer);
            }
            foreach (var box in face.Box ?? [])
            {
                box.WriteTo(writer);
            }
            foreach (var mesh in face.Ref ?? [])
            {
                writer.Write(mesh.Hash);
                writer.Write(mesh.Attribute);
                writer.Write(mesh.Matrix);
            }
            writer.Write(face.Data);
        }
        return $"{face.Type} {face.Attribute} {face.Name} {Convert.ToHexString(data.ToArray())}";
    }
}
