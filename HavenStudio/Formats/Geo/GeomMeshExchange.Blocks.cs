using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Geo;

/// <summary>Writes polygons as the blocks of a GEOM, in the way the stages of the game have them.</summary>
public static partial class GeomMeshExchange
{
    /// <summary>A block is loaded into a buffer of this size.</summary>
    private const int BlockLimit = 0x3C00;
    private const int BlockVertexLimit = 1024;
    private const int BlockNormalLimit = 256;

    /// <summary>The game skips a record when its bounds are out of reach, so small ones cost less.</summary>
    private const int RecordPolygons = 32;
    private const float BoundsMargin = 100f;

    private const byte RecordFlags = 0x20;
    private const byte PolygonRecord = 0x12;
    private const byte BoundsRecord = 0x04;
    private const byte BoundsRecordType = 4;

    private static List<BlockDraft> DraftBlocks(
        IEnumerable<AuthoredPolygon> polygons,
        int recordPolygons = RecordPolygons)
    {
        var result = new List<BlockDraft> { new() };
        foreach (var record in polygons
            .GroupBy(polygon => (polygon.Attribute, polygon.Name))
            .OrderBy(group => group.Key.Attribute)
            .ThenBy(group => group.Key.Name)
            .SelectMany(group => SplitByPlace(group.ToArray(), recordPolygons)))
        {
            if (result[^1].TryAdd(record))
            {
                continue;
            }
            result.Add(new BlockDraft());
            if (!result[^1].TryAdd(record))
            {
                throw new InvalidDataException("A collision record does not fit in an empty GEOM block.");
            }
        }
        return result;
    }

    private static IEnumerable<AuthoredPolygon[]> SplitByPlace(AuthoredPolygon[] polygons, int limit)
    {
        if (polygons.Length <= limit)
        {
            return [polygons];
        }
        var centres = polygons.Select(polygon => (polygon.Minimum + polygon.Maximum) / 2f).ToArray();
        var size = centres.Aggregate(Vector3.ComponentMax) - centres.Aggregate(Vector3.ComponentMin);
        var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        var ordered = polygons
            .Zip(centres)
            .OrderBy(pair => pair.Second[axis])
            .Select(pair => pair.First)
            .ToArray();
        var middle = ordered.Length / 2;
        return SplitByPlace(ordered[..middle], limit).Concat(SplitByPlace(ordered[middle..], limit));
    }

    /// <summary>Returns the corners of the triangles that have an area.</summary>
    private static List<int> GetSolidTriangles(IReadOnlyList<uint> indices, IReadOnlyList<Vector3> positions)
    {
        var result = new List<int>(indices.Count);
        for (var offset = 0; offset < indices.Count; offset += 3)
        {
            var (a, b, c) = ((int)indices[offset], (int)indices[offset + 1], (int)indices[offset + 2]);
            if (Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).LengthSquared > 1e-10f)
            {
                result.AddRange([a, b, c]);
            }
        }
        return result;
    }

    /// <summary>
    /// Joins triangles that follow each other into quads where the two are flat and convex together. Returns three or
    /// four corners for each polygon.
    /// </summary>
    private static List<int[]> PairTriangles(IReadOnlyList<int> corners, IReadOnlyList<Vector3> positions)
    {
        var result = new List<int[]>();
        for (var offset = 0; offset < corners.Count; offset += 3)
        {
            int[] first = [corners[offset], corners[offset + 1], corners[offset + 2]];
            if (offset + 6 <= corners.Count &&
                TryPairTriangles(
                    first,
                    [corners[offset + 3], corners[offset + 4], corners[offset + 5]],
                    positions,
                    out var quad))
            {
                result.Add(quad);
                offset += 3;
            }
            else
            {
                result.Add(first);
            }
        }
        return result;
    }

    private sealed class BlockDraft
    {
        private readonly List<AuthoredPolygon[]> _records = [];
        private readonly IndexedSet<Vector3> _vertices = new();
        private readonly IndexedSet<Vector3> _normals = new();
        private int _recordBytes;

        public bool TryAdd(AuthoredPolygon[] record)
        {
            var vertices = _vertices.Count + _vertices.CountNew(record.SelectMany(polygon => polygon.Corners));
            var normals = _normals.Count + _normals.CountNew(record.Select(polygon => polygon.Normal));
            // The bounds and the header of the polygons, then the polygons in pairs.
            var recordBytes = _recordBytes + 0x40 + 0x20 + (record.Length + 1) / 2 * 0x10;
            if (vertices > BlockVertexLimit ||
                normals > BlockNormalLimit ||
                (_records.Count + 1) * 2 > byte.MaxValue ||
                recordBytes + 0x10 + (1 + normals + vertices) * 0x10 > BlockLimit)
            {
                return false;
            }

            _records.Add(record);
            _recordBytes = recordBytes;
            foreach (var polygon in record)
            {
                _normals.Add(polygon.Normal);
                foreach (var corner in polygon.Corners)
                {
                    _vertices.Add(corner);
                }
            }
            return true;
        }

        /// <param name="block">The block to write to, or null for a new one.</param>
        public CompiledBlock Compile(Vector3 blockBase, GeoBlock? block = null)
        {
            var vertexStart = 1 + _normals.Count;
            var data = new Vector4[]
            {
                new(blockBase, 0f)
            }
            .Concat(_normals.Items.Select(normal => new Vector4(normal, 0f)))
            .Concat(_vertices.Items.Select(vertex => new Vector4(vertex - blockBase, 0f)))
            .ToArray();
            var header = new GeoVertexHeader(data, vertexStart);

            var records = new List<Geom>();
            var children = _records.Select(BuildPolygonRecord).ToArray();
            // Bounds around the only record would not save the game anything.
            var parents = _records.Count == 1 ? children : _records.Select(BuildBoundsRecord).ToArray();
            var links = new Dictionary<Geom, GeoBlockArenaLayout.Links>();
            for (var index = 0; index < parents.Length; index++)
            {
                var child = ReferenceEquals(parents[index], children[index]) ? null : children[index];
                records.Add(parents[index]);
                links.Add(parents[index], new GeoBlockArenaLayout.Links(
                    index + 1 < parents.Length ? parents[index + 1] : null,
                    index == 0 ? null : parents[index - 1],
                    child));
                if (child != null)
                {
                    records.Add(child);
                    links.Add(child, new GeoBlockArenaLayout.Links(null, null, null));
                }
            }

            block ??= new GeoBlock { Flag = StaticBlockType << 4 };
            block.Attribute = _records.Aggregate(0UL, (value, record) => value | record[0].Attribute);
            new GeoBlockArenaLayout(block, records, links, header, parents[0], parents[^1]).Rebuild();
            return new CompiledBlock(block, records, header);
        }

        private Geom BuildPolygonRecord(AuthoredPolygon[] record) => WithFlag(new Geom
        {
            Length = checked((byte)record.Length),
            Field002 = RecordFlags,
            Field003 = PolygonRecord,
            Name = record[0].Name,
            Attribute = record[0].Attribute,
            Data = (record.Length & 1) != 0 ? new byte[8] : [],
            Poly = record.Select(polygon =>
            {
                var corners = polygon.Corners.Select(_vertices.IndexOf).ToArray();
                var data = new byte[6];
                // A triangle ends where it starts.
                GeomUtils.EncodeFaceIndices(corners[0], corners[1], corners[2], corners[corners.Length == 4 ? 3 : 0], data);
                data[5] = checked((byte)_normals.IndexOf(polygon.Normal));
                return new GeoPrimPoly(data, polygon.Surface);
            }).ToArray()
        });

        private static Geom BuildBoundsRecord(AuthoredPolygon[] record)
        {
            var minimum = record.Select(polygon => polygon.Minimum).Aggregate(Vector3.ComponentMin);
            var maximum = record.Select(polygon => polygon.Maximum).Aggregate(Vector3.ComponentMax);
            var centre = (minimum + maximum) / 2f;
            var size = (maximum - minimum) / 2f + new Vector3(BoundsMargin);
            return WithFlag(new Geom
            {
                Length = 1,
                Type = BoundsRecordType,
                Field002 = RecordFlags,
                Field003 = BoundsRecord,
                Attribute = record[0].Attribute,
                Field =
                [
                    new GeoPrimField
                    {
                        SizeX = size.X,
                        SizeY = size.Y,
                        SizeZ = size.Z,
                        WorldX = centre.X,
                        WorldY = centre.Y,
                        WorldZ = centre.Z
                    }
                ]
            });
        }

        private static Geom WithFlag(Geom record)
        {
            record.Flag = (uint)(record.Length << 24 | record.Type << 16 | record.Field002 << 8 | record.Field003);
            return record;
        }
    }

    /// <summary>The materials and colours of a group, in the order in which its polygons number them.</summary>
    private sealed class SurfaceLists
    {
        private readonly IndexedSet<uint> _materials = new();
        private readonly IndexedSet<uint> _colours = new();

        /// <summary>Returns the number that a polygon stores for its surface.</summary>
        public ushort Add(GeoSurface surface)
        {
            _materials.Add(surface.Material);
            _colours.Add(surface.Colour);
            if (_materials.Count > GeoSurface.MaximumPerList || _colours.Count > GeoSurface.MaximumPerList)
            {
                throw new InvalidDataException(
                    $"The collision uses more than {GeoSurface.MaximumPerList} surface materials or colours, " +
                    "which is all that a GEOM group can have.");
            }
            return GeoSurface.Pack(_materials.IndexOf(surface.Material), _colours.IndexOf(surface.Colour));
        }

        public GeoMaterialHeader ToHeader() => new(_materials.Items, _colours.Items);
    }

    private sealed class IndexedSet<T> where T : notnull
    {
        private readonly Dictionary<T, int> _indices = [];
        private readonly List<T> _items = [];

        public int Count => _items.Count;
        public IReadOnlyList<T> Items => _items;
        public int IndexOf(T item) => _indices[item];
        public int CountNew(IEnumerable<T> items) => items.Where(item => !_indices.ContainsKey(item)).Distinct().Count();

        public void Add(T item)
        {
            if (_indices.TryAdd(item, _items.Count))
            {
                _items.Add(item);
            }
        }
    }

    private sealed record CompiledBlock(GeoBlock Block, List<Geom> Records, GeoVertexHeader Header);

    /// <summary>Three or four corners. They run counterclockwise when seen from the side that stops things.</summary>
    private sealed class AuthoredPolygon(Vector3[] corners, ulong attribute, ushort surface, uint name)
    {
        public Vector3[] Corners { get; } = corners;
        public ulong Attribute { get; } = attribute;
        public ushort Surface { get; } = surface;
        public uint Name { get; } = name;
        public Vector3 Minimum { get; } = corners.Aggregate(Vector3.ComponentMin);
        public Vector3 Maximum { get; } = corners.Aggregate(Vector3.ComponentMax);
        public Vector3 Normal { get; } = GetNormal(corners);

        private static Vector3 GetNormal(Vector3[] corners)
        {
            // The diagonals of a quad, or two sides of a triangle.
            var normal = Vector3.Normalize(Vector3.Cross(
                corners[2] - corners[0],
                corners[^1] - corners[1]));
            // Rounded, so that polygons in one plane share a normal, and without negative zeros.
            return new Vector3(Round(normal.X), Round(normal.Y), Round(normal.Z));

            static float Round(float value) => MathF.Round(value, 5) + 0f;
        }
    }
}
