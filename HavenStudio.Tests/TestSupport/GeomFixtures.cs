using HavenStudio.Extensions;
using HavenStudio.Formats.Geo;
using HavenStudio.Tests.Formats;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Builds small GEOMs in the layout of the game.</summary>
internal static class GeomFixtures
{
    private const int GroupOffset = 0x80;
    private const int RadixOffset = 0xC0;
    private const int GroupBlockOffset = 0xD0;
    private const int GroupDataOffset = 0xF0;
    private const int PartSize = 0x30;
    private const int FieldSize = 0x40;

    /// <summary>
    /// A GEOM with collision meshes of two blocks each. Its static collision uses the last mesh, and a further block
    /// is found through the table behind the list of meshes.
    /// </summary>
    public static byte[] Build(Endianness endianness, params uint[] meshes) => Build(endianness, hasField: false, meshes);

    /// <summary>The same with two parts in every block of a mesh, which are the children of a field.</summary>
    public static byte[] BuildWithFields(Endianness endianness, params uint[] meshes) => Build(endianness, hasField: true, meshes);

    private static byte[] Build(Endianness endianness, bool hasField, uint[] meshes)
    {
        using var stream = new MemoryStream();
        using var writer = new EndianBinaryWriter(stream, endianness, leaveOpen: true);
        stream.SetLength(GroupDataOffset);

        // The group has one block with one primitive, which is patched once the offsets of the meshes are known.
        stream.Position = GroupDataOffset;
        WriteFaceHeader(writer, type: 5);
        var user = stream.Position;
        writer.Write(new byte[0x70]);
        var groupVertices = (int)stream.Position;
        new GeoVertexHeader([new Vector4(10, 20, 30, 1), Vector4.UnitX]).WriteTo(writer);
        var references = (int)stream.Position;
        stream.Position = GroupBlockOffset;
        WriteBlock(writer, 0x01, (ushort)(references - GroupDataOffset), GroupDataOffset, groupVertices, 0);

        var list = references + (meshes.Length + 1) * 0x70;
        var offsets = meshes.Select((_, index) => list + index * 0x60).ToArray();
        var end = list + meshes.Length * 0x60;
        for (var index = 0; index < meshes.Length; index++)
        {
            stream.Position = references + index * 0x70;
            WriteReference(writer, meshes[index], offsets[index]);
            var material = offsets[index] + 0x40;
            for (var block = 0; block < 2; block++)
            {
                var data = end;
                end = WriteBlockData(writer, data, seed: index * 10 + block, hasField);
                stream.Position = offsets[index] + block * 0x20;
                var isLast = block == 1;
                var flag = !isLast ? 0x10 : index == meshes.Length - 1 ? 0x13 : 0x11;
                WriteBlock(writer, (byte)flag, (ushort)(end - data), data, data + (hasField ? FieldSize + 2 * PartSize : PartSize), material, (byte)(hasField ? 3 : 1));
            }
            stream.Position = material;
            writer.Write(new byte[] { 0, 2, 2, 2 });
            writer.Write(meshes[index] ^ 0xFF);
            writer.Write(0u);
            writer.Write(0x61C291u);
            writer.Write(0u);
        }
        if (meshes.Length > 0)
        {
            stream.Position = user;
            WriteReference(writer, 0x00ABCD, offsets[^1]);
        }

        stream.Position = references + meshes.Length * 0x70 + sizeof(uint);
        writer.Write(end);
        var linked = end;
        end = WriteBlockData(writer, linked + 0x20, seed: 99);
        stream.Position = linked;
        WriteBlock(writer, 0x11, (ushort)(end - linked - 0x20), linked + 0x20, linked + 0x50, 0);

        WriteStart(writer, references, end);
        return stream.ToArray();
    }

    public static GeomFile Load(byte[] data, Endianness endianness) =>
        new(new MemoryStream(data, writable: false), endianness);

    /// <summary>A GEOM without collision meshes for objects, but with markers.</summary>
    public static byte[] BuildWithMarkers(Endianness endianness, params GeoEffect[] markers)
    {
        var geometry = Load(Build(endianness, 0x111111), endianness);
        geometry.GeoEffects.AddRange(markers);
        geometry.GeomChunk6 = GeoEffectChunkBuilder.Capture([], [], endianness).Rebuild(markers);
        return Save(geometry, endianness);
    }

    /// <summary>The same with ground of 20 metres for players, at the height 0, which reaches into nine cells of the grid.</summary>
    public static byte[] BuildWithGround(Endianness endianness, params uint[] meshes)
    {
        var geometry = Load(Build(endianness, meshes), endianness);
        using var gltf = CollisionCompilerTests.BuildGltf(new CollisionCompilerTests.Mesh(
            "ground",
            "attr_0x20A000034 SAND_A CLBR",
            [(-10_000, 0, -10_000), (-10_000, 0, 10_000), (10_000, 0, 10_000), (10_000, 0, -10_000)],
            [0, 1, 2, 0, 2, 3]));
        GeomMeshExchange.ReplaceCollision(geometry, gltf);
        return Save(geometry, endianness);
    }

    /// <param name="index">Tells which values the marker has: 2 is only a position, 4098 also a rotation.</param>
    public static GeoEffect Marker(uint name, int index, Vector3 position, params GeoEffect[] children)
    {
        var marker = new GeoEffect
        {
            Name = (int)name, Index = index, X = position.X, Y = position.Y, Z = position.Z, W = 1
        };
        marker.Children.AddRange(children);
        return marker;
    }

    public static byte[] Save(GeomFile geometry, Endianness endianness)
    {
        using var stream = new MemoryStream();
        geometry.Save(stream, endianness);
        return stream.ToArray();
    }

    private static void WriteStart(EndianBinaryWriter writer, int references, int end)
    {
        writer.BaseStream.Position = 0;
        writer.Write(1u);
        writer.Write((uint)end);
        writer.Write(5);
        writer.Write(0);
        WriteVector(writer, Vector4.UnitW);
        foreach (var (type, size, offset) in new[]
                 {
                     (GeoChunkType.GROUPS, references - GroupOffset, GroupOffset),
                     (GeoChunkType.REFS, end - references, references),
                     (GeoChunkType.UNKOWN, 0, end), (GeoChunkType.PROPS, 0, end), (GeoChunkType.ROUTES, 0, end)
                 })
        {
            writer.Write((ushort)type);
            writer.Write((ushort)0);
            writer.Write(size);
            writer.Write(offset);
        }
        writer.Write(new byte[] { 8, 0, 0, 0 });
        writer.Write(0);
        writer.Write(0x01020304u);
        writer.Write(new byte[0x18]);

        new GeoGroup
        {
            DivX = 100, DivY = 100, DivZ = 100, DivW = 1, MaxX = 1, MaxY = 1, MaxZ = 1, HeadSize = 0x30, Flag = 1,
            TypesCount = 1, RadixSize = 0x10, DataOffset = RadixOffset, BlockOffset = GroupBlockOffset
        }.WriteTo(writer);
    }

    /// <summary>One polygon and its corners, or a field with two. Returns the offset behind them.</summary>
    private static int WriteBlockData(EndianBinaryWriter writer, int offset, int seed, bool hasField = false)
    {
        writer.BaseStream.Position = offset;
        if (hasField)
        {
            WriteFaceHeader(writer, type: 4, child: FieldSize / 0x10);
            writer.Write(new byte[0x20]);
            WritePolygon(next: PartSize / 0x10);
        }
        WritePolygon(next: 0);
        new GeoVertexHeader(
        [
            new Vector4(seed, 0, 0, 1), Vector4.UnitY, Vector4.Zero, new Vector4(100, 0, 0, 0),
            new Vector4(100, 0, 100, 0), new Vector4(0, 0, 100, 0)
        ]).WriteTo(writer);
        return (int)writer.BaseStream.Position;

        void WritePolygon(int next)
        {
            WriteFaceHeader(writer, type: 2, next);
            writer.Write(new byte[] { 0, 1, 2, 3, 0, 0, 0, 0 });
            writer.Write(new byte[8]);
        }
    }

    private static void WriteFaceHeader(EndianBinaryWriter writer, uint type, int next = 0, int child = 0)
    {
        writer.Write(1u << 24 | type);
        writer.Write(next);
        writer.Write(0);
        writer.Write(child);
        writer.Write(0x10203040u);
        writer.Write(0);
        writer.Write(GeoCollisionAttributes.Bullet);
    }

    private static void WriteBlock(EndianBinaryWriter writer, byte flag, ushort size, int faces, int vertices, int material, byte count = 1) =>
        new GeoBlock
        {
            Flag = flag, GeomCount = count, Size = size, Free = ushort.MaxValue, FaceOffset = faces,
            VertexOffset = vertices, MaterialOffset = material, Attribute = GeoCollisionAttributes.Bullet
        }.WriteTo(writer);

    private static void WriteReference(EndianBinaryWriter writer, uint hash, int offset)
    {
        WriteVector(writer, new Vector4(100, 0, 100, 0));
        writer.BaseStream.Position -= sizeof(ushort);
        writer.Write((ushort)2);
        WriteVector(writer, Vector4.Zero);
        writer.Write(Matrix4.Identity);
        writer.Write(GeoCollisionAttributes.Bullet);
        writer.Write(offset);
        writer.Write(hash);
    }

    private static void WriteVector(EndianBinaryWriter writer, Vector4 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
        writer.Write(value.W);
    }
}
