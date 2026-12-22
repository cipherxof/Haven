using System.Buffers.Binary;
using HavenStudio.Formats.Dld;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Builds the camo files of a stage in the layout of the game.</summary>
internal static class OctocamoFixtures
{
    private const int RowStart = 0x610;
    private const int PageSize = 0x800;

    public static byte[] Table(
        (uint Material, uint Pattern)[] rows, params (uint Colour, float Red, float Green, float Blue)[] colours)
    {
        var data = new byte[RowStart + 32 * 16];
        Write(data, 0, 3);
        Write(data, 4, (uint)rows.Length);
        Write(data, 8, (uint)colours.Length);
        for (var index = 0; index < colours.Length; index++)
        {
            var offset = 16 + index * 48;
            Write(data, offset, colours[index].Colour);
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + 16), colours[index].Red);
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + 20), colours[index].Green);
            BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(offset + 24), colours[index].Blue);
        }
        for (var row = 0; row < rows.Length; row++)
        {
            Write(data, RowStart + row * 16, rows[row].Material);
            Write(data, RowStart + row * 16 + 4, rows[row].Pattern);
            // Most tables of the game have values here, whose meaning is not known.
            Write(data, RowStart + row * 16 + 8, 0x11111111);
            Write(data, RowStart + row * 16 + 12, 0x22222222);
        }
        return data;
    }

    public static byte[] Registry(uint[] patterns, uint[] materials)
    {
        var data = new byte[16 + (patterns.Length + materials.Length) * 4];
        Write(data, 4, (uint)patterns.Length);
        Write(data, 8, (uint)materials.Length);
        foreach (var (hash, index) in patterns.Concat(materials).Select((hash, index) => (hash, index)))
        {
            Write(data, 16 + index * 4, hash);
        }
        return data;
    }

    /// <summary>A list of patterns with one page, in which all patterns have the same picture.</summary>
    public static byte[] PatternList(params uint[] patterns)
    {
        const string list = "camo_list", texture = "camo_texture";
        var resources = new List<(uint Id, byte[] Data)>
        {
            (0x03000000 | GameFixtures.Hash(list), GameFixtures.TextureList(list, texture)),
            (0x21000001, GameFixtures.TextureData(".dlz", (list, 0, DldPriority.Main, 0)))
        };
        foreach (var pattern in patterns)
        {
            var data = new byte[0x20];
            Write(data, 0, pattern);
            Write(data, 4, GameFixtures.Hash(list));
            Write(data, 0x10, GameFixtures.Hash(texture));
            resources.Add((0x26000000 | pattern, data));
        }

        // The page: an entry that starts the section, one per resource and one that ends the section.
        var count = resources.Count + 2;
        var section = 2 * PageSize;
        var size = resources.Sum(resource => resource.Data.Length);
        var file = new byte[section + (size + PageSize - 1) / PageSize * PageSize];
        BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(8), 1);
        Write(file, PageSize, (uint)count);
        WriteEntry(0, 0x7F000001, 0);
        var offset = 0;
        for (var index = 0; index < resources.Count; index++)
        {
            WriteEntry(index + 1, resources[index].Id, offset);
            resources[index].Data.CopyTo(file, section + offset);
            offset += resources[index].Data.Length;
        }
        WriteEntry(count - 1, 0x7F000000, offset);
        return file;

        void WriteEntry(int index, uint id, int start)
        {
            var entry = PageSize + 8 + index * 16;
            Write(file, entry, id);
            BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(entry + 8), start);
        }
    }

    private static void Write(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
