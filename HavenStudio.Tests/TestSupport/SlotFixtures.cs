using System.Buffers.Binary;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Builds slot files in the layout of the game.</summary>
internal static class SlotFixtures
{
    private const int SectorSize = 0x800;
    private const int SectionStart = 0x7F000000;

    /// <summary>Data that the game reads into the buffer of the page.</summary>
    public const int Loaded = 1;
    /// <summary>Texture data, which goes to the video memory.</summary>
    public const int Streamed = 5;

    public sealed record Resource(uint Id, byte[] Data, int Section = Loaded)
    {
        public static Resource TextureList(string name, params string[] textures) =>
            new(0x03000000 | GameFixtures.Hash(name), GameFixtures.TextureList(name, textures));
        public static Resource Model(string name, byte[] data) => new(0x0D000000 | GameFixtures.Hash(name), data);
        public static Resource TextureData(byte[] data) => new(0x21000001, data, Streamed);
    }

    /// <returns>The file, and the sectors where its pages start.</returns>
    public static (byte[] Data, int[] Sectors) Build(params Resource[][] pages)
    {
        var file = new MemoryStream();
        var header = new byte[SectorSize];
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), (ushort)pages.Length);
        file.Write(header);
        var sectors = new List<int>();
        foreach (var page in pages)
        {
            sectors.Add((int)file.Length / SectorSize);
            file.Write(BuildPage(page));
        }
        return (file.ToArray(), sectors.ToArray());
    }

    /// <summary>A table with an entry that starts each section, one per resource and one that ends the section.</summary>
    private static byte[] BuildPage(Resource[] resources)
    {
        var sections = resources.GroupBy(resource => resource.Section).ToArray();
        var count = resources.Length + 2 * sections.Length;
        var table = new byte[8 + count * 16];
        BinaryPrimitives.WriteUInt32BigEndian(table, (uint)count);
        var data = new MemoryStream();
        var index = 0;
        foreach (var section in sections)
        {
            Write((uint)(SectionStart | section.Key), 0);
            var offset = 0;
            foreach (var resource in section)
            {
                Write(resource.Id, offset);
                data.Write(resource.Data);
                offset += resource.Data.Length;
            }
            Write(SectionStart, offset);
            data.Write(new byte[Pad(data.Length)]);
        }
        return [.. table, .. new byte[Pad(table.Length)], .. data.ToArray()];

        void Write(uint id, int offset)
        {
            var entry = 8 + index++ * 16;
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(entry), id);
            BinaryPrimitives.WriteInt64BigEndian(table.AsSpan(entry + 8), offset);
        }
    }

    private static long Pad(long length) => (SectorSize - length % SectorSize) % SectorSize;
}
