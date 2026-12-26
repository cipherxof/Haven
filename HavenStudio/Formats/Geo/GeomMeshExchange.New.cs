using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using HavenStudio.Extensions;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Formats.Geo;

public sealed record GeomMeshNewImportSummary(
    int Blocks,
    int Vertices,
    int Triangles,
    int Materials,
    int RadixCells,
    Vector3 CellSize,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Compiles the static collision of a stage from a glTF. A material of the glTF names what a surface does and what it
/// is made of, see <see cref="GeoSurface.Parse"/>.
/// </summary>
public static partial class GeomMeshExchange
{
    /// <summary>The cell size of most stages of the game: 7 by 7 metres, 10 metres high.</summary>
    public static readonly Vector3 DefaultCellSize = new(7000f, 10000f, 7000f);

    private const int MaximumCells = 1_000_000;
    private const int BlockTypes = 8;
    private const int StaticBlockType = 1;

    public static GeomMeshNewImportSummary ImportAsNew(
        string gltfPath,
        Stream destination,
        Vector3? cellSize = null,
        Endianness endianness = Endianness.Big)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gltfPath);
        var fullPath = Path.GetFullPath(gltfPath);
        using var input = File.OpenRead(fullPath);
        return ImportAsNew(
            input,
            destination,
            cellSize,
            Path.GetDirectoryName(fullPath),
            endianness);
    }

    public static GeomMeshNewImportSummary ImportAsNew(
        Stream gltf,
        Stream destination,
        Vector3? cellSize = null,
        string? baseDirectory = null,
        Endianness endianness = Endianness.Big)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite || !destination.CanSeek)
        {
            throw new ArgumentException(
                "New GEOM output requires a writable, seekable stream.",
                nameof(destination));
        }

        using var template = new MemoryStream(BuildEmptyGeomTemplate(endianness), writable: false);
        var geometry = new GeomFile(template, endianness);
        try
        {
            var summary = ReplaceCollision(geometry, gltf, cellSize, baseDirectory);
            var compiledBytes = SaveValidated(geometry, endianness);

            destination.SetLength(0);
            destination.Position = 0;
            destination.Write(compiledBytes);
            destination.Position = 0;
            return summary;
        }
        finally
        {
            geometry.CloseStream();
        }
    }

    /// <summary>
    /// Replaces the static collision of a GEOM, moves its markers to the empties of the glTF and returns the bytes of
    /// the new file. See <see cref="PlaceMarkers"/>.
    /// </summary>
    public static (GeomMeshNewImportSummary Summary, int Markers, byte[] Compiled) BuildMap(
        GeomFile geometry,
        string gltfPath,
        Endianness endianness)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gltfPath);
        var fullPath = Path.GetFullPath(gltfPath);
        var directory = Path.GetDirectoryName(fullPath);
        using var gltf = File.OpenRead(fullPath);
        var summary = ReplaceCollision(geometry, gltf, baseDirectory: directory);
        gltf.Position = 0;
        var (markers, warnings) = PlaceMarkers(geometry, gltf, directory);
        summary = summary with { Warnings = [.. summary.Warnings, .. warnings] };
        return (summary, markers, SaveValidated(geometry, endianness));
    }

    private static byte[] SaveValidated(GeomFile geometry, Endianness endianness)
    {
        using var compiled = new MemoryStream();
        geometry.Save(compiled, endianness);
        var bytes = compiled.ToArray();
        using var stream = new MemoryStream(bytes, writable: false);
        var saved = new GeomFile(stream, endianness);
        try
        {
            var validation = GeoStructureValidator.Validate(saved);
            if (!validation.IsValid)
            {
                throw new InvalidDataException(
                    "The generated GEOM did not pass structural validation:\n" +
                    string.Join("\n", validation.Issues.Take(10)));
            }
        }
        finally
        {
            saved.CloseStream();
        }
        return bytes;
    }

    /// <summary>
    /// Compiles a glTF into the static collision of a GEOM, in place of what it had. Its markers, object meshes and
    /// routes stay.
    /// </summary>
    /// <remarks>
    /// The new collision is one group. The game asks the volumes of the stage (stage.vlm) for the group of a position,
    /// so a stage that had several groups also needs volumes without them, see <see cref="Services.StageVolumes"/>.
    /// </remarks>
    public static GeomMeshNewImportSummary ReplaceCollision(
        GeomFile geometry,
        Stream gltf,
        Vector3? cellSize = null,
        string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(gltf);
        if (!gltf.CanRead)
        {
            throw new ArgumentException("glTF import requires a readable stream.", nameof(gltf));
        }
        var cell = cellSize ?? DefaultCellSize;
        if (!(cell.X > 0 && cell.Y > 0 && cell.Z > 0) ||
            !float.IsFinite(cell.X) || !float.IsFinite(cell.Y) || !float.IsFinite(cell.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(cellSize), "GEOM cell sizes must be finite and positive.");
        }

        var warnings = new List<string>();
        using var reader = new GltfReader(gltf, baseDirectory);
        var surfaces = new SurfaceLists();
        var polygons = ReadAuthoredPolygons(reader, surfaces, warnings);
        if (polygons.Count == 0)
        {
            throw new InvalidDataException(
                "The glTF has no triangle meshes using attr_0xNNNN collision materials.");
        }

        var grid = BuildGrid(polygons, cell);
        var blocks = BuildCellBlocks(polygons, grid);
        ReplaceGroups(geometry, blocks, surfaces, grid);

        return new GeomMeshNewImportSummary(
            blocks.Count,
            blocks.Sum(block => block.Header.Data.Length - block.Header.VertexStart),
            polygons.Sum(polygon => polygon.Corners.Length - 2),
            polygons.Select(polygon => (polygon.Attribute, polygon.Surface)).Distinct().Count(),
            checked(grid.MaxX * grid.MaxY * grid.MaxZ),
            cell,
            warnings.ToArray());
    }

    private static List<AuthoredPolygon> ReadAuthoredPolygons(
        GltfReader reader,
        SurfaceLists surfaces,
        ICollection<string> warnings)
    {
        var root = reader.Root;
        if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("meshes", out var meshes) || meshes.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("glTF has no nodes/meshes arrays.");
        }

        var materials = root.TryGetProperty("materials", out var materialArray) &&
            materialArray.ValueKind == JsonValueKind.Array
                ? materialArray
                : default;
        var childNodes = nodes.EnumerateArray()
            .Where(node => node.TryGetProperty("children", out _))
            .SelectMany(node => node.GetProperty("children").EnumerateArray())
            .Select(index => index.GetInt32())
            .ToHashSet();
        var roots = GetSceneRoots(root, nodes, childNodes);
        var result = new List<AuthoredPolygon>();
        var ignoredMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var zeroAreaTriangles = 0;
        var stack = new HashSet<int>();
        foreach (var rootNode in roots)
        {
            VisitNode(rootNode, Transform4.Identity);
        }
        if (zeroAreaTriangles != 0)
        {
            warnings.Add($"Skipped {zeroAreaTriangles} zero-area collision triangles.");
        }
        return result;

        void VisitNode(int nodeIndex, Transform4 parent)
        {
            if ((uint)nodeIndex >= (uint)nodes.GetArrayLength())
            {
                throw new InvalidDataException($"glTF node index {nodeIndex} is out of range.");
            }
            if (!stack.Add(nodeIndex))
            {
                throw new InvalidDataException("glTF node hierarchy contains a cycle.");
            }

            var node = nodes[nodeIndex];
            var transform = Transform4.Multiply(parent, ReadNodeTransform(node));
            if (node.TryGetProperty("mesh", out var meshProperty))
            {
                var meshIndex = meshProperty.GetInt32();
                if ((uint)meshIndex >= (uint)meshes.GetArrayLength())
                {
                    throw new InvalidDataException($"glTF node {nodeIndex} has an invalid mesh index.");
                }
                var mesh = meshes[meshIndex];
                if (!mesh.TryGetProperty("primitives", out var primitives) ||
                    primitives.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException($"glTF mesh {meshIndex} has no primitives array.");
                }
                var name = Utils.String.HashString(
                    node.TryGetProperty("name", out var nameProperty) && nameProperty.GetString() is { Length: > 0 } text
                        ? text
                        : $"mesh_{meshIndex}");

                foreach (var primitive in primitives.EnumerateArray())
                {
                    if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != TriangleMode)
                    {
                        continue;
                    }
                    if (!TryReadCollisionAttribute(primitive, materials, out var attribute, out var materialName))
                    {
                        if (ignoredMaterials.Add(materialName))
                        {
                            warnings.Add(
                                $"Ignored material '{materialName}'; collision materials must be named attr_0xNNNN.");
                        }
                        continue;
                    }
                    if (!primitive.TryGetProperty("attributes", out var attributes) ||
                        !attributes.TryGetProperty("POSITION", out var positionProperty))
                    {
                        throw new InvalidDataException("A collision mesh primitive has no POSITION accessor.");
                    }

                    var localPositions = reader.ReadVector3Accessor(positionProperty.GetInt32());
                    var positions = localPositions.Select(transform.TransformPoint).ToArray();
                    if (positions.Any(position =>
                        !float.IsFinite(position.X) ||
                        !float.IsFinite(position.Y) ||
                        !float.IsFinite(position.Z)))
                    {
                        throw new InvalidDataException("A collision mesh contains a non-finite transformed vertex.");
                    }
                    var indices = primitive.TryGetProperty("indices", out var indexProperty)
                        ? reader.ReadUnsignedAccessor(indexProperty.GetInt32())
                        : Enumerable.Range(0, positions.Length).Select(index => (uint)index).ToArray();
                    if (indices.Length == 0 || indices.Length % 3 != 0)
                    {
                        throw new InvalidDataException("A collision mesh must contain complete triangles.");
                    }
                    if (indices.Any(index => index >= positions.Length))
                    {
                        throw new InvalidDataException("A collision mesh contains an out-of-range triangle index.");
                    }

                    var surface = surfaces.Add(GeoSurface.Parse(materialName));
                    var corners = GetSolidTriangles(indices, positions);
                    zeroAreaTriangles += (indices.Length - corners.Count) / 3;
                    result.AddRange(PairTriangles(corners, positions)
                        .Select(polygon => new AuthoredPolygon(
                            polygon.Select(corner => positions[corner]).ToArray(), attribute, surface, name)));
                }
            }

            if (node.TryGetProperty("children", out var children))
            {
                foreach (var child in children.EnumerateArray())
                {
                    VisitNode(child.GetInt32(), transform);
                }
            }
            stack.Remove(nodeIndex);
        }
    }

    private static int[] GetSceneRoots(
        JsonElement root,
        JsonElement nodes,
        IReadOnlySet<int> childNodes)
    {
        if (root.TryGetProperty("scenes", out var scenes) && scenes.ValueKind == JsonValueKind.Array &&
            scenes.GetArrayLength() != 0)
        {
            var sceneIndex = root.TryGetProperty("scene", out var sceneProperty)
                ? sceneProperty.GetInt32()
                : 0;
            if ((uint)sceneIndex >= (uint)scenes.GetArrayLength())
            {
                throw new InvalidDataException("glTF selects an invalid scene index.");
            }
            var scene = scenes[sceneIndex];
            if (scene.TryGetProperty("nodes", out var sceneNodes))
            {
                return sceneNodes.EnumerateArray().Select(node => node.GetInt32()).ToArray();
            }
        }
        return Enumerable.Range(0, nodes.GetArrayLength())
            .Where(index => !childNodes.Contains(index))
            .ToArray();
    }

    private static bool TryReadCollisionAttribute(
        JsonElement primitive,
        JsonElement materials,
        out ulong attribute,
        out string materialName)
    {
        attribute = 0;
        materialName = "(none)";
        if (materials.ValueKind != JsonValueKind.Array ||
            !primitive.TryGetProperty("material", out var materialProperty))
        {
            return false;
        }
        var materialIndex = materialProperty.GetInt32();
        if ((uint)materialIndex >= (uint)materials.GetArrayLength())
        {
            throw new InvalidDataException("A glTF primitive has an invalid material index.");
        }
        var material = materials[materialIndex];
        materialName = material.TryGetProperty("name", out var nameProperty)
            ? nameProperty.GetString() ?? "(unnamed)"
            : "(unnamed)";
        const string prefix = "attr_0x";
        if (!materialName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var digits = materialName.AsSpan(prefix.Length);
        var suffix = digits.IndexOfAny('.', ' ');
        if (suffix >= 0)
        {
            digits = digits[..suffix];
        }
        return digits.Length is > 0 and <= 16 &&
            ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out attribute);
    }

    private static NewGeomGrid BuildGrid(IReadOnlyList<AuthoredPolygon> polygons, Vector3 cellSize)
    {
        var minimum = polygons.Select(polygon => polygon.Minimum).Aggregate(Vector3.ComponentMin);
        var maximum = polygons.Select(polygon => polygon.Maximum).Aggregate(Vector3.ComponentMax);
        var cells = (maximum - minimum) / cellSize;
        var count = (Math.Floor((double)cells.X) + 1) * (Math.Floor((double)cells.Y) + 1) * (Math.Floor((double)cells.Z) + 1);
        if (!(count <= MaximumCells))
        {
            throw new InvalidDataException(
                $"The authored mesh needs {count:N0} radix cells; choose a larger cell size.");
        }
        return new NewGeomGrid(
            minimum,
            cellSize,
            (int)MathF.Floor(cells.X) + 1,
            (int)MathF.Floor(cells.Y) + 1,
            (int)MathF.Floor(cells.Z) + 1);
    }

    /// <summary>
    /// The game only looks at the cells around what it tests, so a polygon is stored in every cell it reaches into.
    /// </summary>
    private static List<CompiledBlock> BuildCellBlocks(
        IReadOnlyList<AuthoredPolygon> polygons,
        NewGeomGrid grid)
    {
        var cells = new SortedDictionary<(int Y, int Z, int X), List<AuthoredPolygon>>();
        foreach (var polygon in polygons)
        {
            var first = grid.GetCell(polygon.Minimum);
            var last = grid.GetCell(polygon.Maximum);
            for (var y = first.Y; y <= last.Y; y++)
            {
                for (var z = first.Z; z <= last.Z; z++)
                {
                    for (var x = first.X; x <= last.X; x++)
                    {
                        if (!cells.TryGetValue((y, z, x), out var list))
                        {
                            cells.Add((y, z, x), list = []);
                        }
                        list.Add(polygon);
                    }
                }
            }
        }

        var result = new List<CompiledBlock>();
        foreach (var ((y, z, x), content) in cells)
        {
            result.AddRange(DraftBlocks(content).Select(draft => draft.Compile(grid.GetCellBase((x, y, z)))));
        }
        return result;
    }

    private static void ReplaceGroups(
        GeomFile geometry,
        IReadOnlyList<CompiledBlock> blocks,
        SurfaceLists surfaces,
        NewGeomGrid grid)
    {
        geometry.RemoveGroups();
        var group = new GeoGroup
        {
            BaseX = grid.Base.X,
            BaseY = grid.Base.Y,
            BaseZ = grid.Base.Z,
            DivX = grid.CellSize.X,
            DivY = grid.CellSize.Y,
            DivZ = grid.CellSize.Z,
            DivW = 1f,
            MaxX = grid.MaxX,
            MaxY = grid.MaxY,
            MaxZ = grid.MaxZ,
            Flag = 1,
            TypesCount = BlockTypes,
            RadixSize = sizeof(short) + BlockTypes,
            // Saving puts the real offset here. Zero would mean that the group has no materials.
            MaterialOffset = 1
        };
        geometry.GeomGroups.Add(group);
        geometry.GroupMaterialData.Add(group, surfaces.ToHeader());
        geometry.GeomGroupBlocks.Add(group, blocks.Select(block => block.Block).ToList());
        geometry.GeomBlocks.InsertRange(0, geometry.GeomGroupBlocks[group]);
        for (var index = 0; index < blocks.Count; index++)
        {
            // Saving tells blocks apart by their offsets, so these only have to differ.
            var block = blocks[index].Block;
            block.FaceOffset = checked(index * 2 + 1);
            block.VertexOffset = checked(index * 2 + 2);
            foreach (var record in blocks[index].Records)
            {
                record.Offset += block.FaceOffset;
            }
            geometry.BlockFaceData.Add(block, blocks[index].Records);
            geometry.BlockVertexData.Add(block, blocks[index].Header);
        }
        geometry.GroupRadixData.Add(group, []);
        GeoRadixBuilder.Rebuild(geometry, group);
    }

    private static Transform4 ReadNodeTransform(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var matrix))
        {
            var values = matrix.EnumerateArray().Select(value => value.GetSingle()).ToArray();
            if (values.Length != 16 || values.Any(value => !float.IsFinite(value)))
            {
                throw new InvalidDataException("A glTF node has an invalid transform matrix.");
            }
            return new Transform4(values);
        }

        var translation = ReadVector(node, "translation", [0f, 0f, 0f]);
        var rotation = ReadVector(node, "rotation", [0f, 0f, 0f, 1f]);
        var scale = ReadVector(node, "scale", [1f, 1f, 1f]);
        return Transform4.FromTrs(translation, rotation, scale);

        static float[] ReadVector(JsonElement source, string property, float[] fallback)
        {
            if (!source.TryGetProperty(property, out var value))
            {
                return fallback;
            }
            var result = value.EnumerateArray().Select(component => component.GetSingle()).ToArray();
            if (result.Length != fallback.Length || result.Any(component => !float.IsFinite(component)))
            {
                throw new InvalidDataException($"A glTF node has an invalid {property} transform.");
            }
            return result;
        }
    }

    private static byte[] BuildEmptyGeomTemplate(Endianness endianness)
    {
        const int groupOffset = 0x80;
        const int radixOffset = 0xC0;
        const int refsOffset = 0xD0;
        const int tailOffset = 0x140;
        using var output = new MemoryStream(new byte[tailOffset], writable: true);
        using var writer = new EndianBinaryWriter(output, endianness, leaveOpen: true);
        writer.Write(1u);
        writer.Write((uint)tailOffset);
        writer.Write(5);
        writer.Write(0);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(1f);
        WriteChunk(GeoChunkType.GROUPS, refsOffset - groupOffset, groupOffset);
        WriteChunk(GeoChunkType.REFS, tailOffset - refsOffset, refsOffset);
        WriteChunk(GeoChunkType.UNKOWN, 0, tailOffset);
        WriteChunk(GeoChunkType.PROPS, 0, tailOffset);
        WriteChunk(GeoChunkType.ROUTES, 0, tailOffset);
        writer.Write(new byte[8]);
        writer.Write(0u);
        writer.Write(new byte[0x18]);

        output.Position = groupOffset;
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0);
        writer.Write(100f);
        writer.Write(100f);
        writer.Write(100f);
        writer.Write(1f);
        writer.Write(1);
        writer.Write(1);
        writer.Write(1);
        writer.Write(0x10);
        writer.Write(1);
        writer.Write((short)1);
        writer.Write((short)0x10);
        writer.Write(radixOffset);
        writer.Write(refsOffset);

        output.Position = radixOffset;
        writer.Write((short)0x7FFF);
        writer.Write((byte)0xFF);
        writer.Write(new byte[13]);
        writer.Flush();
        return output.ToArray();

        void WriteChunk(GeoChunkType type, int size, int offset)
        {
            writer.Write((ushort)type);
            writer.Write((ushort)0);
            writer.Write(size);
            writer.Write(offset);
        }
    }

    private readonly record struct NewGeomGrid(
        Vector3 Base,
        Vector3 CellSize,
        int MaxX,
        int MaxY,
        int MaxZ)
    {
        public (int X, int Y, int Z) GetCell(Vector3 position) => (
            Math.Clamp((int)MathF.Floor((position.X - Base.X) / CellSize.X), 0, MaxX - 1),
            Math.Clamp((int)MathF.Floor((position.Y - Base.Y) / CellSize.Y), 0, MaxY - 1),
            Math.Clamp((int)MathF.Floor((position.Z - Base.Z) / CellSize.Z), 0, MaxZ - 1));

        public Vector3 GetCellBase((int X, int Y, int Z) cell) =>
            Base + new Vector3(cell.X, cell.Y, cell.Z) * CellSize;
    }

    private readonly record struct Transform4(float[] Values)
    {
        public static Transform4 Identity { get; } = new(
        [
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0,
            0, 0, 0, 1
        ]);

        public Vector3 TransformPoint(Vector3 point)
        {
            var x = Values[0] * point.X + Values[4] * point.Y + Values[8] * point.Z + Values[12];
            var y = Values[1] * point.X + Values[5] * point.Y + Values[9] * point.Z + Values[13];
            var z = Values[2] * point.X + Values[6] * point.Y + Values[10] * point.Z + Values[14];
            var w = Values[3] * point.X + Values[7] * point.Y + Values[11] * point.Z + Values[15];
            return w == 0f || w == 1f ? new Vector3(x, y, z) : new Vector3(x / w, y / w, z / w);
        }

        public static Transform4 Multiply(Transform4 left, Transform4 right)
        {
            var result = new float[16];
            for (var column = 0; column < 4; column++)
            {
                for (var row = 0; row < 4; row++)
                {
                    for (var inner = 0; inner < 4; inner++)
                    {
                        result[column * 4 + row] +=
                            left.Values[inner * 4 + row] * right.Values[column * 4 + inner];
                    }
                }
            }
            return new Transform4(result);
        }

        public static Transform4 FromTrs(float[] translation, float[] rotation, float[] scale)
        {
            var x = rotation[0];
            var y = rotation[1];
            var z = rotation[2];
            var w = rotation[3];
            var length = MathF.Sqrt(x * x + y * y + z * z + w * w);
            if (!(length > 0))
            {
                throw new InvalidDataException("A glTF node has a zero-length rotation quaternion.");
            }
            x /= length;
            y /= length;
            z /= length;
            w /= length;
            return new Transform4(
            [
                (1 - 2 * (y * y + z * z)) * scale[0],
                (2 * (x * y + z * w)) * scale[0],
                (2 * (x * z - y * w)) * scale[0],
                0,
                (2 * (x * y - z * w)) * scale[1],
                (1 - 2 * (x * x + z * z)) * scale[1],
                (2 * (y * z + x * w)) * scale[1],
                0,
                (2 * (x * z + y * w)) * scale[2],
                (2 * (y * z - x * w)) * scale[2],
                (1 - 2 * (x * x + y * y)) * scale[2],
                0,
                translation[0], translation[1], translation[2], 1
            ]);
        }
    }
}
