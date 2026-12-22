using HavenStudio.Extensions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace HavenStudio.Formats.Dlz;

public class DlzFile
{
    private const int SegmentSize = 0x20000;
    private const int FileAlignment = 0x800;
    private const int ChunkSize = 60000;
    private const int MinimumChunkSize = 1024;
    private readonly List<DlzRegion> _layout = new();

    public IReadOnlyList<DlzSeg> Segs => _layout
        .OfType<SegmentRegion>()
        .Select(region => region.Segment)
        .ToArray();

    public DlzFile(string path)
        : this(path, EndianBinaryReader.DefaultEndianness)
    {
    }

    public DlzFile(string path, Endianness endianness)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        ReadFromStream(stream, endianness);
    }

    public DlzFile(Stream stream, Endianness endianness)
    {
        ReadFromStream(stream, endianness);
    }

    public DlzFile(List<DlzDataContainer> containers)
    {
        if (containers is null) throw new ArgumentNullException(nameof(containers));

        var segments = new List<DlzSeg> { CreateSegment() };
        AddContainers(segments, containers);
        AddLayout(segments, position: 0);
    }

    public static DlzFile Pack(byte[] data) => new(PackChunks(data));

    /// <summary>The size of the data that <see cref="Unpack(Stream)"/> writes.</summary>
    public long UnpackedSize => Segs.SelectMany(segment => segment.SegIndex).Sum(index => (long)index.UnpackedSize);

    /// <summary>
    /// Replaces the end of the unpacked data. What comes before it stays packed as it is, because packing takes seconds.
    /// </summary>
    /// <param name="position">Where the new data starts in the unpacked data.</param>
    public void ReplaceEnd(long position, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, UnpackedSize);

        var segments = Segs;
        var last = segments.Count - 1;
        byte[] kept = [];
        for (var end = UnpackedSize; end > position;)
        {
            var segment = segments[last];
            if (segment.SegData.Count == 0)
            {
                last--;
                continue;
            }
            end -= segment.SegIndex[^1].UnpackedSize;
            if (end < position)
            {
                using var unpacked = new MemoryStream();
                Utils.Compression.InflateToStream(segment.SegData[^1], unpacked);
                kept = unpacked.ToArray()[..(int)(position - end)];
            }
            segment.SegData.RemoveAt(segment.SegData.Count - 1);
            segment.SegIndex.RemoveAt(segment.SegIndex.Count - 1);
            segment.Repack();
        }

        var changed = new List<DlzSeg> { segments[last] };
        AddContainers(changed, PackChunks([.. kept, .. data]));
        var region = _layout.FindIndex(region => region is SegmentRegion { Segment: var segment } && segment == segments[last]);
        var offset = _layout.Take(region).Sum(before => before.Size);
        _layout.RemoveRange(region, _layout.Count - region);
        AddLayout(changed, offset);
    }

    public void Save(string path, Endianness endianness)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Save(stream, endianness);
    }

    public void Save(Stream stream, Endianness endianness)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        if (!stream.CanWrite || !stream.CanSeek)
            throw new ArgumentException("DLZ writing requires a writable, seekable stream.", nameof(stream));

        foreach (var region in _layout)
        {
            region.Validate();
        }

        stream.SetLength(0);
        stream.Position = 0;
        using var writer = new EndianBinaryWriter(stream, endianness, leaveOpen: true);

        foreach (var region in _layout)
        {
            region.WriteTo(writer);
        }

        writer.Flush();
    }

    /// <summary>
    /// Rebuilds all segment offsets and replaces file padding with canonical zero-filled regions.
    /// Call this after making a structural change to segment indexes or compressed data.
    /// </summary>
    public void Repack()
    {
        RebuildCanonicalLayout(Segs);
    }

    public void Unpack(string path)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Unpack(stream);
    }

    public void Unpack(Stream stream)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        if (!stream.CanWrite) throw new ArgumentException("Stream must be writable.", nameof(stream));

        // Chunks do not depend on each other.
        var chunks = Segs.SelectMany(segment => segment.SegData).ToArray();
        var unpacked = new MemoryStream[chunks.Length];
        try
        {
            Parallel.For(0, chunks.Length, index =>
            {
                unpacked[index] = new MemoryStream(ushort.MaxValue + 1);
                Utils.Compression.InflateToStream(chunks[index], unpacked[index]);
            });
        }
        catch (AggregateException exception)
        {
            ExceptionDispatchInfo.Throw(exception.InnerExceptions[0]);
        }
        foreach (var chunk in unpacked)
        {
            chunk.WriteTo(stream);
        }
    }

    private static DlzSeg CreateSegment()
    {
        return new DlzSeg(0x73656773, 4, 0, 0, 0);
    }

    private static List<DlzDataContainer> PackChunks(byte[] data)
    {
        var chunks = new List<DlzDataContainer>();
        for (var offset = 0; offset < data.Length;)
        {
            var size = Math.Min(ChunkSize, data.Length - offset);
            byte[] compressed;
            while ((compressed = Utils.Compression.DeflateBuffer(data.AsSpan(offset, size).ToArray())).Length > ushort.MaxValue)
            {
                size /= 2;
                if (size <= MinimumChunkSize)
                {
                    throw new InvalidOperationException("Unable to pack DLZ data: compressed chunk too large.");
                }
            }
            chunks.Add(new DlzDataContainer(compressed.Length, size, compressed));
            offset += size;
        }
        return chunks;
    }

    private static void AddContainers(List<DlzSeg> segments, IEnumerable<DlzDataContainer> containers)
    {
        foreach (var container in containers)
        {
            var segment = segments[^1];
            if (segment.SegData.Count > 0 && segment.GetSizeWith(container.CompressedData) > SegmentSize)
            {
                segment = CreateSegment();
                segments.Add(segment);
            }

            segment.SegIndex.Add(new DlzSegIndex(
                checked((ushort)container.SizeCompressed),
                checked((ushort)container.SizeDecompressed),
                0));
            segment.SegData.Add(container.CompressedData);
            segment.Repack();
        }
    }

    private void RebuildCanonicalLayout(IEnumerable<DlzSeg> sourceSegments)
    {
        var segments = sourceSegments.ToArray();
        foreach (var segment in segments)
        {
            segment.Repack();
        }
        _layout.Clear();
        AddLayout(segments, position: 0);
    }

    /// <summary>Puts segments behind the regions that are there already.</summary>
    /// <param name="position">Where the first segment starts.</param>
    private void AddLayout(IReadOnlyList<DlzSeg> segments, long position)
    {
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            _layout.Add(new SegmentRegion(segment));
            position = checked(position + segment.SerializedSize);

            var alignment = i == segments.Count - 1 ? FileAlignment : SegmentSize;
            var paddingLength = GetPaddingLength(position, alignment);
            if (paddingLength == 0)
            {
                continue;
            }

            _layout.Add(new OpaqueRegion(new byte[paddingLength]));
            position += paddingLength;
        }
    }

    private void ReadFromStream(Stream stream, Endianness endianness)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        if (!stream.CanSeek)
            throw new ArgumentException("DLZ reading requires a seekable stream.", nameof(stream));
        if (stream.Length - stream.Position < 0x10)
            throw new InvalidDataException("DLZ header is truncated.");

        _layout.Clear();

        using var reader = new EndianBinaryReader(stream, endianness, leaveOpen: true);
        var fileStart = stream.Position;
        var segmentStarts = FindSegmentStarts(reader, fileStart, stream.Length);
        if (segmentStarts.Count == 0)
        {
            stream.Position = fileStart;
            _ = new DlzSeg(reader, stream.Length);
            throw new InvalidDataException("DLZ contains no segments.");
        }

        var nextRegionStart = fileStart;
        for (var i = 0; i < segmentStarts.Count; i++)
        {
            var segmentStart = segmentStarts[i];
            if (segmentStart > nextRegionStart)
            {
                _layout.Add(new OpaqueRegion(ReadBytes(reader, nextRegionStart, segmentStart)));
            }

            var availableEnd = i + 1 < segmentStarts.Count ? segmentStarts[i + 1] : stream.Length;
            stream.Position = segmentStart;
            var segment = new DlzSeg(reader, availableEnd);
            _layout.Add(new SegmentRegion(segment));
            nextRegionStart = checked(segmentStart + segment.SerializedSize);
        }

        if (nextRegionStart < stream.Length)
        {
            _layout.Add(new OpaqueRegion(ReadBytes(reader, nextRegionStart, stream.Length)));
        }

        stream.Position = stream.Length;
    }

    private static List<long> FindSegmentStarts(EndianBinaryReader reader, long start, long end)
    {
        var result = new List<long>();
        for (var position = start; end - position >= sizeof(uint); position += SegmentSize)
        {
            reader.BaseStream.Position = position;
            if (reader.ReadUInt32() == 0x73656773)
            {
                result.Add(position);
            }
        }

        return result;
    }

    private static byte[] ReadBytes(EndianBinaryReader reader, long start, long end)
    {
        var length = end - start;
        if (length < 0 || length > int.MaxValue)
            throw new InvalidDataException($"Opaque DLZ data at 0x{start:X} has an invalid size.");

        reader.BaseStream.Position = start;
        var data = reader.ReadBytes((int)length);
        if (data.Length != (int)length)
            throw new InvalidDataException($"Opaque DLZ data at 0x{start:X} is truncated.");

        return data;
    }

    private static int GetPaddingLength(long position, int alignment)
    {
        return checked((int)((alignment - (position % alignment)) % alignment));
    }

    private abstract record DlzRegion
    {
        public abstract long Size { get; }
        public abstract void Validate();
        public abstract void WriteTo(EndianBinaryWriter writer);
    }

    private sealed record SegmentRegion(DlzSeg Segment) : DlzRegion
    {
        public override long Size => Segment.SerializedSize;

        public override void Validate()
        {
            Segment.ValidateLayout();
        }

        public override void WriteTo(EndianBinaryWriter writer)
        {
            Segment.WriteTo(writer);
        }
    }

    private sealed record OpaqueRegion(byte[] Data) : DlzRegion
    {
        public override long Size => Data.Length;

        public override void Validate()
        {
        }

        public override void WriteTo(EndianBinaryWriter writer)
        {
            writer.Write(Data);
        }
    }
}
