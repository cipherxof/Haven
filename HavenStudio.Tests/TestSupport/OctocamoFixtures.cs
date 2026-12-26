using System.Buffers.Binary;
using HavenStudio.Formats.Dld;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Builds the camo files of a stage in the layout of the game.</summary>
internal static class OctocamoFixtures
{
    private const int RowStart = 0x610;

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
        var resources = new List<SlotFixtures.Resource>
        {
            SlotFixtures.Resource.TextureList(list, texture),
            new(0x21000001, GameFixtures.TextureData(".dlz", (list, 0, DldPriority.Main, 0)))
        };
        foreach (var pattern in patterns)
        {
            var data = new byte[0x20];
            Write(data, 0, pattern);
            Write(data, 4, GameFixtures.Hash(list));
            Write(data, 0x10, GameFixtures.Hash(texture));
            resources.Add(new(0x26000000 | pattern, data));
        }
        return SlotFixtures.Build([.. resources]).Data;
    }

    private static void Write(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
