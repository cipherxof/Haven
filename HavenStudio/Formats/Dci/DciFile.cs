using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Dci;

/// <summary>An entry of the texture data and the image of the texture list that it belongs to.</summary>
/// <param name="EntryNumber">The number of the entry in the .dld or .dlz file.</param>
/// <param name="ImageIndex">The place of the image in its texture list, or -1: the game does not use the entry.</param>
public readonly record struct DciAlias(ushort EntryNumber, short ImageIndex);

/// <summary>What the data of one texture list with one level belongs to.</summary>
public sealed class DciEntry(uint listHash, ushort level)
{
    /// <summary>In place of the offset of a table: every entry belongs to the image with its number.</summary>
    public const uint KeepAll = 0;
    /// <summary>In place of the offset of a table: the game uses none of the entries.</summary>
    public const uint DropAll = 1;

    private readonly List<DciAlias> _aliases = [];
    private readonly Dictionary<uint, int> _images = [];

    public uint ListHash => listHash;
    /// <summary>The <see cref="Dld.DldPriority"/> of the data.</summary>
    public ushort Level => level;
    /// <summary>Where the table is in the file, <see cref="KeepAll"/> or <see cref="DropAll"/>.</summary>
    public uint Offset { get; set; }
    /// <summary>Unused bytes before the table. Some files of the game have them.</summary>
    internal byte[] Gap { get; set; } = [];
    /// <summary>The table. An entry that is not in it belongs to the image with its number.</summary>
    public IReadOnlyList<DciAlias> Aliases => _aliases;
    public bool HasTable => _aliases.Count > 0;

    /// <returns>The place of the image in its list, or -1 when the game does not use the entry.</returns>
    public int ImageOf(uint entryNumber)
    {
        if (_images.TryGetValue(entryNumber, out var image))
        {
            return image;
        }
        return Offset == DropAll && !HasTable ? -1 : (int)entryNumber;
    }

    /// <summary>Says which image an entry belongs to.</summary>
    public void Set(uint entryNumber, int imageIndex)
    {
        var alias = new DciAlias(checked((ushort)entryNumber), checked((short)imageIndex));
        var known = _aliases.FindIndex(other => other.EntryNumber == alias.EntryNumber);
        if (known >= 0)
        {
            _aliases[known] = alias;
        }
        else
        {
            // The tables of the game are in the order of the images, with the unused entries at the end.
            var place = imageIndex < 0
                ? -1
                : _aliases.FindIndex(other => other.ImageIndex < 0 || other.ImageIndex > imageIndex);
            _aliases.Insert(place < 0 ? _aliases.Count : place, alias);
        }
        _images[entryNumber] = imageIndex;
    }

    /// <summary>Adds the next entry of the table as it is in the file.</summary>
    internal void Read(DciAlias alias)
    {
        _aliases.Add(alias);
        _images.TryAdd(alias.EntryNumber, alias.ImageIndex);
    }
}

/// <summary>
/// A .dci file of Metal Gear Online 2 on the PS3. Updates of the game changed texture lists without building the .dlz
/// files again. This says which image every entry of them belongs to now.
/// </summary>
public sealed class DciFile
{
    private const uint Magic = 0x00F5B405;
    private const int HeaderSize = 16;
    private const int EntrySize = 12;
    private const int AliasSize = 4;

    /// <summary>Unknown. The files of the game have 0x1000.</summary>
    private uint _field004 = 0x1000;
    /// <summary>Unknown. The files of the game have 0.</summary>
    private uint _field00C;
    private byte[] _rest = [];

    public List<DciEntry> Entries { get; } = [];

    /// <exception cref="InvalidDataException">This is not a .dci file that can be read and saved without loss.</exception>
    public static DciFile Read(Stream stream, Endianness endianness)
    {
        using var reader = new EndianBinaryReader(stream, endianness, leaveOpen: true);
        var start = stream.Position;
        var length = stream.Length - start;
        if (length < HeaderSize || reader.ReadUInt32() != Magic)
        {
            throw new InvalidDataException("This is not a DCI file.");
        }
        var file = new DciFile { _field004 = reader.ReadUInt32() };
        var count = reader.ReadUInt32();
        file._field00C = reader.ReadUInt32();
        if (count > (length - HeaderSize) / EntrySize)
        {
            throw new InvalidDataException($"The DCI file is too short for its {count} entries.");
        }

        var aliasCounts = new ushort[count];
        for (var index = 0; index < count; index++)
        {
            var hash = reader.ReadUInt32();
            var offset = reader.ReadUInt32();
            var entry = new DciEntry(hash, reader.ReadUInt16()) { Offset = offset };
            aliasCounts[index] = reader.ReadUInt16();
            file.Entries.Add(entry);
        }
        // The tables follow the entries in their order, sometimes with bytes between them. Another layout could not
        // be saved as it was.
        long end = HeaderSize + count * EntrySize;
        for (var index = 0; index < count; index++)
        {
            var entry = file.Entries[index];
            if (aliasCounts[index] == 0)
            {
                continue;
            }
            if (entry.Offset < end || entry.Offset + (long)aliasCounts[index] * AliasSize > length)
            {
                throw new InvalidDataException(
                    $"The table of the DCI entry {entry.ListHash:X8} is not where it is expected.");
            }
            entry.Gap = reader.ReadBytes((int)(entry.Offset - end));
            end = entry.Offset;
            for (var alias = 0; alias < aliasCounts[index]; alias++)
            {
                entry.Read(new DciAlias(reader.ReadUInt16(), reader.ReadInt16()));
            }
            end += aliasCounts[index] * AliasSize;
        }
        file._rest = reader.ReadBytes((int)(length - end));
        return file;
    }

    public void Save(Stream stream, Endianness endianness)
    {
        using var writer = new EndianBinaryWriter(stream, endianness, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(_field004);
        writer.Write((uint)Entries.Count);
        writer.Write(_field00C);
        var table = (uint)(HeaderSize + Entries.Count * EntrySize);
        foreach (var entry in Entries)
        {
            if (entry.HasTable)
            {
                table += (uint)entry.Gap.Length;
                entry.Offset = table;
                table += (uint)(entry.Aliases.Count * AliasSize);
            }
            writer.Write(entry.ListHash);
            writer.Write(entry.Offset);
            writer.Write(entry.Level);
            writer.Write(checked((ushort)entry.Aliases.Count));
        }
        foreach (var entry in Entries.Where(entry => entry.HasTable))
        {
            writer.Write(entry.Gap);
            foreach (var alias in entry.Aliases)
            {
                writer.Write(alias.EntryNumber);
                writer.Write(alias.ImageIndex);
            }
        }
        writer.Write(_rest);
        writer.Flush();
    }
}
