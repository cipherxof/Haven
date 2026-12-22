using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Extensions;
using HavenStudio.Formats.Mdn;

namespace HavenStudio.Formats.Platform;

/// <summary>
/// Converts a model between the PS3 and the Arcade version. Besides the byte order they differ in the normals and
/// tangents: the PS3 packs them into 11, 11 and 10 bits, which the Arcade version's graphics API cannot read, so
/// it has them as three floats. <see cref="MdnFile"/> cannot do this, because it does not keep every byte.
/// </summary>
/// <remarks>Follows formats/mdn.py of the stage converter of savemgo.</remarks>
public static class MdnByteOrder
{
    private const int HeaderSize = 0x80;
    private const int BoneSize = 0x50;
    private const int GroupSize = 0x10;
    private const int MeshSize = 0x50;
    private const int FaceSize = 0x10;
    private const int DefinitionSize = 0x30;
    private const int MaterialSize = 0x70;
    private const int TextureSize = 0x20;
    private const int PaletteSize = 0x28;
    private const int MaximumElements = 0x10;

    public static byte[] Swap(byte[] data, Endianness from)
    {
        var source = new SwapMap(data, from);
        if (data.Length < HeaderSize || !data.AsSpan(0, 4).SequenceEqual("MDN "u8) ||
            unchecked((uint)source.PeekS32(0x5C)) != data.Length)
        {
            throw new InvalidDataException("This is not a model of this byte order.");
        }

        // Bone, group, mesh, face, vertex definition, material, texture and palette tables.
        var counts = new int[8];
        var offsets = new int[8];
        for (var index = 0; index < counts.Length; index++)
        {
            counts[index] = source.PeekS32(0x08 + index * 4);
            offsets[index] = source.PeekS32(0x28 + index * 4);
        }
        var (vertexOffset, faceOffset, faceSize) =
            (source.PeekS32(0x48), source.PeekS32(0x50), source.PeekS32(0x54));
        var meshes = counts[2];
        if (counts[4] != meshes)
        {
            throw new InvalidDataException("The model does not have one vertex definition per mesh.");
        }

        // The magic number and the hash of the texture list are the same in both games.
        source.Words(0x08, (HeaderSize - 0x08) / 4);
        source.Words(offsets[0], counts[0] * (BoneSize / 4));
        source.Words(offsets[1], counts[1] * (GroupSize / 4));
        source.Words(offsets[2], meshes * (MeshSize / 4));
        for (var index = 0; index < counts[3]; index++)
        {
            var at = offsets[3] + index * FaceSize;
            source.Halves(at, 2);
            source.Words(at + 4, 2);
            source.Halves(at + 12, 2);
        }
        for (var index = 0; index < meshes; index++)
        {
            source.Words(offsets[4] + index * DefinitionSize + 4, 3);
        }
        for (var index = 0; index < counts[5]; index++)
        {
            var at = offsets[5] + index * MaterialSize;
            source.Words(at, 12);
            source.Halves(at + 0x30, 32);
        }
        for (var index = 0; index < counts[6]; index++)
        {
            source.Words(offsets[6] + index * TextureSize, 4);
        }
        for (var index = 0; index < counts[7]; index++)
        {
            source.Halves(offsets[7] + index * PaletteSize, 4);
        }

        if (vertexOffset < HeaderSize || vertexOffset > data.Length || faceOffset < 0 || faceSize < 0 ||
            faceOffset > data.Length - faceSize)
        {
            throw new InvalidDataException("The model has a buffer outside the file.");
        }
        var head = source.Swapped()[..vertexOffset];
        var toBig = from == Endianness.Little;
        var vertices = new MemoryStream();
        for (var index = 0; index < meshes; index++)
        {
            ConvertMesh(source, data, head, toBig,
                offsets[4] + index * DefinitionSize,
                source.PeekS32(offsets[2] + index * MeshSize + 0x18),
                vertexOffset, vertices);
        }

        var faces = data.AsSpan(faceOffset, faceSize).ToArray();
        for (var at = 0; at + 1 < faces.Length; at += 2)
        {
            faces.AsSpan(at, 2).Reverse();
        }

        var newFaceOffset = head.Length + (int)vertices.Length;
        WriteU32(head, 0x48, vertexOffset, toBig);
        WriteU32(head, 0x4C, (int)vertices.Length, toBig);
        WriteU32(head, 0x50, newFaceOffset, toBig);
        WriteU32(head, 0x54, faces.Length, toBig);
        WriteU32(head, 0x5C, newFaceOffset + faces.Length, toBig);
        return [.. head, .. vertices.ToArray(), .. faces];
    }

    /// <summary>Writes the vertices of one mesh with their new formats, and its definition into the head.</summary>
    private static void ConvertMesh(
        SwapMap source, byte[] data, byte[] head, bool toBig,
        int definition, int vertexCount, int vertexOffset, MemoryStream vertices)
    {
        var count = source.PeekS32(definition + 4);
        var size = source.PeekS32(definition + 8);
        var start = vertexOffset + source.PeekS32(definition + 12);
        if (count is < 0 or > MaximumElements)
        {
            throw new InvalidDataException($"A mesh has {count} vertex elements.");
        }
        if (vertexCount < 0 || size < 0 || start < 0 || start + (long)vertexCount * size > data.Length)
        {
            throw new InvalidDataException("A mesh has vertices outside the file.");
        }

        // Elements at the same place in a vertex share their data.
        var places = new Dictionary<byte, int>();
        var elements = new List<(int From, int To, int Old, int New)>();
        var newSize = 0;
        for (var index = 0; index < count; index++)
        {
            var (format, type) = (data[definition + 0x10 + index] >> 4, data[definition + 0x10 + index] & 0xF);
            var old = data[definition + 0x20 + index];
            if (old + SizeOf(format) > size)
            {
                throw new InvalidDataException("A vertex element does not fit into its vertex.");
            }
            var newFormat = toBig
                ? format == MdnVertexBuffer.FormatFloat &&
                  type is MdnVertexBuffer.TypeNormals or MdnVertexBuffer.TypeTangents
                    ? MdnVertexBuffer.FormatDecTri
                    : format
                : format == MdnVertexBuffer.FormatDecTri ? MdnVertexBuffer.FormatFloat : format;
            if (!places.TryGetValue(old, out var place))
            {
                place = newSize;
                places.Add(old, place);
                elements.Add((format, newFormat, old, place));
                newSize += SizeOf(newFormat);
            }
            head[definition + 0x10 + index] = (byte)(newFormat << 4 | type);
            head[definition + 0x20 + index] = checked((byte)place);
        }
        WriteU32(head, definition + 8, newSize, toBig);
        WriteU32(head, definition + 12, (int)vertices.Length, toBig);

        var mesh = new byte[checked(vertexCount * newSize)];
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            foreach (var (format, newFormat, old, place) in elements)
            {
                var input = data.AsSpan(start + vertex * size + old, SizeOf(format));
                var output = mesh.AsSpan(vertex * newSize + place, SizeOf(newFormat));
                switch (format, newFormat)
                {
                    case (MdnVertexBuffer.FormatDecTri, MdnVertexBuffer.FormatFloat):
                        Unpack(BinaryPrimitives.ReadUInt32BigEndian(input), output);
                        break;
                    case (MdnVertexBuffer.FormatFloat, MdnVertexBuffer.FormatDecTri):
                        BinaryPrimitives.WriteUInt32BigEndian(output, Pack(
                            BinaryPrimitives.ReadSingleLittleEndian(input),
                            BinaryPrimitives.ReadSingleLittleEndian(input[4..]),
                            BinaryPrimitives.ReadSingleLittleEndian(input[8..])));
                        break;
                    case (MdnVertexBuffer.FormatByte8 or MdnVertexBuffer.FormatByte9, _):
                        input.CopyTo(output);
                        break;
                    default:
                        // Floats and half floats.
                        var width = format == MdnVertexBuffer.FormatHalfFloat ? 2 : 4;
                        input.CopyTo(output);
                        for (var at = 0; at < output.Length; at += width)
                        {
                            output.Slice(at, width).Reverse();
                        }
                        break;
                }
            }
        }
        vertices.Write(mesh);
        vertices.Write(new byte[(16 - (int)(vertices.Length % 16)) % 16]);
    }

    private static int SizeOf(int format) => format switch
    {
        MdnVertexBuffer.FormatFloat => 12,
        MdnVertexBuffer.FormatHalfFloat or MdnVertexBuffer.FormatByte8 or MdnVertexBuffer.FormatByte9 or
            MdnVertexBuffer.FormatDecTri => 4,
        _ => throw new InvalidDataException($"A mesh has the unknown vertex format 0x{format:X}.")
    };

    /// <summary>Writes a packed normal as three floats of length one in the Arcade version's byte order.</summary>
    private static void Unpack(uint packed, Span<byte> output)
    {
        var value = unchecked((int)packed);
        double x = (value << 21 >> 21) / 1023.0, y = (value << 10 >> 21) / 1023.0, z = (value >> 22) / 511.0;
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (length > 1e-6)
        {
            (x, y, z) = (x / length, y / length, z / length);
        }
        BinaryPrimitives.WriteSingleLittleEndian(output, (float)x);
        BinaryPrimitives.WriteSingleLittleEndian(output[4..], (float)y);
        BinaryPrimitives.WriteSingleLittleEndian(output[8..], (float)z);
    }

    private static uint Pack(float x, float y, float z)
    {
        static uint Bits(float value, int maximum, int mask) =>
            unchecked((uint)(int)MathF.Round(Math.Clamp(value, -1f, 1f) * maximum) & (uint)mask);
        return Bits(x, 1023, 0x7FF) | Bits(y, 1023, 0x7FF) << 11 | Bits(z, 511, 0x3FF) << 22;
    }

    private static void WriteU32(byte[] data, int offset, int value, bool isBig)
    {
        if (isBig)
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);
        }
    }
}
