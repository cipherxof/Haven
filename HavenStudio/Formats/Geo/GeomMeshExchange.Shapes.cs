using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Geo;

/// <summary>The blocks that hold the shape of one object, and nothing else.</summary>
/// <param name="Name">The name that all its polygons have. It tells whose shape it is when the GEOM is opened again.</param>
public sealed record GeoShapeBlocks(uint Name, IReadOnlyList<GeoShapeBlock> Parts)
{
    public IEnumerable<GeoBlock> Blocks => Parts.Select(part => part.Block);
}

/// <param name="Surfaces">One for every polygon. The records only have their places in the lists of the group, which can change.</param>
public sealed record GeoShapeBlock(
    GeoGroup Group,
    GeoBlock Block,
    List<Geom> Records,
    GeoVertexHeader Header,
    IReadOnlyList<GeoSurface> Surfaces);

/// <summary>
/// Puts the shapes of single objects into the static collision, and takes them out again. They get blocks of their own,
/// so all other collision stays as it is. The place of a shape in the file only depends on its name, so a GEOM with the
/// same shapes always has the same bytes.
/// </summary>
public static partial class GeomMeshExchange
{
    /// <summary>How far around an object the ground is searched for the group that the shape has to be in.</summary>
    private const float GroundReach = 1000;
    private const float GroundDepth = 1500;

    private const int BlockAlignment = 0x10;

    /// <summary>
    /// The polygons of the static collision, each only once, although several cells and groups can have it. Without the
    /// shapes that were added or found here.
    /// </summary>
    public static IReadOnlyList<GeoShapePolygon> ReadStaticPolygons(GeomFile geometry) =>
        ReadStaticPolygons(geometry, new Vector3(float.MinValue), new Vector3(float.MaxValue));

    /// <summary>Those that reach into a box.</summary>
    public static IReadOnlyList<GeoShapePolygon> ReadStaticPolygons(GeomFile geometry, Vector3 minimum, Vector3 maximum)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return geometry.GeomGroups
            .SelectMany(group => ReadPolygonsNear(geometry, group, minimum, maximum)
                .Select(polygon => ToShapePolygon(geometry, group, polygon)))
            .DistinctBy(GetPlace)
            .ToArray();
    }

    /// <summary>The collision mesh of an object, in the space of the object. Its surfaces are not read.</summary>
    /// <param name="mesh">The number that scripts use for it.</param>
    public static IReadOnlyList<GeoShapePolygon> ReadMeshPolygons(GeomFile geometry, uint mesh)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return geometry.GeomRefs.FirstOrDefault(reference => reference.Hash == mesh) is { } found
            ? geometry.GeomRefBlocks[found]
                .SelectMany(block => ReadPolygons(geometry, block))
                .Select(polygon => new GeoShapePolygon(polygon.Corners, polygon.Attribute, GeoSurface.Default))
                .ToArray()
            : [];
    }

    /// <summary>Makes the blocks of a shape for the places where the game will look for it. The GEOM stays as it is.</summary>
    /// <param name="shape">In the space of the stage.</param>
    public static GeoShapeBlocks CompileShape(GeomFile geometry, GeoShape shape, uint name)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(shape);
        if (geometry.GeomGroups.Count == 0)
        {
            throw new InvalidDataException("This GEOM has no static collision that a shape could be added to.");
        }
        var solid = shape.Polygons.Where(polygon => polygon.IsSolid).ToArray();
        if (solid.Length == 0)
        {
            throw new InvalidDataException("The shape has no surface.");
        }
        // Until the blocks are added, their polygons have a place in this list for their surface.
        var surfaces = solid.Select(polygon => polygon.Surface).Distinct().ToList();
        var polygons = solid
            .Select(polygon => new AuthoredPolygon(
                [.. polygon.Corners], polygon.Attribute, checked((ushort)surfaces.IndexOf(polygon.Surface)), name))
            .ToArray();
        var parts = new List<GeoShapeBlock>();
        foreach (var group in FindShapeGroups(geometry, solid))
        {
            var grid = new NewGeomGrid(
                new Vector3(group.BaseX, group.BaseY, group.BaseZ),
                new Vector3(group.DivX, group.DivY, group.DivZ),
                group.MaxX,
                group.MaxY,
                group.MaxZ);
            foreach (var block in BuildCellBlocks(polygons, grid))
            {
                var stored = block.Records.SelectMany(record => record.Poly ?? []).ToArray();
                parts.Add(new GeoShapeBlock(
                    group, block.Block, block.Records, block.Header, stored.Select(polygon => surfaces[polygon.Attribute]).ToArray()));
                foreach (var polygon in stored)
                {
                    polygon.Attribute = 0;
                }
            }
        }
        return new GeoShapeBlocks(name, parts);
    }

    /// <summary>Changes which shapes are in the static collision.</summary>
    public static void ChangeShapes(
        GeomFile geometry, IReadOnlyCollection<GeoShapeBlocks> removed, IReadOnlyCollection<GeoShapeBlocks> added)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(added);
        var done = new List<GeoShapeBlock>();
        foreach (var part in removed.SelectMany(shape => shape.Parts))
        {
            Remove(geometry, part);
        }
        try
        {
            foreach (var shape in added)
            {
                foreach (var part in shape.Parts)
                {
                    Insert(geometry, part, shape.Name);
                    done.Add(part);
                }
            }
        }
        catch (InvalidDataException)
        {
            // A cell of the grid can be full. The caller then still has the collision from before.
            foreach (var part in done)
            {
                Remove(geometry, part);
            }
            foreach (var shape in removed)
            {
                foreach (var part in shape.Parts)
                {
                    Insert(geometry, part, shape.Name);
                }
            }
            Renumber();
            throw;
        }
        Renumber();

        void Renumber()
        {
            foreach (var group in removed.Concat(added).SelectMany(shape => shape.Parts).Select(part => part.Group).Distinct())
            {
                geometry.NumberShapeSurfaces(group);
                NumberShapeBlocks(geometry, group);
            }
        }
    }

    /// <summary>Finds shapes that were added earlier.</summary>
    /// <param name="names">The names that they can have.</param>
    /// <returns>The shapes in the space of the stage, with the blocks that hold them.</returns>
    public static IReadOnlyList<(GeoShape Shape, GeoShapeBlocks Blocks)> FindShapes(GeomFile geometry, IReadOnlySet<uint> names)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(names);
        var parts = new Dictionary<uint, List<GeoShapeBlock>>();
        foreach (var group in geometry.GeomGroups)
        {
            foreach (var block in geometry.GeomGroupBlocks[group])
            {
                if (geometry.BlockFaceData.TryGetValue(block, out var records) &&
                    geometry.BlockVertexData.TryGetValue(block, out var header) &&
                    records.Where(record => record.Poly != null).Select(record => record.Name).Distinct().ToArray() is [var name] &&
                    names.Contains(name))
                {
                    if (!parts.TryGetValue(name, out var found))
                    {
                        parts[name] = found = [];
                    }
                    var surfaces = records
                        .SelectMany(record => record.Poly ?? [])
                        .Select(polygon => geometry.GetSurface(group, polygon.Attribute))
                        .ToArray();
                    found.Add(new GeoShapeBlock(group, block, records, header, surfaces));
                    geometry.ShapeBlocks[block] = new GeoShapePart(name, surfaces);
                }
            }
        }
        return parts
            .Select(pair => new GeoShapeBlocks(pair.Key, pair.Value))
            .Select(blocks => (ReadShape(geometry, blocks), blocks))
            .ToArray();
    }

    /// <summary>What the blocks of a shape have now, in the space of the stage.</summary>
    public static GeoShape ReadShape(GeomFile geometry, GeoShapeBlocks blocks)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(blocks);
        return new GeoShape(blocks.Parts
            .SelectMany(part => ReadPolygons(geometry, part.Block)
                .Select(polygon => ToShapePolygon(geometry, part.Group, polygon)))
            .DistinctBy(GetPlace)
            .ToArray());
    }

    /// <summary>
    /// The groups that have the ground around the shape. The game looks for collision in the group that a position is in,
    /// and the stages of the game have the shapes of their objects in the group of the ground, too.
    /// </summary>
    private static GeoGroup[] FindShapeGroups(GeomFile geometry, IReadOnlyList<GeoShapePolygon> polygons)
    {
        if (geometry.GeomGroups.Count == 1)
        {
            return [geometry.GeomGroups[0]];
        }
        var corners = polygons.SelectMany(polygon => polygon.Corners).ToArray();
        var minimum = corners.Aggregate(Vector3.ComponentMin) - new Vector3(GroundReach, GroundDepth, GroundReach);
        var maximum = corners.Aggregate(Vector3.ComponentMax) + new Vector3(GroundReach);
        var near = geometry.GeomGroups
            .Select(group => (Group: group, Polygons: ReadPolygonsNear(geometry, group, minimum, maximum)))
            .Where(found => found.Polygons.Length > 0)
            .ToArray();
        const ulong ground = GeoCollisionAttributes.Floor | GeoCollisionAttributes.Player;
        var withGround = near.Where(found => found.Polygons.Any(polygon => (polygon.Attribute & ground) == ground)).ToArray();
        if (withGround.Length > 0 || near.Length > 0)
        {
            return (withGround.Length > 0 ? withGround : near).Select(found => found.Group).ToArray();
        }
        // Nothing is around, so the group with the nearest middle is as good as any.
        var middle = (minimum + maximum) / 2;
        return
        [
            geometry.GeomGroups.MinBy(group =>
                (new Vector3(
                    group.BaseX + group.DivX * group.MaxX / 2,
                    group.BaseY + group.DivY * group.MaxY / 2,
                    group.BaseZ + group.DivZ * group.MaxZ / 2) - middle).LengthSquared)!
        ];
    }

    private static AuthoredPolygon[] ReadPolygonsNear(GeomFile geometry, GeoGroup group, Vector3 minimum, Vector3 maximum)
    {
        // A polygon is in every cell that it reaches, so only the cells around the place matter.
        var cell = new Vector3(group.DivX, group.DivY, group.DivZ);
        return geometry.GeomGroupBlocks[group]
            .Where(block => !geometry.ShapeBlocks.ContainsKey(block) &&
                geometry.BlockVertexData.TryGetValue(block, out var header) &&
                (uint)header.PositionStart < (uint)header.Data.Length &&
                Overlap(header.Data[header.PositionStart].Xyz, header.Data[header.PositionStart].Xyz + cell))
            .SelectMany(block => ReadPolygons(geometry, block))
            .Where(polygon => Overlap(polygon.Minimum, polygon.Maximum))
            .ToArray();

        // Also true for a box without an end.
        bool Overlap(Vector3 low, Vector3 high) =>
            low.X <= maximum.X && low.Y <= maximum.Y && low.Z <= maximum.Z &&
            high.X >= minimum.X && high.Y >= minimum.Y && high.Z >= minimum.Z;
    }

    /// <summary>
    /// The same for a polygon in every block that has it. Blocks store corners from their own base, so they are not
    /// exactly equal, and they can start with another corner. Two walls can stand back to back.
    /// </summary>
    private static (Vector3i, Vector3i, Vector3i, bool, ulong) GetPlace(GeoShapePolygon polygon)
    {
        var corners = polygon.Corners;
        return (
            Round(corners.Aggregate(Vector3.ComponentMin)),
            Round(corners.Aggregate(Vector3.ComponentMax)),
            Round(corners.Aggregate((sum, corner) => sum + corner)),
            // No common direction lies across this one.
            Vector3.Dot(polygon.Normal, new Vector3(0.31f, 0.53f, 0.79f)) > 0,
            polygon.Attribute);

        static Vector3i Round(Vector3 value) => new(
            (int)MathF.Round(value.X), (int)MathF.Round(value.Y), (int)MathF.Round(value.Z));
    }

    private static List<AuthoredPolygon> ReadPolygons(GeomFile geometry, GeoBlock block) =>
        geometry.BlockFaceData.TryGetValue(block, out var records) &&
        geometry.BlockVertexData.TryGetValue(block, out var header) &&
        (uint)header.PositionStart < (uint)header.Data.Length
            ? GetPolygons(records, header)
            : [];

    private static GeoShapePolygon ToShapePolygon(GeomFile geometry, GeoGroup group, AuthoredPolygon polygon) =>
        new(polygon.Corners, polygon.Attribute, geometry.GetSurface(group, polygon.Surface));

    private static void Remove(GeomFile geometry, GeoShapeBlock part)
    {
        GeoRadixBuilder.RemoveBlock(geometry, part.Group, GetCell(geometry, part.Group, part.Block), part.Block);
        geometry.ShapeBlocks.Remove(part.Block);
        geometry.GeomBlocks.Remove(part.Block);
        geometry.BlockFaceData.Remove(part.Block);
        geometry.BlockVertexData.Remove(part.Block);
    }

    /// <summary>
    /// Adds a block behind the others of its cell, because the game finds all blocks of a cell from the first one. Shapes
    /// follow each other by their names.
    /// </summary>
    private static void Insert(GeomFile geometry, GeoShapeBlock part, uint name)
    {
        var blocks = geometry.GeomGroupBlocks[part.Group];
        // The cell comes from the vertices, so they have to be there first.
        geometry.BlockVertexData.Add(part.Block, part.Header);
        var cell = GetCell(geometry, part.Group, part.Block);
        int index;
        try
        {
            index = GeoRadixBuilder.InsertBlock(
                geometry,
                part.Group,
                cell,
                part.Block,
                block => !geometry.ShapeBlocks.TryGetValue(block, out var other) || other.Name <= name,
                FindPlaceForCell());
        }
        catch (InvalidDataException)
        {
            geometry.BlockVertexData.Remove(part.Block);
            throw;
        }
        geometry.BlockFaceData.Add(part.Block, part.Records);
        geometry.ShapeBlocks.Add(part.Block, new GeoShapePart(name, part.Surfaces));
        geometry.GeomBlocks.Insert(
            index > 0 ? geometry.GeomBlocks.IndexOf(blocks[index - 1]) + 1
            : blocks.Count > 1 ? geometry.GeomBlocks.IndexOf(blocks[1])
            : 0,
            part.Block);

        // Cells that only have shapes are at the end, in the order of the grid.
        int FindPlaceForCell()
        {
            var place = blocks.Count;
            while (place > 0 && geometry.ShapeBlocks.ContainsKey(blocks[place - 1]) &&
                   GetCell(geometry, part.Group, blocks[place - 1]) is var other && other > cell &&
                   geometry.GroupRadixData[part.Group][other].Offset is var start && geometry.ShapeBlocks.ContainsKey(blocks[start]))
            {
                place--;
            }
            return place;
        }
    }

    private static int GetCell(GeomFile geometry, GeoGroup group, GeoBlock block) =>
        GeoRadixBuilder.GetCellNumber(group, GeoRadixBuilder.GetUnboundedCell(geometry, group, block));

    /// <summary>
    /// Saving tells blocks apart by their offsets and writes their contents in that order. The real offsets are known
    /// only then.
    /// </summary>
    private static void NumberShapeBlocks(GeomFile geometry, GeoGroup group)
    {
        var blocks = geometry.GeomGroupBlocks[group];
        var offset = blocks
            .Where(block => !geometry.ShapeBlocks.ContainsKey(block))
            .Select(block => Math.Max(block.FaceOffset, block.VertexOffset))
            .DefaultIfEmpty()
            .Max();
        foreach (var block in blocks.Where(geometry.ShapeBlocks.ContainsKey))
        {
            offset += BlockAlignment;
            foreach (var record in geometry.BlockFaceData[block])
            {
                record.Offset += offset - block.FaceOffset;
            }
            block.FaceOffset = offset;
            offset += BlockAlignment;
            block.VertexOffset = offset;
        }
    }
}
