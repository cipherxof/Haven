using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Zon;

/// <summary>
/// Reads the offset-based ZON navigation format without relocating it and can
/// rewrite every typed numeric field for the other byte order.
/// </summary>
public sealed class ZonFile
{
    public const uint ArcadeVersion = 0x00030D40;
    public const uint Mgs4Version = 0x00030D41;

    private const int HeaderSize = 0x10;
    private const int ZoneSize = 0x14;
    private const int NodeSize = 0x84;
    private const int LinkCount = 12;
    private const int LinkSize = 8;

    private readonly byte[] _source;
    private readonly SwapField[] _swapFields;

    private ZonFile(
        byte[] source,
        Endianness endianness,
        uint version,
        uint declaredSize,
        IReadOnlyList<ZonZone> zones,
        SwapField[] swapFields)
    {
        _source = source;
        Endianness = endianness;
        Version = version;
        DeclaredSize = declaredSize;
        Zones = zones;
        _swapFields = swapFields;
    }

    public Endianness Endianness { get; }
    public uint Version { get; }
    public uint DeclaredSize { get; }
    public IReadOnlyList<ZonZone> Zones { get; }

    public static ZonFile Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        byte[] source = copy.ToArray();
        if (source.Length < HeaderSize)
        {
            throw new InvalidDataException("ZON file is smaller than its 16-byte header.");
        }

        Endianness endianness = DetectEndianness(source);
        var parser = new Parser(source, endianness);
        try { return parser.Parse(); }
        catch (OverflowException exception) { throw new InvalidDataException("ZON count/offset arithmetic exceeds the supported file range.", exception); }
    }

    public byte[] ToArray(Endianness targetEndianness, uint? targetVersion = null)
    {
        uint outputVersion = targetVersion ?? Version;
        byte[] result = (byte[])_source.Clone();

        if (targetEndianness != Endianness)
        {
            foreach (SwapField field in _swapFields)
            {
                result.AsSpan(field.Offset, field.Width).Reverse();
            }
        }

        WriteUInt32(result, 0, outputVersion, targetEndianness);
        return result;
    }

    public void Write(Stream stream, Endianness targetEndianness, uint? targetVersion = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Write(ToArray(targetEndianness, targetVersion));
    }

    private static Endianness DetectEndianness(ReadOnlySpan<byte> source)
    {
        uint little = BinaryPrimitives.ReadUInt32LittleEndian(source);
        uint big = BinaryPrimitives.ReadUInt32BigEndian(source);

        if (little is ArcadeVersion or Mgs4Version)
        {
            return Endianness.Little;
        }

        if (big is ArcadeVersion or Mgs4Version)
        {
            return Endianness.Big;
        }

        throw new InvalidDataException(
            $"Unsupported ZON version (little-endian 0x{little:X8}, big-endian 0x{big:X8}).");
    }

    private static void WriteUInt32(Span<byte> destination, int offset, uint value, Endianness endianness)
    {
        if (endianness == Endianness.Big)
        {
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(offset, 4), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(offset, 4), value);
        }
    }

    private readonly record struct SwapField(int Offset, int Width);

    private sealed class Parser
    {
        private readonly byte[] _data;
        private readonly Endianness _endianness;
        private readonly HashSet<SwapField> _swapFields = [];
        private int _logicalSize;

        public Parser(byte[] data, Endianness endianness)
        {
            _data = data;
            _endianness = endianness;
        }

        public ZonFile Parse()
        {
            uint version = ReadUInt32(0);
            uint declaredSize = ReadUInt32(4);
            uint zoneCount = ReadUInt32(8);
            uint zonesOffset = ReadUInt32(12);
            AddSwap(0, 4);
            AddSwap(4, 4);
            AddSwap(8, 4);
            AddSwap(12, 4);

            ValidateDeclaredSize(declaredSize);
            _logicalSize = checked((int)declaredSize);

            int zoneTableOffset = CheckedOffset(zonesOffset, "zone table");
            int zoneTotal = CheckedMultiply(zoneCount, ZoneSize, "zone table");
            RequireRange(zoneTableOffset, zoneTotal, "zone table");

            var zones = new List<ZonZone>(CheckedCount(zoneCount, "zone count"));
            for (int zoneIndex = 0; zoneIndex < zoneCount; zoneIndex++)
            {
                int offset = checked(zoneTableOffset + zoneIndex * ZoneSize);
                int zoneId = ReadInt32(offset);
                int nameHash = ReadInt32(offset + 4);
                ushort nodeCount = ReadUInt16(offset + 8);
                ushort mapCount = ReadUInt16(offset + 10);
                uint mapOffsetValue = ReadUInt32(offset + 12);
                uint nodeOffsetValue = ReadUInt32(offset + 16);

                AddSwap(offset, 4);
                AddSwap(offset + 4, 4);
                AddSwap(offset + 8, 2);
                AddSwap(offset + 10, 2);
                AddSwap(offset + 12, 4);
                AddSwap(offset + 16, 4);

                int mapOffset = CheckedOffset(mapOffsetValue, $"zone {zoneIndex} map");
                int nodeOffset = CheckedOffset(nodeOffsetValue, $"zone {zoneIndex} nodes");
                RequireRange(mapOffset, checked(mapCount * 4), $"zone {zoneIndex} map");
                RequireRange(nodeOffset, checked(nodeCount * NodeSize), $"zone {zoneIndex} nodes");

                var nodes = new List<ZonNode>(nodeCount);
                for (int nodeIndex = 0; nodeIndex < nodeCount; nodeIndex++)
                {
                    nodes.Add(ParseNode(checked(nodeOffset + nodeIndex * NodeSize), zoneIndex, nodeIndex));
                }

                var mapCosts = new int[mapCount];
                for (int mapIndex = 0; mapIndex < mapCount; mapIndex++)
                {
                    int fieldOffset = checked(mapOffset + mapIndex * 4);
                    mapCosts[mapIndex] = ReadInt32(fieldOffset);
                    AddSwap(fieldOffset, 4);
                }

                zones.Add(new ZonZone(
                    zoneId,
                    nameHash,
                    mapOffsetValue,
                    nodeOffsetValue,
                    nodes,
                    mapCosts));
            }

            return new ZonFile(
                _data,
                _endianness,
                version,
                declaredSize,
                zones,
                [.. _swapFields]);
        }

        private ZonNode ParseNode(int offset, int zoneIndex, int nodeIndex)
        {
            RequireRange(offset, NodeSize, $"zone {zoneIndex} node {nodeIndex}");

            short nodeId = ReadInt16(offset);
            byte zoneId = _data[offset + 2];
            byte activeLinkCount = _data[offset + 3];
            int nameHash = ReadInt32(offset + 4);
            uint flags = ReadUInt32(offset + 8);
            AddSwap(offset, 2);
            AddSwap(offset + 4, 4);
            AddSwap(offset + 8, 4);

            var links = new ZonLink[LinkCount];
            int linksOffset = offset + 12;
            for (int linkIndex = 0; linkIndex < LinkCount; linkIndex++)
            {
                int linkOffset = linksOffset + linkIndex * LinkSize;
                links[linkIndex] = new ZonLink(
                    _data[linkOffset],
                    _data[linkOffset + 1],
                    ReadUInt16(linkOffset + 2),
                    ReadInt32(linkOffset + 4));
                AddSwap(linkOffset + 2, 2);
                AddSwap(linkOffset + 4, 4);
            }

            ZonVector position = ReadVector(offset + 0x6C);
            ZonVector size = ReadVector(offset + 0x78);
            for (int vectorOffset = offset + 0x6C; vectorOffset < offset + NodeSize; vectorOffset += 4)
            {
                AddSwap(vectorOffset, 4);
            }

            return new ZonNode(nodeId, zoneId, activeLinkCount, nameHash, flags, links, position, size);
        }

        private ZonVector ReadVector(int offset) => new(
            BitConverter.Int32BitsToSingle(ReadInt32(offset)),
            BitConverter.Int32BitsToSingle(ReadInt32(offset + 4)),
            BitConverter.Int32BitsToSingle(ReadInt32(offset + 8)));

        private short ReadInt16(int offset) => unchecked((short)ReadUInt16(offset));
        private int ReadInt32(int offset) => unchecked((int)ReadUInt32(offset));

        private ushort ReadUInt16(int offset)
        {
            RequireRange(offset, 2, "16-bit field");
            ReadOnlySpan<byte> span = _data.AsSpan(offset, 2);
            return _endianness == Endianness.Big
                ? BinaryPrimitives.ReadUInt16BigEndian(span)
                : BinaryPrimitives.ReadUInt16LittleEndian(span);
        }

        private uint ReadUInt32(int offset)
        {
            RequireRange(offset, 4, "32-bit field");
            ReadOnlySpan<byte> span = _data.AsSpan(offset, 4);
            return _endianness == Endianness.Big
                ? BinaryPrimitives.ReadUInt32BigEndian(span)
                : BinaryPrimitives.ReadUInt32LittleEndian(span);
        }

        private void AddSwap(int offset, int width) => _swapFields.Add(new SwapField(offset, width));

        private int CheckedOffset(uint value, string name)
        {
            if (value > int.MaxValue)
            {
                throw new InvalidDataException($"ZON {name} offset 0x{value:X8} is too large.");
            }

            return (int)value;
        }

        private static int CheckedCount(uint value, string name)
        {
            if (value > int.MaxValue)
            {
                throw new InvalidDataException($"ZON {name} is too large: {value}.");
            }

            return (int)value;
        }

        private static int CheckedMultiply(uint count, int width, string name)
        {
            try
            {
                return checked((int)count * width);
            }
            catch (OverflowException exception)
            {
                throw new InvalidDataException($"ZON {name} size is too large.", exception);
            }
        }

        private void ValidateDeclaredSize(uint declaredSize)
        {
            if (declaredSize > int.MaxValue)
            {
                throw new InvalidDataException($"ZON declared size is too large: {declaredSize}.");
            }

            int logicalSize = (int)declaredSize;
            if (logicalSize == _data.Length)
            {
                return;
            }

            int alignedSize = checked((logicalSize + 0x0F) & ~0x0F);
            if (logicalSize < HeaderSize || alignedSize != _data.Length)
            {
                throw new InvalidDataException(
                    $"ZON header declares {logicalSize} bytes, but the file contains {_data.Length} bytes.");
            }

            // Alignment bytes are opaque. A no-op save/conversion must retain nonzero padding too.
        }

        private void RequireRange(int offset, int length, string name)
        {
            int limit = _logicalSize == 0 ? _data.Length : _logicalSize;
            if (offset < 0 || length < 0 || offset > limit - length)
            {
                throw new InvalidDataException(
                    $"ZON {name} range 0x{offset:X}-0x{(long)offset + length:X} exceeds the file.");
            }
        }
    }
}

public sealed record ZonZone(
    int ZoneId,
    int NameHash,
    uint MapOffset,
    uint NodeOffset,
    IReadOnlyList<ZonNode> Nodes,
    IReadOnlyList<int> MapCosts);

public sealed record ZonNode(
    short NodeId,
    byte ZoneId,
    byte LinkCount,
    int NameHash,
    uint Flags,
    IReadOnlyList<ZonLink> Links,
    ZonVector Position,
    ZonVector Size);

public readonly record struct ZonLink(byte LinkId, byte Padding, ushort Flags, int Distance);
public readonly record struct ZonVector(float X, float Y, float Z);
