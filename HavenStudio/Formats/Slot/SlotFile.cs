using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HavenStudio.Formats.Slot;

/// <summary>A file inside a page.</summary>
/// <param name="Section">What the section with it is for. Sections 4 and 5 hold texture data.</param>
public sealed record SlotResource(int Type, uint Hash, int Section, int Offset, int Length);

/// <summary>A part of a slot file that the game loads and frees as a whole, such as a vest with its textures.</summary>
/// <param name="Sector">Where the page starts. Scripts name pages by it.</param>
/// <param name="LoadedSize">The bytes that the game reads into the buffer of the page.</param>
public sealed record SlotPage(int Sector, IReadOnlyList<SlotResource> Resources, int LoadedSize);

/// <summary>
/// The archives in the folder slotdat. The game streams the parts of players, unique characters and OctoCamo patterns
/// from them while a stage runs. Their page tables are big-endian in all versions of the game.
/// </summary>
public sealed class SlotFile
{
    public const int SectorSize = 0x800;
    public const int TextureListType = 0x03;
    public const int ModelType = 0x0D;
    public const int TextureDataType = 0x21;

    private const int CompressedType = 0x7E;
    private const int SectionType = 0x7F;
    private const int EntrySize = 16;

    private readonly byte[] _data;

    private SlotFile(byte[] data, IReadOnlyList<SlotPage> pages)
    {
        _data = data;
        Pages = pages;
    }

    public IReadOnlyList<SlotPage> Pages { get; }

    /// <exception cref="InvalidDataException">The file is not a slot file.</exception>
    public static SlotFile Read(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < SectorSize)
        {
            throw new InvalidDataException("The slot file is too short.");
        }
        var pages = new List<SlotPage>();
        var position = SectorSize;
        for (var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(8)); count > 0; count--)
        {
            pages.Add(ReadPage(data, ref position));
        }
        return new SlotFile(data, pages);
    }

    public Stream Open(SlotResource resource) => new MemoryStream(_data, resource.Offset, resource.Length, writable: false);

    /// <summary>Texture data is streamed later and needs video memory instead of the buffer of the page.</summary>
    private static bool IsStreamed(int section) => section is 4 or 5;

    private static SlotPage ReadPage(byte[] data, ref int position)
    {
        var count = checked((int)ReadUInt32(data, position));
        if (count < 1 || position + 8L + count * (long)EntrySize > data.Length)
        {
            throw new InvalidDataException("The slot file has a damaged page.");
        }
        var cursor = Align(position + 8 + count * EntrySize);
        var loadedEnd = cursor;
        var (section, start) = (0, 0);
        var resources = new List<SlotResource>();
        for (var index = 0; index < count; index++)
        {
            var entry = position + 8 + index * EntrySize;
            var id = ReadUInt32(data, entry);
            var type = (int)(id >> 24);
            var hash = id & 0xFFFFFF;
            var offset = ReadOffset(data, entry + 8);
            if (type == SectionType)
            {
                if (hash != 0)
                {
                    section = (int)(hash & 0xFF);
                    start = cursor = Align(cursor);
                }
                else
                {
                    cursor = checked(start + offset);
                    if (!IsStreamed(section))
                    {
                        loadedEnd = Align(cursor);
                    }
                }
            }
            else if (type == CompressedType)
            {
                throw new InvalidDataException("Compressed slot files are not supported.");
            }
            else if (id != 0 && index + 1 < count)
            {
                // A resource ends where the next one starts.
                var length = ReadOffset(data, entry + EntrySize + 8) - offset;
                var place = checked(start + offset);
                if (length < 0 || place < 0 || place + (long)length > data.Length)
                {
                    throw new InvalidDataException("The slot file has a resource outside of the file.");
                }
                resources.Add(new SlotResource(type, hash, section, place, length));
            }
        }
        var page = new SlotPage(position / SectorSize, resources, loadedEnd - position);
        position = Align(cursor);
        return page;
    }

    private static uint ReadUInt32(byte[] data, int offset) =>
        offset >= 0 && offset + 4L <= data.Length
            ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset))
            : throw new InvalidDataException("The slot file is cut off.");

    private static int ReadOffset(byte[] data, int offset) =>
        offset >= 0 && offset + 8L <= data.Length
            ? checked((int)BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(offset)))
            : throw new InvalidDataException("The slot file is cut off.");

    private static int Align(int value) => checked(value + SectorSize - 1) & ~(SectorSize - 1);
}
