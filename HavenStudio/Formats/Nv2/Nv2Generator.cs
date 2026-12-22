using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Extensions;
using HavenStudio.Navigation;

namespace HavenStudio.Formats.Nv2;

/// <summary>
/// Defaults for generated NV2 navigation containers. The structure mirrors the
/// layout is verified.
/// </summary>
/// one-block-per-cell spatial tree and the route tables.
/// </summary>
public sealed record Nv2GenerateOptions
{
    public Endianness Endianness { get; init; } = Endianness.Big;
    /// <summary>Version 0x050B for big-endian, 0x050C for little-endian unless set.</summary>
    public ushort? Version { get; init; } = null;
    /// <summary>Header flags 0x1008 for big-endian, 0 for little-endian unless set.</summary>
    public ushort? HeaderFlags { get; init; } = null;
    public uint RootGroupId { get; init; } = 0x10000000;
    public uint ContainerGroupId { get; init; } = 0x20000000;
    public uint BspGroupId { get; init; } = 0x30000000;
    public float PortalHalfWidth { get; init; } = 500;
    public float PortalHeight { get; init; } = 1500;
    /// <summary>16-bit marker stored where two route nodes share no direct link; authored stages use 40448.</summary>
    public ushort DtblSentinel { get; init; } = 40448;
}

/// <summary>
/// Builds an NV2 container for a generated navigation graph: one cell per node,
/// portals for every kept link, an axis-aligned median-split BSP, and the DTBL
/// direct-link route costs (a sentinel word marks pairs without a direct link).
/// SBLK/SAFT safety blocks are omitted until their layout is verified.
/// </summary>
public static class Nv2Generator
{
    private const int FileHeaderSize = 0x10;
    private const int ChunkHeaderSize = 0x10;
    private const int GroupHeaderSize = 0x30;
    private const int RouteRecordSize = 0x18;
    private const int BspHeaderSize = 0x14;
    private const int BspRecordSize = 0x18;
    private const int BlockHeaderSize = 0x0C;
    private const int PortalRecordSize = 0x2C;

    private const uint ContainerRouteFlags = 0x00210000;
    private const uint BspRouteFlags = 0x08010000;

    public static byte[] Generate(NavGraph graph, Nv2GenerateOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        Nv2GenerateOptions opts = options ?? new Nv2GenerateOptions();
        int count = graph.Nodes.Length;
        if (count < 2 || count > 256)
        {
            throw new InvalidDataException($"NV2 generation requires 2-256 cells, got {count}.");
        }

        ushort version = opts.Version ?? (ushort)(opts.Endianness == Endianness.Big ? 0x050B : 0x050C);
        ushort headerFlags = opts.HeaderFlags ?? (ushort)(opts.Endianness == Endianness.Big ? 0x1008 : 0);
        if ((version & 0xFF00) != 0x0500)
        {
            throw new ArgumentException($"NV2 version 0x{version:X4} is not a version-5 container.", nameof(options));
        }

        long pairCount = (long)count * (count - 1) / 2;
        if (graph.PairCosts.Length != pairCount)
        {
            throw new InvalidDataException("Graph pair cost table does not match its node count.");
        }

        // DTBL mirrors the authored route tables: 16-bit direct-link costs between
        // route nodes, not an all-pairs shortest-path table — pairs without a direct
        // link hold the sentinel word (verified on s04a70l10a.nv2: 47% of the pairs
        // carry a cost in a narrow local band, 53% hold the 40448 marker, and no
        // all-pairs shortest-path identity holds). Direct links are short by
        // construction (MaxLinkCells), so 16 bits suffice.
        var direct = new int[count * count];
        foreach (var edge in graph.LinkCandidates)
        {
            if (edge.A < 0 || edge.A >= count || edge.B < 0 || edge.B >= count || edge.A == edge.B ||
                edge.Distance <= 0 || edge.Distance > 65535)
            {
                throw new InvalidDataException(
                    $"Route link {edge.A} → {edge.B} cannot be stored in the 16-bit DTBL.");
            }

            direct[edge.A * count + edge.B] = edge.Distance;
            direct[edge.B * count + edge.A] = edge.Distance;
        }

        var portalsByCell = new List<List<(uint Destination, Nv2Vector Position, Nv2Vector Direction)>>(count);
        for (int i = 0; i < count; i++) portalsByCell.Add([]);
        foreach (var edge in graph.Edges)
        {
            if (edge.A < 0 || edge.A >= count || edge.B < 0 || edge.B >= count || edge.A == edge.B)
            {
                throw new InvalidDataException($"Invalid link {edge.A} → {edge.B}.");
            }

            portalsByCell[edge.A].Add(MakePortal(edge.A, edge.B));
            portalsByCell[edge.B].Add(MakePortal(edge.B, edge.A));
        }

        for (int i = 0; i < count; i++)
        {
            portalsByCell[i].Sort((a, b) => a.Destination.CompareTo(b.Destination));
            if (portalsByCell[i].Count > 12)
            {
                throw new InvalidDataException($"Cell {i} has more than 12 portals.");
            }
        }

        var planes = BuildBsp(graph.Nodes);

        // Chunk sizes, innermost first.
        int planeCount = planes.Count;
        int indexOffset = checked(BspHeaderSize + planeCount * BspRecordSize);
        long blockBytes = 0;
        for (int i = 0; i < count; i++)
        {
            blockBytes += checked((long)BlockHeaderSize + (long)portalsByCell[i].Count * PortalRecordSize);
        }

        int bspPayload = Align16(checked(indexOffset + count * 4 + checked((int)blockBytes)));
        int dtblPayload = checked((int)pairCount * 2);
        int rflagPayload = Align16(checked((int)pairCount));
        int rnodPayload = checked(count * 4);
        int ridxPayload = Align16(checked(count * 2));

        int bspnChunk = checked(ChunkHeaderSize + bspPayload);
        int bspGroupPayload = checked(Align16(GroupHeaderSize + RouteRecordSize) + bspnChunk +
            (ChunkHeaderSize + dtblPayload) + (ChunkHeaderSize + rflagPayload) +
            (ChunkHeaderSize + rnodPayload) + (ChunkHeaderSize + ridxPayload));
        int bspGroupChunk = checked(ChunkHeaderSize + bspGroupPayload);
        int containerPayload = checked(Align16(GroupHeaderSize + RouteRecordSize) + bspGroupChunk);
        int containerChunk = checked(ChunkHeaderSize + containerPayload);
        int rootPayload = checked(Align16(GroupHeaderSize) + containerChunk);
        int rootChunk = checked(ChunkHeaderSize + rootPayload);
        int payloadSize = checked(rootChunk);
        var data = new byte[checked(FileHeaderSize + payloadSize)];
        Endianness endian = opts.Endianness;

        WriteUInt16(data, 0, version, endian);
        WriteUInt16(data, 2, headerFlags, endian);
        WriteUInt32(data, 4, (uint)payloadSize, endian);

        // Root group: no routes, one nested container.
        int root = FileHeaderSize;
        WriteChunkHeader(data, root, "GROP", rootPayload, endian);
        WriteGroupHeader(data, root + ChunkHeaderSize, 0, 0, 0, opts.RootGroupId, 0, endian);

        int container = root + ChunkHeaderSize + Align16(GroupHeaderSize);
        WriteChunkHeader(data, container, "GROP", containerPayload, endian);
        WriteGroupHeader(data, container + ChunkHeaderSize, 1, 0, 0, opts.ContainerGroupId, 1, endian);
        WriteRouteRecord(data, container + ChunkHeaderSize + GroupHeaderSize, ContainerRouteFlags, 0, endian);

        int bspGroup = container + ChunkHeaderSize + Align16(GroupHeaderSize + RouteRecordSize);
        WriteChunkHeader(data, bspGroup, "GROP", bspGroupPayload, endian);
        WriteGroupHeader(data, bspGroup + ChunkHeaderSize, (ushort)count, 2, 0, opts.BspGroupId, 1, endian);
        WriteRouteRecord(data, bspGroup + ChunkHeaderSize + GroupHeaderSize, BspRouteFlags, (ushort)count, endian);

        int childOffset = bspGroup + ChunkHeaderSize + Align16(GroupHeaderSize + RouteRecordSize);

        // BSPN: header, planes, cell block index, packed cell blocks.
        WriteChunkHeader(data, childOffset, "BSPN", bspPayload, endian);
        int bsp = childOffset + ChunkHeaderSize;
        WriteUInt32(data, bsp, 0x00000100, endian);
        WriteUInt32(data, bsp + 4, (uint)planeCount, endian);
        WriteUInt32(data, bsp + 8, (uint)BspHeaderSize, endian);
        WriteUInt32(data, bsp + 0xC, (uint)indexOffset, endian);
        WriteUInt32(data, bsp + 0x10, (uint)(bspPayload - BspHeaderSize), endian);

        for (int i = 0; i < planeCount; i++)
        {
            int offset = checked(bsp + BspHeaderSize + i * BspRecordSize);
            var plane = planes[i];
            WriteUInt16(data, offset, unchecked((ushort)plane.PositiveChild), endian);
            WriteUInt16(data, offset + 2, unchecked((ushort)plane.NegativeChild), endian);
            WriteFloat(data, offset + 4, plane.Normal.X, endian);
            WriteFloat(data, offset + 8, plane.Normal.Y, endian);
            WriteFloat(data, offset + 0xC, plane.Normal.Z, endian);
            WriteFloat(data, offset + 0x10, plane.Distance, endian);
            WriteUInt32(data, offset + 0x14, unchecked((uint)plane.LeafId), endian);
        }

        int indexTable = bsp + indexOffset;
        int blockCursor = checked(indexTable + count * 4);
        for (int cell = 0; cell < count; cell++)
        {
            WriteUInt32(data, indexTable + cell * 4, (uint)(blockCursor - bsp), endian);
            blockCursor += checked(BlockHeaderSize + portalsByCell[cell].Count * PortalRecordSize);
        }

        for (int cell = 0; cell < count; cell++)
        {
            int block = blockCursor - checked(BlockHeaderSize + portalsByCell[cell].Count * PortalRecordSize);
            WriteUInt32(data, block, 0, endian);
            WriteUInt32(data, block + 4, (uint)portalsByCell[cell].Count, endian);
            WriteUInt32(data, block + 8, 0, endian);
            for (int p = 0; p < portalsByCell[cell].Count; p++)
            {
                var portal = portalsByCell[cell][p];
                int offset = checked(block + BlockHeaderSize + p * PortalRecordSize);
                WriteUInt32(data, offset, portal.Destination, endian);
                WriteUInt32(data, offset + 4, 0, endian);
                WriteUInt32(data, offset + 8, 0, endian);
                WriteVector(data, offset + 0xC, portal.Position, endian);
                WriteVector(data, offset + 0x18, portal.Direction, endian);
                WriteFloat(data, offset + 0x24, opts.PortalHalfWidth, endian);
                WriteFloat(data, offset + 0x28, opts.PortalHeight, endian);
            }

            blockCursor = block + checked(BlockHeaderSize + portalsByCell[cell].Count * PortalRecordSize);
        }

        // DTBL, RFLG, RNOD, RIDX.
        int cursor = childOffset + bspnChunk;
        WriteChunkHeader(data, cursor, "DTBL", dtblPayload, endian);
        int pair = 0;
        for (int a = 0; a < count; a++)
        {
            for (int b = a + 1; b < count; b++)
            {
                int cost = direct[a * count + b];
                WriteUInt16(data, checked(cursor + ChunkHeaderSize + pair++ * 2),
                    cost > 0 ? (ushort)cost : opts.DtblSentinel, endian);
            }
        }

        cursor += ChunkHeaderSize + dtblPayload;
        WriteChunkHeader(data, cursor, "RFLG", rflagPayload, endian);

        cursor += ChunkHeaderSize + rflagPayload;
        WriteChunkHeader(data, cursor, "RNOD", rnodPayload, endian);
        for (int i = 0; i < count; i++)
        {
            WriteUInt32(data, checked(cursor + ChunkHeaderSize + i * 4), (uint)i, endian);
        }

        cursor += ChunkHeaderSize + rnodPayload;
        WriteChunkHeader(data, cursor, "RIDX", ridxPayload, endian);
        for (int i = 0; i < count; i++)
        {
            WriteUInt16(data, checked(cursor + ChunkHeaderSize + i * 2), (ushort)i, endian);
        }

        cursor += ChunkHeaderSize + ridxPayload;
        if (cursor != data.Length)
        {
            throw new InvalidOperationException("NV2 layout arithmetic mismatch.");
        }

        _ = Nv2File.Read(new MemoryStream(data, writable: false));
        return data;

        (uint Destination, Nv2Vector Position, Nv2Vector Direction) MakePortal(int from, int to)
        {
            var a = graph.Nodes[from];
            var b = graph.Nodes[to];
            double dx = b.X - a.X, dz = b.Z - a.Z;
            double length = Math.Sqrt(dx * dx + dz * dz);
            var direction = length > 0
                ? new Nv2Vector((float)(dx / length), 0, (float)(dz / length))
                : new Nv2Vector(1, 0, 0);
            var position = new Nv2Vector((a.X + b.X) / 2, (a.FloorY + b.FloorY) / 2, (a.Z + b.Z) / 2);
            return ((uint)to, position, direction);
        }
    }

    private readonly record struct Plane(int PositiveChild, int NegativeChild, Nv2Vector Normal, float Distance, int LeafId);

    /// <summary>
    /// Pre-order axis-aligned median split: the root occupies plane 0, children
    /// always follow their parent, and every leaf keeps a single cell.
    /// </summary>
    private static List<Plane> BuildBsp(NavNode[] nodes)
    {
        var planes = new List<Plane>();
        var all = new int[nodes.Length];
        for (int i = 0; i < all.Length; i++) all[i] = i;
        _ = BuildSubtree(planes, all, nodes);
        if (planes.Count != nodes.Length * 2 - 1)
        {
            throw new InvalidOperationException("BSP plane count mismatch.");
        }

        return planes;
    }

    private static int BuildSubtree(List<Plane> planes, int[] members, NavNode[] nodes)
    {
        int index = planes.Count;
        planes.Add(default);

        if (members.Length == 1)
        {
            planes[index] = new Plane(-1, -1, default, 0, members[0]);
            return index;
        }

        int axis = AxisWithLargestSpread(members, nodes);
        var sorted = (int[])members.Clone();
        Array.Sort(sorted, (a, b) => Coordinate(nodes[a], axis).CompareTo(Coordinate(nodes[b], axis)));

        int lowCount = members.Length / 2;
        var low = new int[lowCount];
        var high = new int[members.Length - lowCount];
        Array.Copy(sorted, 0, low, 0, lowCount);
        Array.Copy(sorted, lowCount, high, 0, members.Length - lowCount);

        double lowMax = Coordinate(nodes[low[lowCount - 1]], axis);
        double highMin = Coordinate(nodes[high[0]], axis);
        double distance = highMin > lowMax ? (lowMax + highMin) / 2 : lowMax + 0.5;

        int positive = BuildSubtree(planes, high, nodes);
        int negative = BuildSubtree(planes, low, nodes);

        var normal = axis switch
        {
            0 => new Nv2Vector(1, 0, 0),
            1 => new Nv2Vector(0, 1, 0),
            _ => new Nv2Vector(0, 0, 1)
        };
        planes[index] = new Plane(positive, negative, normal, (float)distance, -1);
        return index;
    }

    private static int AxisWithLargestSpread(int[] members, NavNode[] nodes)
    {
        double[] min = [double.MaxValue, double.MaxValue, double.MaxValue];
        double[] max = [double.MinValue, double.MinValue, double.MinValue];
        foreach (int member in members)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                double value = Coordinate(nodes[member], axis);
                min[axis] = Math.Min(min[axis], value);
                max[axis] = Math.Max(max[axis], value);
            }
        }

        int best = 0;
        double bestSpread = -1;
        for (int axis = 0; axis < 3; axis++)
        {
            double spread = max[axis] - min[axis];
            if (spread > bestSpread) { bestSpread = spread; best = axis; }
        }

        return best;
    }

    private static double Coordinate(NavNode node, int axis) => axis switch
    {
        0 => node.X,
        1 => node.Y,
        _ => node.Z
    };

    private static void WriteChunkHeader(byte[] data, int offset, string type, int payload, Endianness endianness)
    {
        data[offset] = (byte)type[0];
        data[offset + 1] = (byte)type[1];
        data[offset + 2] = (byte)type[2];
        data[offset + 3] = (byte)type[3];
        WriteUInt32(data, offset + 4, (uint)payload, endianness);
    }

    /// <summary>
    /// GROP header: counts and group identity with zero reserved words; the route
    /// table lives at +0x30. The +0x1C corpus field is unverified, so emitted 0.
    /// </summary>
    private static void WriteGroupHeader(byte[] data, int offset, ushort childCount, ushort childType,
        uint firstNodeId, uint groupId, ushort routeCount, Endianness endianness)
    {
        WriteUInt16(data, offset + 0xC, childCount, endianness);
        WriteUInt16(data, offset + 0xE, childType, endianness);
        WriteUInt32(data, offset + 0x10, firstNodeId, endianness);
        WriteUInt32(data, offset + 0x14, groupId, endianness);
        WriteUInt16(data, offset + 0x20, 0, endianness);
        WriteUInt32(data, offset + 0x24, (uint)GroupHeaderSize, endianness);
        WriteUInt16(data, offset + 0x28, routeCount, endianness);
        WriteUInt32(data, offset + 0x2C, (uint)GroupHeaderSize, endianness);
    }

    private static void WriteRouteRecord(byte[] data, int offset, uint flags, ushort nodeCount, Endianness endianness)
    {
        WriteUInt32(data, offset, flags, endianness);
        WriteUInt16(data, offset + 4, nodeCount, endianness);
        WriteUInt16(data, offset + 6, 0, endianness);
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

    private static void WriteVector(byte[] data, int offset, Nv2Vector vector, Endianness endianness)
    {
        WriteFloat(data, offset, vector.X, endianness);
        WriteFloat(data, offset + 4, vector.Y, endianness);
        WriteFloat(data, offset + 8, vector.Z, endianness);
    }

    private static int Align16(int value) => (value + 0x0F) & ~0x0F;
}
