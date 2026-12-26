using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ICSharpCode.SharpZipLib.Checksum;

namespace HavenStudio.Formats.Gear;

/// <summary>The parts of gear.bin, in their order.</summary>
public enum GearSection
{
    Names,
    MenuColors,
    MenuFaces,
    Camos,
    CamoPieces,
    ColorsMale,
    ColorsFemale,
    PiecesMale,
    PiecesFemale,
    FitRules,
    SkinColors,
    SkinSlots,
    Strings
}

/// <summary>
/// gear.bin, which mgo-plugin (PS3) and savemgo (PC) read when they start. It has the same contents as the one that
/// build_gear.py of mgo-plugin makes. All numbers are big-endian: the header "GEAR", version, size and CRC-32, then
/// the revision, the offset and number of rows of each section, and the rows.
/// </summary>
public sealed class GearBin
{
    /// <summary>The largest file that mgo-plugin reads.</summary>
    public const int SizeLimit = 0x10000;

    /// <summary>An icon is how the game names a color. Its own ones end before this.</summary>
    public const int FirstIcon = 0x8C;
    public const int LastIcon = 0xFE;

    /// <summary>In place of the kind of a new piece: as the piece that it copies.</summary>
    public const uint KeepKind = 0xFFFFFFFF;
    /// <summary>In place of a texture: the one of the camo.</summary>
    public const uint CamoTexture = 0xFFFFFFFF;

    private const uint Magic = 0x47454152;
    private const uint Version = 1;
    private const int CrcStart = 0x10;
    private const int HeaderSize = 0x18;
    private const int SectionCount = (int)GearSection.Strings + 1;

    /// <summary>Numbers per row. The names have the offset of their text, and the strings are the texts.</summary>
    private static readonly int[] RowSizes = [1, 1, 1, 2, 14, 10, 10, 5, 5, 2, 1, 2, 0];

    private readonly List<uint[]>[] _rows = Enumerable.Range(0, SectionCount).Select(_ => new List<uint[]>()).ToArray();

    public uint Revision { get; init; } = 1;
    public List<string> Names { get; init; } = [];

    public List<uint[]> this[GearSection section] => _rows[(int)section];

    public byte[] Build()
    {
        var strings = new MemoryStream();
        var nameOffsets = new List<uint>();
        foreach (var name in Names)
        {
            nameOffsets.Add((uint)strings.Length);
            strings.Write(Encoding.ASCII.GetBytes(name + '\0'));
        }
        var padding = (int)(-strings.Length & 3);
        strings.Write(new byte[padding == 0 ? 4 : padding]);

        var counts = Enumerable.Range(0, SectionCount).Select(section => (GearSection)section switch
        {
            GearSection.Names => Names.Count,
            GearSection.Strings => (int)strings.Length,
            _ => _rows[section].Count
        }).ToArray();
        var offsets = new uint[SectionCount];
        var end = (uint)(HeaderSize + 8 * SectionCount);
        for (var section = 0; section < SectionCount; section++)
        {
            offsets[section] = end;
            end += (uint)(counts[section] * (RowSizes[section] == 0 ? 1 : 4 * RowSizes[section]));
        }

        var data = new byte[end];
        var position = 0;
        foreach (var number in new uint[] { Magic, Version, end, 0, Revision, SectionCount })
        {
            Write(number);
        }
        for (var section = 0; section < SectionCount; section++)
        {
            Write(offsets[section]);
            Write((uint)counts[section]);
        }
        foreach (var offset in nameOffsets)
        {
            Write(offsets[(int)GearSection.Strings] + offset);
        }
        foreach (var (rows, section) in _rows.Select((rows, section) => (rows, section)))
        {
            foreach (var row in rows)
            {
                if (row.Length != RowSizes[section])
                {
                    throw new InvalidOperationException($"A row of {(GearSection)section} has {row.Length} numbers.");
                }
                foreach (var number in row)
                {
                    Write(number);
                }
            }
        }
        strings.ToArray().CopyTo(data, position);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0xC), GetCrc(data));
        return data;

        void Write(uint number)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(position), number);
            position += 4;
        }
    }

    /// <exception cref="InvalidDataException">The file is not a gear.bin, or a damaged one.</exception>
    public static GearBin Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < HeaderSize || Number(0) != Magic || Number(4) != Version || Number(8) != data.Length ||
            Number(0xC) != GetCrc(data) || Number(0x14) < SectionCount)
        {
            throw new InvalidDataException("This is not a gear.bin, or a damaged one.");
        }
        try
        {
            var bin = new GearBin { Revision = Number(0x10) };
            for (var section = 0; section < SectionCount; section++)
            {
                var offset = checked((int)Number(HeaderSize + 8 * section));
                var count = checked((int)Number(HeaderSize + 8 * section + 4));
                for (var row = 0; row < count && RowSizes[section] > 0; row++)
                {
                    var numbers = Enumerable.Range(0, RowSizes[section])
                        .Select(column => Number(offset + 4 * (row * RowSizes[section] + column)))
                        .ToArray();
                    if (section == (int)GearSection.Names)
                    {
                        var start = checked((int)numbers[0]);
                        bin.Names.Add(Encoding.ASCII.GetString(data, start, Array.IndexOf(data, (byte)0, start) - start));
                    }
                    else
                    {
                        bin._rows[section].Add(numbers);
                    }
                }
            }
            return bin;
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            throw new InvalidDataException("This gear.bin has rows outside of the file.", exception);
        }

        uint Number(int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
    }

    /// <summary>The source file that gives the plugin a copy of gear.bin.</summary>
    public static string ToSourceCode(byte[] data)
    {
        var code = new StringBuilder(
            """
            // Generated by gear/build_gear.py from gear/gear.toml. Do not edit.
            // gear.bin as it was when this was built, used when there is no newer file.
            static const uint32_t DefaultGearFile[] =
            {

            """.ReplaceLineEndings("\n"));
        for (var row = 0; row < data.Length; row += 32)
        {
            code.Append('\t').AppendJoin(' ', Enumerable.Range(0, Math.Min(8, (data.Length - row) / 4))
                .Select(word => $"0x{BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(row + 4 * word)):X8},")).Append('\n');
        }
        return code.Append("};\n").ToString();
    }

    private static uint GetCrc(byte[] data)
    {
        var crc = new Crc32();
        crc.Update(new ArraySegment<byte>(data, CrcStart, data.Length - CrcStart));
        return (uint)crc.Value;
    }
}
