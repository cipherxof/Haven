using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Nv2;

/// <summary>
/// Parser and endian converter for the version-5 NV2 navigation container.
/// FourCC values and byte-oriented payloads are deliberately never reversed.
/// </summary>
public sealed class Nv2File
{
    private const int FileHeaderSize = 0x10;

    private readonly byte[] _source;
    private readonly SwapOperation[] _swapOperations;

    private Nv2File(
        byte[] source,
        Endianness endianness,
        ushort version,
        ushort headerFlags,
        uint declaredPayloadSize,
        uint reserved1,
        uint reserved2,
        IReadOnlyList<Nv2Chunk> chunks,
        IReadOnlyList<string> unknownChunkTypes,
        IReadOnlyList<Nv2BspView> bsps,
        IReadOnlyList<Nv2GroupView> groups,
        SwapOperation[] swapOperations)
    {
        _source = source;
        Endianness = endianness;
        Version = version;
        HeaderFlags = headerFlags;
        DeclaredPayloadSize = declaredPayloadSize;
        Reserved1 = reserved1;
        Reserved2 = reserved2;
        Chunks = chunks;
        UnknownChunkTypes = unknownChunkTypes;
        Bsps = bsps;
        Groups = groups;
        _swapOperations = swapOperations;
    }

    public Endianness Endianness { get; }
    public ushort Version { get; }
    public ushort HeaderFlags { get; }
    public uint DeclaredPayloadSize { get; }
    public uint Reserved1 { get; }
    public uint Reserved2 { get; }
    public IReadOnlyList<Nv2Chunk> Chunks { get; }
    public IReadOnlyList<string> UnknownChunkTypes { get; }

    public IReadOnlyList<Nv2BspView> Bsps { get; }
    public IEnumerable<Nv2Portal> Portals => Bsps.SelectMany(bsp => bsp.Cells).SelectMany(cell => cell.Portals);
    public IReadOnlyList<Nv2GroupView> Groups { get; }
    public bool SupportsPortalGeometry => Version is 0x050A or 0x050C;
    public IEnumerable<Nv2Portal> GeometryPortals => SupportsPortalGeometry
        ? Bsps.Where(bsp => bsp.ChildType == 2).SelectMany(bsp => bsp.Cells).SelectMany(cell => cell.Portals)
        : [];

    public static Nv2File Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        byte[] source = copy.ToArray();
        if (source.Length < FileHeaderSize)
        {
            throw new InvalidDataException("NV2 file is smaller than its 16-byte header.");
        }

        Endianness endianness = DetectEndianness(source);
        try { return new Parser(source, endianness).Parse(); }
        catch (OverflowException exception) { throw new InvalidDataException("NV2 count/offset arithmetic exceeds the supported file range.", exception); }
    }

    public byte[] ToArray(Endianness targetEndianness)
    {
        if (targetEndianness == Endianness)
        {
            return (byte[])_source.Clone();
        }

        if (UnknownChunkTypes.Count != 0)
        {
            throw new InvalidDataException(
                "Cannot safely change NV2 byte order because these chunk types are not understood: " +
                string.Join(", ", UnknownChunkTypes));
        }

        byte[] result = (byte[])_source.Clone();
        foreach (SwapOperation operation in _swapOperations)
        {
            for (int index = 0; index < operation.Count; index++)
            {
                int offset = checked(operation.Offset + index * operation.Stride);
                result.AsSpan(offset, operation.Width).Reverse();
            }
        }

        return result;
    }

    public void Write(Stream stream, Endianness targetEndianness)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Write(ToArray(targetEndianness));
    }

    private static Endianness DetectEndianness(ReadOnlySpan<byte> source)
    {
        ushort littleVersion = BinaryPrimitives.ReadUInt16LittleEndian(source);
        ushort bigVersion = BinaryPrimitives.ReadUInt16BigEndian(source);
        bool littlePlausible = IsVersion5(littleVersion) && HeaderSizeIsPlausible(source, Endianness.Little);
        bool bigPlausible = IsVersion5(bigVersion) && HeaderSizeIsPlausible(source, Endianness.Big);

        return (littlePlausible, bigPlausible) switch
        {
            (true, false) => Endianness.Little,
            (false, true) => Endianness.Big,
            _ => throw new InvalidDataException(
                $"Could not determine NV2 byte order (versions 0x{littleVersion:X4}/0x{bigVersion:X4}).")
        };
    }

    private static bool IsVersion5(ushort version) => (version & 0xFF00) == 0x0500;

    private static bool HeaderSizeIsPlausible(ReadOnlySpan<byte> source, Endianness endianness)
    {
        uint size = endianness == Endianness.Big
            ? BinaryPrimitives.ReadUInt32BigEndian(source.Slice(4, 4))
            : BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(4, 4));
        return size == source.Length - FileHeaderSize;
    }

    private readonly record struct SwapOperation(int Offset, int Width, int Count, int Stride);

    private readonly record struct ChunkContext(ushort ChildCount, ushort ChildType, uint SafetyRecordCount);

    private sealed class Parser
    {
        private const int ChunkHeaderSize = 0x10;
        private const int GroupHeaderSize = 0x30;
        private const int BspHeaderSize = 0x14;
        private const int BspRecordSize = 0x18;
        private const int BspBlockHeaderSize = 0x0C;
        private const int BspBlockRecordSize = 0x2C;
        private const int ExportRecordSize = 0x10;
        private const int RouteRecordSize = 0x18;
        private const int SafetyRecordSize = 0x2C;

        private readonly byte[] _data;
        private readonly Endianness _endianness;
        private readonly List<SwapOperation> _swapOperations = [];
        private readonly HashSet<string> _unknownChunkTypes = new(StringComparer.Ordinal);
        private readonly List<Nv2BspView> _bsps = [];
        private readonly Dictionary<int, GroupInfo> _groupInfo = [];
        private int _depth;

        public Parser(byte[] data, Endianness endianness)
        {
            _data = data;
            _endianness = endianness;
        }

        private sealed class GroupInfo
        {
            public required ushort ChildCount;
            public required ushort ChildType;
            public readonly List<Nv2ExportLink> ExportLinks = [];
            public readonly List<Nv2RouteRecord> Routes = [];
            public uint FirstNodeId;
            public uint GroupId;
        }

        public Nv2File Parse()
        {
            ushort version = ReadUInt16(0);
            ushort headerFlags = ReadUInt16(2);
            uint declaredPayloadSize = ReadUInt32(4);
            uint reserved1 = ReadUInt32(8);
            uint reserved2 = ReadUInt32(12);
            AddSwap(0, 2, 2, 2);
            AddSwap(4, 4, 3, 4);

            if (declaredPayloadSize != _data.Length - FileHeaderSize)
            {
                throw new InvalidDataException(
                    $"NV2 header declares {declaredPayloadSize} payload bytes, but the file contains {_data.Length - FileHeaderSize}.");
            }

            IReadOnlyList<Nv2Chunk> chunks = ParseChunkSequence(
                FileHeaderSize,
                _data.Length,
                default,
                version,
                "file");

            IReadOnlyList<Nv2GroupView> groups = BuildGroupViews(chunks);

            return new Nv2File(
                _data,
                _endianness,
                version,
                headerFlags,
                declaredPayloadSize,
                reserved1,
                reserved2,
                chunks,
                _unknownChunkTypes.OrderBy(type => type, StringComparer.Ordinal).ToArray(),
                [.. _bsps],
                groups,
                [.. _swapOperations]);
        }

        private IReadOnlyList<Nv2GroupView> BuildGroupViews(IReadOnlyList<Nv2Chunk> root)
        {
            var views = new List<Nv2GroupView>();
            foreach (Nv2Chunk chunk in EnumerateGroupChunks(root))
            {
                if (!_groupInfo.TryGetValue(chunk.Offset, out GroupInfo? info))
                {
                    continue;
                }

                var offsets = EnumerateBspnChunks(chunk).ToHashSet();
                var bsps = _bsps.Where(bsp => offsets.Contains(bsp.ChunkOffset) && bsp.ChildType == 2 && ReadUInt16(0) is 0x050A or 0x050C).ToArray();
                Nv2Bounds? bounds = Nv2Geometry.PortalBounds(bsps.SelectMany(bsp => bsp.Cells).SelectMany(cell => cell.Portals));
                views.Add(new Nv2GroupView(
                    chunk,
                    info.ChildCount,
                    info.ChildType,
                    info.FirstNodeId,
                    info.GroupId,
                    bounds,
                    info.ExportLinks, info.Routes));
            }

            return views;
        }

        private static IEnumerable<Nv2Chunk> EnumerateGroupChunks(IReadOnlyList<Nv2Chunk> chunks)
        {
            foreach (Nv2Chunk chunk in chunks)
            {
                if (chunk.Type == "GROP")
                {
                    yield return chunk;
                }

                foreach (Nv2Chunk descendant in EnumerateGroupChunks(chunk.Children))
                {
                    yield return descendant;
                }
            }
        }

        private static IEnumerable<int> EnumerateBspnChunks(Nv2Chunk group)
        {
            foreach (Nv2Chunk chunk in group.Children)
            {
                if (chunk.Type == "BSPN")
                {
                    yield return chunk.Offset;
                }

                foreach (int descendant in EnumerateBspnChunks(chunk))
                {
                    yield return descendant;
                }
            }
        }

        private IReadOnlyList<Nv2Chunk> ParseChunkSequence(
            int start,
            int end,
            ChunkContext context,
            ushort version,
            string owner)
        {
            var chunks = new List<Nv2Chunk>();
            int offset = start;
            while (offset < end)
            {
                int remaining = end - offset;
                if (IsZeroPadding(offset, remaining))
                {
                    break;
                }

                if (remaining < ChunkHeaderSize)
                {
                    throw new InvalidDataException(
                        $"NV2 {owner} has {remaining} non-zero trailing bytes at 0x{offset:X}.");
                }

                Nv2Chunk chunk = ParseChunk(offset, end, context, version);
                chunks.Add(chunk);
                offset = checked(chunk.Offset + ChunkHeaderSize + chunk.PayloadSize);
            }

            return chunks;
        }

        private Nv2Chunk ParseChunk(int offset, int ownerEnd, ChunkContext context, ushort version)
        {
            RequireRange(offset, ChunkHeaderSize, "chunk header");
            string type = Encoding.ASCII.GetString(_data, offset, 4);
            uint payloadSizeValue = ReadUInt32(offset + 4);
            uint reserved1 = ReadUInt32(offset + 8);
            uint reserved2 = ReadUInt32(offset + 12);
            AddSwap(offset + 4, 4, 3, 4);

            int payloadSize = CheckedInt(payloadSizeValue, $"{DisplayType(type)} payload size");
            int payloadOffset = checked(offset + ChunkHeaderSize);
            int payloadEnd = checked(payloadOffset + payloadSize);
            if (payloadEnd > ownerEnd)
            {
                throw new InvalidDataException(
                    $"NV2 {DisplayType(type)} chunk at 0x{offset:X} extends past its parent.");
            }

            if (++_depth > 64) throw new InvalidDataException("NV2 chunk nesting exceeds 64 levels.");
            IReadOnlyList<Nv2Chunk> children = type switch
            {
                "GROP" => ParseGroup(offset, payloadOffset, payloadEnd, version),
                "BSPN" => ParseBsp(offset, payloadOffset, payloadSize, context),
                "DTBL" => ParseScalarPayload(type, payloadOffset, payloadSize, 2),
                "RFLG" => [],
                "RNOD" or "RREF" => ParseScalarPayload(type, payloadOffset, payloadSize, 4),
                "RIDX" => ParseScalarPayload(type, payloadOffset, payloadSize, 2),
                "SBLK" => ParseSafetyBlock(payloadOffset, payloadEnd, version),
                "SAFT" => ParseSafetyRecords(payloadOffset, payloadSize, context.SafetyRecordCount, version),
                _ => ParseUnknown(type)
            };

            _depth--;
            return new Nv2Chunk(type, offset, payloadSize, reserved1, reserved2, children);
        }

        private IReadOnlyList<Nv2Chunk> ParseGroup(int chunkOffset, int payloadOffset, int payloadEnd, ushort version)
        {
            RequireSubrange(payloadOffset, GroupHeaderSize, payloadEnd, "GROP header");

            AddSwap(payloadOffset, 4, 3, 4);
            AddSwap(payloadOffset + 0x0C, 2, 2, 2);
            AddSwap(payloadOffset + 0x10, 4, 4, 4);
            AddSwap(payloadOffset + 0x20, 2);
            AddSwap(payloadOffset + 0x24, 4);
            AddSwap(payloadOffset + 0x28, 2);
            AddSwap(payloadOffset + 0x2C, 4);

            ushort childCount = ReadUInt16(payloadOffset + 0x0C);
            ushort childType = ReadUInt16(payloadOffset + 0x0E);
            ushort exportCount = ReadUInt16(payloadOffset + 0x20);
            uint exportOffsetValue = ReadUInt32(payloadOffset + 0x24);
            ushort routeCount = ReadUInt16(payloadOffset + 0x28);
            uint routeOffsetValue = ReadUInt32(payloadOffset + 0x2C);

            var groupInfo = new GroupInfo
            {
                ChildCount = childCount, ChildType = childType,
                FirstNodeId = ReadUInt32(payloadOffset + 0x10),
                GroupId = ReadUInt32(payloadOffset + 0x14)
            };
            if (exportCount != 0)
            {
                int exportOffset = checked(payloadOffset + CheckedInt(exportOffsetValue, "GROP export offset"));
                int exportBytes = checked(exportCount * ExportRecordSize);
                RequireSubrange(exportOffset, exportBytes, payloadEnd, "GROP exports");
                AddSwap(exportOffset, 4, checked(exportCount * 4), 4);
                for (int e = 0; e < exportCount; e++)
                {
                    int record = checked(exportOffset + e * ExportRecordSize);
                    groupInfo.ExportLinks.Add(new Nv2ExportLink(
                        ReadUInt32(record),
                        ReadUInt32(record + 4),
                        ReadUInt32(record + 8),
                        ReadUInt32(record + 12)));
                }
            }

            _groupInfo[chunkOffset] = groupInfo;

            if (routeCount != 0)
            {
                int routeOffset = checked(payloadOffset + CheckedInt(routeOffsetValue, "GROP route offset"));
                int routeBytes = checked(routeCount * RouteRecordSize);
                RequireSubrange(routeOffset, routeBytes, payloadEnd, "GROP routes");
                AddRecordFields(routeOffset, 4, routeCount, 1, 4, RouteRecordSize);
                AddRecordFields(routeOffset + 4, 2, routeCount, 2, 2, RouteRecordSize);
                AddRecordFields(routeOffset + 8, 4, routeCount, 4, 4, RouteRecordSize);
                for (int r = 0; r < routeCount; r++)
                {
                    int record = routeOffset + r * RouteRecordSize;
                    groupInfo.Routes.Add(new Nv2RouteRecord(record, ReadUInt32(record),
                        ReadUInt16(record + 4), ReadUInt16(record + 6), ReadUInt32(record + 8),
                        ReadUInt32(record + 12), ReadUInt32(record + 16), ReadUInt32(record + 20)));
                }
            }

            int nestedOffset = checked(payloadOffset + Align16(
                GroupHeaderSize + checked(exportCount * ExportRecordSize) + checked(routeCount * RouteRecordSize)));
            if (nestedOffset > payloadEnd)
            {
                throw new InvalidDataException("NV2 GROP tables extend past the chunk payload.");
            }

            return ParseChunkSequence(
                nestedOffset,
                payloadEnd,
                new ChunkContext(childCount, childType, 0),
                version,
                "GROP");
        }

        private IReadOnlyList<Nv2Chunk> ParseBsp(int chunkOffset, int payloadOffset, int payloadSize, ChunkContext context)
        {
            int payloadEnd = checked(payloadOffset + payloadSize);
            RequireSubrange(payloadOffset, BspHeaderSize, payloadEnd, "BSPN header");
            AddSwap(payloadOffset, 4, 5, 4);

            uint recordCountValue = ReadUInt32(payloadOffset + 4);
            uint recordsOffsetValue = ReadUInt32(payloadOffset + 8);
            uint indexOffsetValue = ReadUInt32(payloadOffset + 0x0C);
            uint dataEndValue = ReadUInt32(payloadOffset + 0x10);
            int recordCount = CheckedInt(recordCountValue, "BSPN record count");
            int recordsOffset = checked(payloadOffset + CheckedInt(recordsOffsetValue, "BSPN records offset"));
            int recordsBytes = checked(recordCount * BspRecordSize);
            RequireSubrange(recordsOffset, recordsBytes, payloadEnd, "BSPN records");
            AddRecordFields(recordsOffset, 2, recordCount, 2, 2, BspRecordSize);
            AddRecordFields(recordsOffset + 4, 4, recordCount, 5, 4, BspRecordSize);

            int indexOffset = checked(payloadOffset + CheckedInt(indexOffsetValue, "BSPN index offset"));
            int indexCount = context.ChildCount;
            RequireSubrange(indexOffset, checked(indexCount * 4), payloadEnd, "BSPN block index");
            AddSwap(indexOffset, 4, indexCount, 4);

            var planes = new List<Nv2BspNode>(recordCount);
            for (int record = 0; record < recordCount; record++)
            {
                int offset = checked(recordsOffset + record * BspRecordSize);
                planes.Add(new Nv2BspNode(offset,
                    unchecked((short)ReadUInt16(offset)), unchecked((short)ReadUInt16(offset + 2)),
                    ReadVector(offset + 4), ReadFloat(offset + 0x10), unchecked((int)ReadUInt32(offset + 0x14))));
            }

            var cells = new List<Nv2Cell>(indexCount);
            var visitedBlocks = new HashSet<int>();
            for (int index = 0; index < indexCount; index++)
            {
                uint blockOffsetValue = ReadUInt32(indexOffset + index * 4);
                int blockOffset = checked(payloadOffset + CheckedInt(blockOffsetValue, "BSPN block offset"));
                RequireSubrange(blockOffset, BspBlockHeaderSize, payloadEnd, "BSPN block header");
                bool firstReference = visitedBlocks.Add(blockOffset);
                if (firstReference) AddSwap(blockOffset, 4, 2, 4);

                int blockRecordCount = CheckedInt(ReadUInt32(blockOffset + 4), "BSPN block record count");
                int blockRecordsOffset = blockOffset + BspBlockHeaderSize;
                int blockRecordsBytes = checked(blockRecordCount * BspBlockRecordSize);
                RequireSubrange(blockRecordsOffset, blockRecordsBytes, payloadEnd, "BSPN block records");
                if (firstReference) AddSwap(blockRecordsOffset, 4, checked(blockRecordCount * 11), 4);

                var portals = new List<Nv2Portal>(blockRecordCount);
                for (int record = 0; record < blockRecordCount; record++)
                {
                    int offset = checked(blockRecordsOffset + record * BspBlockRecordSize);
                    portals.Add(new Nv2Portal(offset, chunkOffset, index, record,
                        ReadUInt32(offset), ReadUInt32(offset + 4), ReadUInt32(offset + 8),
                        ReadVector(offset + 0x0C), ReadVector(offset + 0x18),
                        ReadFloat(offset + 0x24), ReadFloat(offset + 0x28)));
                }
                // Runtime swap visits only the first two header words. Keep +8 opaque.
                cells.Add(new Nv2Cell(blockOffset, index, ReadUInt32(blockOffset),
                    Convert.ToHexString(_data.AsSpan(blockOffset + 8, 4)), portals.AsReadOnly()));
            }

            int usedSize = Align16(checked(CheckedInt(dataEndValue, "BSPN data end") + 0x14));
            if (usedSize > payloadSize)
            {
                throw new InvalidDataException("NV2 BSPN data end extends past the chunk payload.");
            }

            _bsps.Add(new Nv2BspView(chunkOffset, ReadUInt32(payloadOffset), context.ChildType, planes.AsReadOnly(), cells.AsReadOnly()));
            return [];
        }

        private float ReadFloat(int offset)
        {
            return unchecked(BitConverter.Int32BitsToSingle((int)ReadUInt32(offset)));
        }

        private Nv2Vector ReadVector(int offset)
        {
            return new Nv2Vector(ReadFloat(offset), ReadFloat(offset + 4), ReadFloat(offset + 8));
        }

        private IReadOnlyList<Nv2Chunk> ParseSafetyBlock(int payloadOffset, int payloadEnd, ushort version)
        {
            RequireSubrange(payloadOffset, GroupHeaderSize, payloadEnd, "SBLK header");
            AddSwap(payloadOffset, 4, 9, 4);

            uint recordCount = ReadUInt32(payloadOffset);
            return ParseChunkSequence(
                payloadOffset + GroupHeaderSize,
                payloadEnd,
                new ChunkContext(0, 0, recordCount),
                version,
                $"SBLK ({recordCount} records)");
        }

        private IReadOnlyList<Nv2Chunk> ParseSafetyRecords(
            int payloadOffset,
            int payloadSize,
            uint recordCount,
            ushort version)
        {
            int count = CheckedInt(recordCount, "SAFT record count");
            int recordBytes = checked(count * SafetyRecordSize);
            if (recordBytes > payloadSize)
            {
                throw new InvalidDataException("NV2 SAFT records extend past the chunk payload.");
            }

            // Starting with 0x050C, SAFT records are little-endian in both an
            // otherwise little-endian Arcade file and an otherwise big-endian MGS4 file.
            if (version < 0x050C)
            {
                AddSwap(payloadOffset, 4, checked(count * 11), 4);
            }

            return [];
        }

        private IReadOnlyList<Nv2Chunk> ParseScalarPayload(string type, int offset, int size, int width)
        {
            if (size % width != 0)
            {
                throw new InvalidDataException($"NV2 {type} payload size {size} is not aligned to {width} bytes.");
            }

            AddSwap(offset, width, size / width, width);
            return [];
        }

        private IReadOnlyList<Nv2Chunk> ParseUnknown(string type)
        {
            _unknownChunkTypes.Add(DisplayType(type));
            return [];
        }

        private bool IsZeroPadding(int offset, int count)
        {
            for (int index = 0; index < count; index++)
            {
                if (_data[offset + index] != 0)
                {
                    return false;
                }
            }

            return true;
        }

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

        private void AddSwap(int offset, int width, int count = 1, int? stride = null)
        {
            if (count == 0)
            {
                return;
            }

            _swapOperations.Add(new SwapOperation(offset, width, count, stride ?? width));
        }

        private void AddRecordFields(
            int offset,
            int width,
            int recordCount,
            int fieldsPerRecord,
            int fieldStride,
            int recordStride)
        {
            if (recordCount == 0 || fieldsPerRecord == 0)
            {
                return;
            }

            for (int record = 0; record < recordCount; record++)
            {
                AddSwap(offset + record * recordStride, width, fieldsPerRecord, fieldStride);
            }
        }

        private static int CheckedInt(uint value, string name)
        {
            if (value > int.MaxValue)
            {
                throw new InvalidDataException($"NV2 {name} is too large: 0x{value:X8}.");
            }

            return (int)value;
        }

        private static int Align16(int value) => checked((value + 0x0F) & ~0x0F);

        private void RequireRange(int offset, int length, string name)
        {
            if (offset < 0 || length < 0 || offset > _data.Length - length)
            {
                throw new InvalidDataException(
                    $"NV2 {name} range 0x{offset:X}-0x{(long)offset + length:X} exceeds the file.");
            }
        }

        private void RequireSubrange(int offset, int length, int end, string name)
        {
            RequireRange(offset, length, name);
            if (offset > end - length)
            {
                throw new InvalidDataException($"NV2 {name} extends past its containing chunk.");
            }
        }

        private static string DisplayType(string type)
        {
            return type.All(character => character is >= ' ' and <= '~')
                ? type
                : "0x" + Convert.ToHexString(Encoding.ASCII.GetBytes(type));
        }
    }
}

public sealed record Nv2Chunk(
    string Type,
    int Offset,
    int PayloadSize,
    uint Reserved1,
    uint Reserved2,
    IReadOnlyList<Nv2Chunk> Children);

public readonly record struct Nv2Vector(float X, float Y, float Z);

public sealed record Nv2BspNode(int SourceOffset, short PositiveChild, short NegativeChild,
    Nv2Vector Normal, float Distance, int LeafId);

public sealed record Nv2Cell(int SourceOffset, int Index, uint Flags, string OpaqueHeader,
    IReadOnlyList<Nv2Portal> Portals);

public sealed record Nv2BspView(int ChunkOffset, uint HeaderWord, ushort ChildType,
    IReadOnlyList<Nv2BspNode> Nodes, IReadOnlyList<Nv2Cell> Cells);

public sealed record Nv2Portal(int SourceOffset, int BspChunkOffset, int CellIndex, int RecordIndex,
    uint DestinationId, uint Flags, uint Attributes, Nv2Vector Position, Nv2Vector Direction,
    float HalfWidth, float Height);

public sealed record Nv2ExportLink(uint Id0, uint Id1, uint Flags, uint Attr);

/// <summary>Bounds describe decoded portal geometry, not finite cell containment.</summary>
public sealed record Nv2GroupView(Nv2Chunk Chunk, ushort ChildCount, ushort ChildType,
    uint FirstNodeId, uint GroupId, Nv2Bounds? PortalBounds, IReadOnlyList<Nv2ExportLink> ExportLinks, IReadOnlyList<Nv2RouteRecord> Routes);

public readonly record struct Nv2Bounds(Nv2Vector Min, Nv2Vector Max);

/// <summary>Route header and unresolved serialized pointer words. Table assignment is not inferred.</summary>
public sealed record Nv2RouteRecord(int SourceOffset, uint Flags, ushort NodeCount, ushort PrefixCount,
    uint NodesWord, uint DistancesWord, uint FlagsWord, uint IndexWord)
{
    public long? StoredPairCount => (Flags & 0x100000) == 0 ? (long)NodeCount * (NodeCount - 1) / 2 :
        PrefixCount <= NodeCount ? (long)NodeCount * (NodeCount - 1) / 2 -
            (long)(NodeCount - PrefixCount) * (NodeCount - PrefixCount - 1) / 2 : null;
}
