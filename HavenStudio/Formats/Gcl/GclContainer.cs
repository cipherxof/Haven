using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Gcx;

namespace HavenStudio.Formats.Gcl;

/// <summary>A proc in file order. Gap holds stray bytes found before it.</summary>
public sealed record GclProcSlot(byte[] Gap, GclNode Body);

/// <summary>An entry of the proc table. Entry N - 1 is what @procN runs, and several entries can share a slot.</summary>
public readonly record struct GclProcEntry(int Flags, int Slot);

public sealed record GclResource(bool IsString, byte[] Data);

/// <summary>
/// A GCX file as GCL nodes. Everything the container holds is kept, including padding, so reading and building an
/// unedited file gives the same bytes. See <see cref="Gcx.Gcx"/> for the raw form the map editor patches in place.
/// </summary>
public sealed class GclContainer
{
    private const uint TableEnd = 0xFFFFFFFF;
    private const int HeaderSize = 20;
    private const int MaximumProcs = 0x40000;
    /// <summary>Compile dates before 2007 belong to MGS3-era files.</summary>
    private const uint Mgs3TimestampLimit = 0x46000000;
    private static ReadOnlySpan<byte> HdMagic => "LCGB"u8;
    /// <summary>MGS4 scripts fill the resource data up to a multiple of four with the start of this text.</summary>
    private static ReadOnlySpan<byte> ResourcePadding => "FON"u8;

    public GclDialect Dialect { get; set; } = GclDialect.Mgs4;
    /// <summary>"LCGB" on the PS3 port of MGS3, otherwise empty.</summary>
    public byte[] Magic { get; set; } = [];
    public uint Timestamp { get; set; }
    public uint Seed { get; set; }
    public byte[] ExtraHeader { get; set; } = [];
    public byte[] ProcPadding { get; set; } = [];
    public byte[] Trailer { get; set; } = [];
    public byte[] Font { get; set; } = [];
    public List<GclProcSlot> Slots { get; } = [];
    public List<GclProcEntry> Table { get; set; } = [];
    /// <summary>Peace Walker name hashes, one for each table entry.</summary>
    public List<uint>? ProcNames { get; set; }
    public GclNode? Main { get; set; }
    public List<GclResource> Resources { get; } = [];
    /// <summary>The original resource layout, when it was not simply one resource after another.</summary>
    public (uint[] Offsets, byte[] Data)? RawResources { get; set; }
    /// <summary>False for an MGS4 script whose resource data does not end at a multiple of four.</summary>
    public bool AlignsResources { get; set; } = true;

    public static GclContainer Read(ReadOnlySpan<byte> data)
    {
        var magic = data.StartsWith(HdMagic) ? HdMagic.ToArray() : [];
        data = data[magic.Length..];
        if (magic.Length == 0 && HasProcNames(data))
        {
            return Read(data, GclDialect.PeaceWalker, magic);
        }

        var isOld = magic.Length > 0 || ReadUInt32(data, 0) < Mgs3TimestampLimit;
        var (first, second) = isOld ? (GclDialect.Mgs3, GclDialect.Mgs4) : (GclDialect.Mgs4, GclDialect.Mgs3);
        try
        {
            return Read(data, first, magic);
        }
        catch (GclException)
        {
            try
            {
                return Read(data, second, magic);
            }
            catch (GclException)
            {
                // The first dialect is the likely one, so its error is the useful one.
            }
            throw;
        }
    }

    private static GclContainer Read(ReadOnlySpan<byte> data, GclDialect dialect, byte[] magic)
    {
        var result = new GclContainer { Dialect = dialect, Magic = magic, Timestamp = ReadUInt32(data, 0) };
        var table = new List<uint>();
        var position = 4;
        for (; ReadUInt32(data, position) is var entry && entry != TableEnd; position += 4)
        {
            table.Add(entry);
            if (table.Count > MaximumProcs)
            {
                throw new GclException("The proc table has no end.");
            }
        }
        var header = position + 4;
        if (dialect.CallsByHash)
        {
            result.ProcNames = new List<uint>(table.Count);
            for (var index = 0; index < table.Count; index++, header += 4)
            {
                result.ProcNames.Add(ReadUInt32(data, header));
            }
            if (ReadUInt32(data, header) != TableEnd)
            {
                throw new GclException("The proc name table has no end.");
            }
            header += 4;
        }

        long procArea = ReadUInt32(data, header);
        long resourceTable = ReadUInt32(data, header + 4);
        long strings = ReadUInt32(data, header + 8);
        long font = ReadUInt32(data, header + 12);
        result.Seed = ReadUInt32(data, header + 16);
        if (resourceTable < HeaderSize || resourceTable > strings || strings > font || font > procArea ||
            header + procArea >= data.Length)
        {
            throw new GclException("The block header is invalid. The file may be encrypted.");
        }

        result.ExtraHeader = data[(header + HeaderSize)..(int)(header + resourceTable)].ToArray();
        result.Font = data[(int)(header + font)..(int)(header + procArea)].ToArray();
        var stringData = Crypt(data[(int)(header + strings)..(int)(header + font)], result.Seed);
        var offsets = new uint[(strings - resourceTable) / 4];
        for (var index = 0; index < offsets.Length; index++)
        {
            offsets[index] = ReadUInt32(data, (int)(header + resourceTable) + 4 * index);
        }
        var padding = dialect == GclDialect.Mgs4 ? PaddingLength(strings, stringData) : 0;
        result.AlignsResources = padding >= 0;
        result.ReadResources(offsets, stringData, stringData.Length - Math.Max(0, padding));
        result.ReadProcs(data, table, (int)(header + procArea));
        return result;
    }

    /// <summary>Padding bytes at the end of the resource data, or -1 when it is not padded as usual.</summary>
    private static int PaddingLength(long start, ReadOnlySpan<byte> data)
    {
        if ((start + data.Length) % 4 != 0)
        {
            return -1;
        }
        for (var length = Math.Min(ResourcePadding.Length, data.Length - 1); length > 0; length--)
        {
            // Every resource ends with a zero, so the text of a resource is not mistaken for padding.
            if (data[^length..].SequenceEqual(ResourcePadding[..length]) && data[^(length + 1)] == 0)
            {
                return length;
            }
        }
        return 0;
    }

    private void ReadResources(uint[] packed, byte[] data, int contentLength)
    {
        var offsets = packed.Select(offset => (int)(offset & 0x7FFFFFFF)).ToArray();
        var isSequential = offsets.Length == 0 || offsets[0] == 0;
        for (var index = 1; index < offsets.Length && isSequential; index++)
        {
            isSequential = offsets[index] >= offsets[index - 1];
        }

        if (offsets.Any(offset => offset > contentLength))
        {
            throw new GclException("A resource starts outside the resource data.");
        }
        var bounds = offsets.Append(contentLength).Distinct().Order().ToArray();
        for (var index = 0; index < offsets.Length; index++)
        {
            var start = offsets[index];
            var next = Array.BinarySearch(bounds, start) + 1;
            var end = next < bounds.Length ? bounds[next] : contentLength;
            Resources.Add(new GclResource(packed[index] >> 31 != 0, data[start..end]));
        }
        if (!isSequential)
        {
            RawResources = (packed, data);
        }
    }

    private void ReadProcs(ReadOnlySpan<byte> data, List<uint> table, int procArea)
    {
        var mainOffset = ReadUInt32(data, procArea);
        var procBase = procArea + 4;
        var starts = table.Select(entry => (int)(entry & 0xFFFFFF)).Distinct().Order().ToArray();
        var position = 0;
        foreach (var start in starts)
        {
            if (start < position)
            {
                throw new GclException("Two procs overlap.");
            }
            if (procBase + start >= data.Length)
            {
                throw new GclException("A proc starts past the end of the file.");
            }
            var reader = new GclBytecodeReader(data, procBase + start, Dialect);
            var body = reader.ReadValue();
            if (body.Kind != GclKind.Block)
            {
                throw new GclException("A proc is not a block.");
            }
            Slots.Add(new GclProcSlot(data[(procBase + position)..(procBase + start)].ToArray(), body));
            position = reader.Position - procBase;
        }
        Table = table.Select(entry =>
            new GclProcEntry((int)(entry >> 24), Array.BinarySearch(starts, (int)(entry & 0xFFFFFF)))).ToList();

        if (mainOffset < position || procBase + (long)mainOffset + 4 > data.Length)
        {
            throw new GclException("The main script overlaps the procs or lies outside the file.");
        }
        var main = procBase + (int)mainOffset;
        ProcPadding = data[(procBase + position)..main].ToArray();
        var mainReader = new GclBytecodeReader(data, main + 4, Dialect);
        Main = mainReader.ReadValue();
        if (Main.Kind != GclKind.Block)
        {
            throw new GclException("The main script is not a block.");
        }
        Trailer = data[mainReader.Position..].ToArray();
    }

    public byte[] Build()
    {
        if (Main == null)
        {
            throw new GclException("The script has no main block.");
        }

        var procs = new MemoryStream();
        var starts = new int[Slots.Count];
        for (var index = 0; index < Slots.Count; index++)
        {
            procs.Write(Slots[index].Gap);
            starts[index] = (int)procs.Length;
            GclBytecodeWriter.Write(procs, Slots[index].Body);
        }
        procs.Write(ProcPadding);
        if (procs.Length > 0xFFFFFF)
        {
            throw new GclException("The procs are larger than the 16 MB that a GCX file can address.");
        }

        var resourceTable = HeaderSize + ExtraHeader.Length;
        var strings = resourceTable + 4 * (RawResources?.Offsets.Length ?? Resources.Count);
        var (offsets, resources) = RawResources ?? PackResources(strings);
        var font = strings + resources.Length;

        var output = new MemoryStream();
        output.Write(Magic);
        WriteUInt32(output, Timestamp);
        foreach (var entry in Table)
        {
            WriteUInt32(output, (uint)starts[entry.Slot] | (uint)entry.Flags << 24);
        }
        WriteUInt32(output, TableEnd);
        if (ProcNames != null)
        {
            ProcNames.ForEach(name => WriteUInt32(output, name));
            WriteUInt32(output, TableEnd);
        }
        WriteUInt32(output, (uint)(font + Font.Length));
        WriteUInt32(output, (uint)resourceTable);
        WriteUInt32(output, (uint)strings);
        WriteUInt32(output, (uint)font);
        WriteUInt32(output, Seed);
        output.Write(ExtraHeader);
        foreach (var offset in offsets)
        {
            WriteUInt32(output, offset);
        }
        output.Write(Crypt(resources, Seed));
        output.Write(Font);
        WriteUInt32(output, (uint)procs.Length);
        procs.WriteTo(output);
        var main = GclBytecodeWriter.Write(Main);
        WriteUInt32(output, (uint)main.Length);
        output.Write(main);
        output.Write(Trailer);
        return output.ToArray();
    }

    private (uint[] Offsets, byte[] Data) PackResources(int start)
    {
        var data = new MemoryStream();
        var offsets = new uint[Resources.Count];
        for (var index = 0; index < offsets.Length; index++)
        {
            offsets[index] = (uint)data.Length | (Resources[index].IsString ? 0x80000000 : 0);
            data.Write(Resources[index].Data);
        }
        if (Dialect == GclDialect.Mgs4 && AlignsResources)
        {
            data.Write(ResourcePadding[..(int)((4 - (start + data.Length) % 4) % 4)]);
        }
        return (offsets, data.ToArray());
    }

    private static byte[] Crypt(ReadOnlySpan<byte> data, uint seed)
    {
        var result = data.ToArray();
        if (seed == 0)
        {
            return result;
        }
        var cipher = new GcxCipher(unchecked((int)seed));
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = cipher.Decrypt(result[index]);
        }
        return result;
    }

    /// <summary>Peace Walker follows its proc table with one sorted name hash for each entry.</summary>
    private static bool HasProcNames(ReadOnlySpan<byte> data)
    {
        var count = 0;
        var position = 4;
        while (position + 4 <= data.Length && ReadUInt32(data, position) != TableEnd)
        {
            position += 4;
            if (++count > MaximumProcs)
            {
                return false;
            }
        }
        position += 4;
        if (position + 4L * count + 4 > data.Length)
        {
            return false;
        }
        long previous = -1;
        for (var index = 0; index < count; index++, position += 4)
        {
            var hash = ReadUInt32(data, position);
            if (hash > 0xFFFFFF || hash <= previous)
            {
                return false;
            }
            previous = hash;
        }
        return ReadUInt32(data, position) == TableEnd;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int position) =>
        position >= 0 && position <= data.Length - 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(data[position..])
            : throw new GclException($"The file is too short (offset 0x{position:X}).");

    private static void WriteUInt32(Stream output, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        output.Write(buffer);
    }
}
