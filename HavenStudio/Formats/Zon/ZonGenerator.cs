using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Extensions;
using HavenStudio.Navigation;

namespace HavenStudio.Formats.Zon;

/// <summary>Defaults for generated ZON movement graphs.</summary>
public sealed record ZonGenerateOptions
{
    public Endianness Endianness { get; init; } = Endianness.Big;
    public uint Version { get; init; } = ZonFile.Mgs4Version;
    public int ZoneId { get; init; } = 0;
    /// <summary>Zone name hash; generated graphs use the 0x4E3447 graph identifier.</summary>
    public int ZoneHash { get; init; } = 0x4E3447;
    /// <summary>Per-node name hash base; node i hashes to base + i.</summary>
    public int NodeHashBase { get; init; } = 0x470000;
    /// <summary>Authored node size, written identically to every node.</summary>
    public (float X, float Y, float Z) NodeSize { get; init; } = (500, 500, 500);
}

/// <summary>
/// Writes a fresh single-zone ZON movement graph from a generated navigation graph:
/// 16-byte header, one 0x14 zone record, 0x84 nodes, then the complete pair cost table.
/// </summary>
public static class ZonGenerator
{
    private const int HeaderSize = 0x10;
    private const int ZoneSize = 0x14;
    private const int NodeSize = 0x84;
    private const int LinkCount = 12;

    public static byte[] Generate(NavGraph graph, ZonGenerateOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ZonGenerateOptions opts = options ?? new ZonGenerateOptions();
        int count = graph.Nodes.Length;
        if (count < 2 || count > 256)
        {
            throw new InvalidDataException($"ZON generation requires 2-256 nodes, got {count}.");
        }

        long pairCount = (long)count * (count - 1) / 2;
        if (graph.PairCosts.Length != pairCount)
        {
            throw new InvalidDataException("Graph pair cost table does not match its node count.");
        }

        for (int i = 0; i < count; i++)
        {
            if (graph.LinkCountForNode(i) > LinkCount)
            {
                throw new InvalidDataException($"Node {i} has more than {LinkCount} links.");
            }
        }

        var buckets = new List<(byte Target, int Distance)>[count];
        for (int i = 0; i < count; i++) buckets[i] = [];
        foreach (var edge in graph.Edges)
        {
            if (edge.A < 0 || edge.A >= count || edge.B < 0 || edge.B >= count || edge.A == edge.B ||
                edge.Distance <= 0)
            {
                throw new InvalidDataException($"Invalid link {edge.A} → {edge.B}.");
            }

            buckets[edge.A].Add(((byte)edge.B, edge.Distance));
            buckets[edge.B].Add(((byte)edge.A, edge.Distance));
        }

        for (int i = 0; i < count; i++)
        {
            buckets[i].Sort((a, b) => a.Target.CompareTo(b.Target));
        }

        int nodeOffset = HeaderSize + ZoneSize;
        int mapOffset = checked(nodeOffset + count * NodeSize);
        int size = checked(mapOffset + (int)pairCount * 4);
        var data = new byte[size];

        WriteUInt32(data, 0, opts.Version, opts.Endianness);
        WriteUInt32(data, 4, (uint)size, opts.Endianness);
        WriteUInt32(data, 8, 1, opts.Endianness);
        WriteUInt32(data, 12, (uint)HeaderSize, opts.Endianness);

        WriteUInt32(data, HeaderSize, (uint)opts.ZoneId, opts.Endianness);
        WriteUInt32(data, HeaderSize + 4, unchecked((uint)opts.ZoneHash), opts.Endianness);
        WriteUInt16(data, HeaderSize + 8, (ushort)count, opts.Endianness);
        WriteUInt16(data, HeaderSize + 10, (ushort)pairCount, opts.Endianness);
        WriteUInt32(data, HeaderSize + 12, (uint)mapOffset, opts.Endianness);
        WriteUInt32(data, HeaderSize + 16, (uint)nodeOffset, opts.Endianness);

        for (int i = 0; i < count; i++)
        {
            int offset = checked(nodeOffset + i * NodeSize);
            WriteUInt16(data, offset, (ushort)i, opts.Endianness);
            data[offset + 2] = unchecked((byte)opts.ZoneId);
            data[offset + 3] = (byte)buckets[i].Count;
            WriteUInt32(data, offset + 4, unchecked((uint)(opts.NodeHashBase + i)), opts.Endianness);
            WriteUInt32(data, offset + 8, 0, opts.Endianness);

            for (int l = 0; l < buckets[i].Count; l++)
            {
                int link = checked(offset + 12 + l * 8);
                data[link] = buckets[i][l].Target;
                data[link + 1] = 0;
                WriteUInt16(data, link + 2, 0, opts.Endianness);
                WriteUInt32(data, link + 4, (uint)unchecked((int)buckets[i][l].Distance), opts.Endianness);
            }

            var node = graph.Nodes[i];
            WriteFloat(data, offset + 0x6C, node.X, opts.Endianness);
            WriteFloat(data, offset + 0x70, node.Y, opts.Endianness);
            WriteFloat(data, offset + 0x74, node.Z, opts.Endianness);
            WriteFloat(data, offset + 0x78, opts.NodeSize.X, opts.Endianness);
            WriteFloat(data, offset + 0x7C, opts.NodeSize.Y, opts.Endianness);
            WriteFloat(data, offset + 0x80, opts.NodeSize.Z, opts.Endianness);
        }

        int cost = mapOffset;
        foreach (long value in graph.PairCosts)
        {
            if (value <= 0 || value > int.MaxValue)
            {
                throw new InvalidDataException($"Pair cost {value} is outside the ZON cost range.");
            }

            WriteUInt32(data, cost, (uint)(int)value, opts.Endianness);
            cost += 4;
        }

        _ = ZonFile.Read(new MemoryStream(data, writable: false));
        return data;
    }

    private static void WriteUInt16(byte[] data, int offset, ushort value, Endianness endianness)
    {
        if (endianness == Endianness.Big) BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset, 2), value);
        else BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset, 2), value);
    }

    private static void WriteUInt32(byte[] data, int offset, uint value, Endianness endianness)
    {
        if (endianness == Endianness.Big) BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset, 4), value);
        else BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), value);
    }

    private static void WriteFloat(byte[] data, int offset, float value, Endianness endianness)
    {
        WriteUInt32(data, offset, BitConverter.SingleToUInt32Bits(value), endianness);
    }
}
