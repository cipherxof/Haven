using System.Buffers.Binary;
using System.Text;
using HavenStudio.Extensions;
using HavenStudio.Formats.Nv2;
using HavenStudio.Formats.Zon;

namespace HavenStudio.Tests.Formats;

public sealed class NavigationFormatTests
{
    private const string DefaultArcadeStageDirectory =
        "/mnt/0E88FF7D88FF619F/Games/MGA_2011092900/cdrom.img/stage/n004a";
    private const string DefaultVanillaZonPath =
        "/mnt/0E88FF7D88FF619F/Games/Backups/BLUS30109-[METAL GEAR SOLID 4GUNS OF THE PATRIOTS]_dat/PS3_GAME/USRDIR/mgs/stage/s04a10l/s04a10l.zon";
    private const string DefaultVanillaNv2Path =
        "/mnt/0E88FF7D88FF619F/Games/Backups/BLUS30109-[METAL GEAR SOLID 4GUNS OF THE PATRIOTS]_dat/PS3_GAME/USRDIR/mgs/slotdat/slot_s04a20l/2/c88316.nv2";
    private const string DefaultVanillaMgsRoot =
        "/mnt/0E88FF7D88FF619F/Games/Backups/BLUS30109-[METAL GEAR SOLID 4GUNS OF THE PATRIOTS]_dat/PS3_GAME/USRDIR/mgs";

    [Fact]
    public void Zon_little_to_big_round_trip_preserves_typed_values_and_bytes()
    {
        byte[] source = BuildZonFixture();

        using var input = new MemoryStream(source);
        ZonFile little = ZonFile.Read(input);
        byte[] bigBytes = little.ToArray(Endianness.Big, ZonFile.Mgs4Version);
        using var bigInput = new MemoryStream(bigBytes);
        ZonFile big = ZonFile.Read(bigInput);

        Assert.Equal(Endianness.Little, little.Endianness);
        Assert.Equal(ZonFile.ArcadeVersion, little.Version);
        Assert.Equal(Endianness.Big, big.Endianness);
        Assert.Equal(ZonFile.Mgs4Version, big.Version);
        ZonZone zone = Assert.Single(big.Zones);
        Assert.Equal(3, zone.ZoneId);
        Assert.Equal(unchecked((int)0x89ABCDEF), zone.NameHash);
        ZonNode node = Assert.Single(zone.Nodes);
        Assert.Equal(5, node.NodeId);
        Assert.Equal((byte)3, node.ZoneId);
        Assert.Equal(1.25f, node.Position.X);
        Assert.Equal(-2.5f, node.Position.Y);
        Assert.Equal(8.0f, node.Size.Z);
        Assert.Equal(123456, node.Links[0].Distance);
        Assert.Equal(77, Assert.Single(zone.MapCosts));

        byte[] restored = big.ToArray(Endianness.Little, ZonFile.ArcadeVersion);
        Assert.Equal(source, restored);
    }

    [Fact]
    public void Zon_zero_alignment_padding_is_preserved_losslessly()
    {
        byte[] logicalFile = BuildZonFixture();
        byte[] paddedFile = new byte[0xB0];
        logicalFile.CopyTo(paddedFile, 0);

        using var input = new MemoryStream(paddedFile);
        ZonFile little = ZonFile.Read(input);
        byte[] bigBytes = little.ToArray(Endianness.Big, ZonFile.Mgs4Version);
        using var bigInput = new MemoryStream(bigBytes);
        ZonFile big = ZonFile.Read(bigInput);

        Assert.Equal((uint)logicalFile.Length, big.DeclaredSize);
        Assert.Equal(paddedFile, big.ToArray(Endianness.Little, ZonFile.ArcadeVersion));
    }

    [Fact]
    public void Nv2_little_to_big_round_trip_preserves_chunks_and_mixed_endian_saft()
    {
        byte[] source = BuildNv2Fixture();

        using var input = new MemoryStream(source);
        Nv2File little = Nv2File.Read(input);
        byte[] bigBytes = little.ToArray(Endianness.Big);
        using var bigInput = new MemoryStream(bigBytes);
        Nv2File big = Nv2File.Read(bigInput);

        Assert.Equal(Endianness.Little, little.Endianness);
        Assert.Equal((ushort)0x050C, little.Version);
        Assert.Empty(little.UnknownChunkTypes);
        Assert.Equal(Endianness.Big, big.Endianness);
        Assert.Equal((ushort)0x050C, big.Version);
        Nv2Chunk root = Assert.Single(big.Chunks);
        Assert.Equal("GROP", root.Type);
        Assert.Contains(root.Children, chunk => chunk.Type == "BSPN");
        Assert.Contains(root.Children, chunk => chunk.Type == "SBLK");

        Nv2Chunk sourceSaft = Descendants(Assert.Single(little.Chunks)).Single(chunk => chunk.Type == "SAFT");
        Nv2Chunk bigSaft = Descendants(root).Single(chunk => chunk.Type == "SAFT");
        Assert.Equal(
            source.AsSpan(sourceSaft.Offset + 0x10, sourceSaft.PayloadSize).ToArray(),
            bigBytes.AsSpan(bigSaft.Offset + 0x10, bigSaft.PayloadSize).ToArray());

        byte[] restored = big.ToArray(Endianness.Little);
        Assert.Equal(source, restored);
    }

    [Fact]
    [Trait("Category", "Corpus")]
    public void Arcade_n004a_navigation_converts_to_mgs4_and_back_losslessly()
    {
        string directory = Environment.GetEnvironmentVariable("HAVENSTUDIO_ARCADE_NAVIGATION_DIRECTORY")
            ?? DefaultArcadeStageDirectory;
        string zonPath = Path.Combine(directory, "n004a.zon");
        string nv2Path = Path.Combine(directory, "n004a.nv2");
        if (!File.Exists(zonPath) || !File.Exists(nv2Path))
        {
            Assert.Fail("Navigation corpus fixtures missing; configure HAVENSTUDIO_* navigation paths.");
        }

        byte[] zonSource = File.ReadAllBytes(zonPath);
        using var zonInput = new MemoryStream(zonSource);
        ZonFile zon = ZonFile.Read(zonInput);
        byte[] zonBigBytes = zon.ToArray(Endianness.Big, ZonFile.Mgs4Version);
        using var zonBigInput = new MemoryStream(zonBigBytes);
        ZonFile zonBig = ZonFile.Read(zonBigInput);
        Assert.Equal(30, zonBig.Zones.Count);
        Assert.Equal(zonSource, zonBig.ToArray(Endianness.Little, ZonFile.ArcadeVersion));

        byte[] nv2Source = File.ReadAllBytes(nv2Path);
        using var nv2Input = new MemoryStream(nv2Source);
        Nv2File nv2 = Nv2File.Read(nv2Input);
        Assert.Empty(nv2.UnknownChunkTypes);
        byte[] nv2BigBytes = nv2.ToArray(Endianness.Big);
        using var nv2BigInput = new MemoryStream(nv2BigBytes);
        Nv2File nv2Big = Nv2File.Read(nv2BigInput);
        Assert.Equal(Endianness.Big, nv2Big.Endianness);
        Assert.Equal(nv2Source, nv2Big.ToArray(Endianness.Little));
    }

    [Fact]
    [Trait("Category", "Corpus")]
    public void Vanilla_mgs4_navigation_round_trips_through_little_endian_losslessly()
    {
        string zonPath = Environment.GetEnvironmentVariable("HAVENSTUDIO_VANILLA_ZON_PATH")
            ?? DefaultVanillaZonPath;
        string nv2Path = Environment.GetEnvironmentVariable("HAVENSTUDIO_VANILLA_NV2_PATH")
            ?? DefaultVanillaNv2Path;
        if (!File.Exists(zonPath) || !File.Exists(nv2Path))
        {
            Assert.Fail("Navigation corpus fixtures missing; configure HAVENSTUDIO_* navigation paths.");
        }

        byte[] zonSource = File.ReadAllBytes(zonPath);
        using var zonInput = new MemoryStream(zonSource);
        ZonFile zon = ZonFile.Read(zonInput);
        Assert.Equal(Endianness.Big, zon.Endianness);
        Assert.Equal(ZonFile.Mgs4Version, zon.Version);
        Assert.Equal(zonSource, zon.ToArray(Endianness.Big));
        byte[] zonLittleBytes = zon.ToArray(Endianness.Little);
        using var zonLittleInput = new MemoryStream(zonLittleBytes);
        ZonFile zonLittle = ZonFile.Read(zonLittleInput);
        Assert.Equal(Endianness.Little, zonLittle.Endianness);
        Assert.Equal(zonSource, zonLittle.ToArray(Endianness.Big));

        byte[] nv2Source = File.ReadAllBytes(nv2Path);
        using var nv2Input = new MemoryStream(nv2Source);
        Nv2File nv2 = Nv2File.Read(nv2Input);
        Assert.Equal(Endianness.Big, nv2.Endianness);
        Assert.Empty(nv2.UnknownChunkTypes);
        Assert.Equal(nv2Source, nv2.ToArray(Endianness.Big));
        byte[] nv2LittleBytes = nv2.ToArray(Endianness.Little);
        using var nv2LittleInput = new MemoryStream(nv2LittleBytes);
        Nv2File nv2Little = Nv2File.Read(nv2LittleInput);
        Assert.Equal(Endianness.Little, nv2Little.Endianness);
        Assert.Equal(nv2Source, nv2Little.ToArray(Endianness.Big));
    }

    [Fact]
    [Trait("Category", "Corpus")]
    public void Vanilla_mgs4_navigation_corpus_round_trips_through_little_endian_losslessly()
    {
        string root = Environment.GetEnvironmentVariable("HAVENSTUDIO_VANILLA_MGS_ROOT")
            ?? DefaultVanillaMgsRoot;
        Assert.True(Directory.Exists(root), $"Navigation corpus root missing: {root}");

        string[] paths = Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path) is ".zon" or ".nv2")
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(paths);

        var failures = new List<string>();
        foreach (string path in paths)
        {
            try
            {
                byte[] source = File.ReadAllBytes(path);
                byte[] restored;
                using var input = new MemoryStream(source);
                if (Path.GetExtension(path) == ".zon")
                {
                    ZonFile big = ZonFile.Read(input);
                    Assert.Equal(Endianness.Big, big.Endianness);
                    byte[] littleBytes = big.ToArray(Endianness.Little);
                    using var littleInput = new MemoryStream(littleBytes);
                    restored = ZonFile.Read(littleInput).ToArray(Endianness.Big);
                }
                else
                {
                    Nv2File big = Nv2File.Read(input);
                    Assert.Equal(Endianness.Big, big.Endianness);
                    Assert.Empty(big.UnknownChunkTypes);
                    byte[] littleBytes = big.ToArray(Endianness.Little);
                    using var littleInput = new MemoryStream(littleBytes);
                    restored = Nv2File.Read(littleInput).ToArray(Endianness.Big);
                }

                if (!source.AsSpan().SequenceEqual(restored))
                {
                    failures.Add($"{Path.GetRelativePath(root, path)}: restored bytes differ");
                }
            }
            catch (Exception exception)
            {
                failures.Add(
                    $"{Path.GetRelativePath(root, path)}: {exception.GetType().Name}: {exception.Message}");
            }
        }

        Assert.True(
            failures.Count == 0,
            $"{failures.Count}/{paths.Length} vanilla navigation files failed:\n" + string.Join("\n", failures));
    }

    private static IEnumerable<Nv2Chunk> Descendants(Nv2Chunk chunk)
    {
        yield return chunk;
        foreach (Nv2Chunk child in chunk.Children)
        {
            foreach (Nv2Chunk descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static byte[] BuildZonFixture()
    {
        byte[] bytes = new byte[0xAC];
        WriteUInt32(bytes, 0x00, ZonFile.ArcadeVersion);
        WriteUInt32(bytes, 0x04, (uint)bytes.Length);
        WriteUInt32(bytes, 0x08, 1);
        WriteUInt32(bytes, 0x0C, 0x10);

        WriteUInt32(bytes, 0x10, 3);
        WriteUInt32(bytes, 0x14, 0x89ABCDEF);
        WriteUInt16(bytes, 0x18, 1);
        WriteUInt16(bytes, 0x1A, 1);
        WriteUInt32(bytes, 0x1C, 0xA8);
        WriteUInt32(bytes, 0x20, 0x24);

        WriteUInt16(bytes, 0x24, 5);
        bytes[0x26] = 3;
        bytes[0x27] = 1;
        WriteUInt32(bytes, 0x28, 0x10203040);
        WriteUInt32(bytes, 0x2C, 0x11223344);
        bytes[0x30] = 9;
        WriteUInt16(bytes, 0x32, 0x5678);
        WriteUInt32(bytes, 0x34, 123456);
        WriteSingle(bytes, 0x90, 1.25f);
        WriteSingle(bytes, 0x94, -2.5f);
        WriteSingle(bytes, 0x98, 3.75f);
        WriteSingle(bytes, 0x9C, 4.0f);
        WriteSingle(bytes, 0xA0, 6.0f);
        WriteSingle(bytes, 0xA4, 8.0f);
        WriteUInt32(bytes, 0xA8, 77);
        return bytes;
    }

    private static byte[] BuildNv2Fixture()
    {
        byte[] bsp = new byte[0x90];
        WriteUInt32(bsp, 0x00, 0x11223344);
        WriteUInt32(bsp, 0x04, 1);
        WriteUInt32(bsp, 0x08, 0x20);
        WriteUInt32(bsp, 0x0C, 0x40);
        WriteUInt32(bsp, 0x10, 0x7C);
        WriteUInt16(bsp, 0x20, 2);
        WriteUInt16(bsp, 0x22, 3);
        for (int index = 0; index < 5; index++)
        {
            WriteUInt32(bsp, 0x24 + index * 4, (uint)(0x100 + index));
        }

        WriteUInt32(bsp, 0x40, 0x50);
        WriteUInt32(bsp, 0x50, 0xAABBCCDD);
        WriteUInt32(bsp, 0x54, 1);
        for (int index = 0; index < 11; index++)
        {
            WriteUInt32(bsp, 0x5C + index * 4, (uint)(0x200 + index));
        }

        byte[] safety = new byte[0x30];
        for (int index = 0; index < 11; index++)
        {
            WriteUInt32(safety, index * 4, (uint)(0x300 + index));
        }

        byte[] safetyBlockHeader = new byte[0x30];
        WriteUInt32(safetyBlockHeader, 0, 1);
        for (int offset = 4; offset <= 0x20; offset += 4)
        {
            WriteUInt32(safetyBlockHeader, offset, (uint)(0x400 + offset));
        }

        byte[] safetyBlock = Join(safetyBlockHeader, Chunk("SAFT", safety));
        byte[] groupHeader = new byte[0x30];
        for (int offset = 0; offset <= 8; offset += 4)
        {
            WriteUInt32(groupHeader, offset, (uint)(0x500 + offset));
        }

        WriteUInt16(groupHeader, 0x0C, 1);
        WriteUInt16(groupHeader, 0x0E, 7);
        for (int offset = 0x10; offset <= 0x1C; offset += 4)
        {
            WriteUInt32(groupHeader, offset, (uint)(0x600 + offset));
        }

        WriteUInt32(groupHeader, 0x24, 0x30);
        WriteUInt32(groupHeader, 0x2C, 0x30);

        byte[] group = Join(
            groupHeader,
            Chunk("BSPN", bsp),
            Chunk("DTBL", ScalarPayload(2, 8, 0x700)),
            Chunk("RFLG", Enumerable.Range(0, 16).Select(index => (byte)(0x80 + index)).ToArray()),
            Chunk("RNOD", ScalarPayload(4, 4, 0x800)),
            Chunk("RIDX", ScalarPayload(2, 8, 0x900)),
            Chunk("RREF", ScalarPayload(4, 4, 0xA00)),
            Chunk("SBLK", safetyBlock));

        byte[] root = Chunk("GROP", group);
        byte[] file = new byte[0x10 + root.Length];
        WriteUInt16(file, 0x00, 0x050C);
        WriteUInt16(file, 0x02, 0);
        WriteUInt32(file, 0x04, (uint)root.Length);
        root.CopyTo(file, 0x10);
        return file;
    }

    private static byte[] ScalarPayload(int width, int count, uint start)
    {
        byte[] payload = new byte[width * count];
        for (int index = 0; index < count; index++)
        {
            if (width == 2)
            {
                WriteUInt16(payload, index * width, checked((ushort)(start + (uint)index)));
            }
            else
            {
                WriteUInt32(payload, index * width, start + (uint)index);
            }
        }

        return payload;
    }

    private static byte[] Chunk(string type, byte[] payload)
    {
        byte[] chunk = new byte[0x10 + payload.Length];
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 0);
        WriteUInt32(chunk, 4, (uint)payload.Length);
        payload.CopyTo(chunk, 0x10);
        return chunk;
    }

    private static byte[] Join(params byte[][] values)
    {
        byte[] result = new byte[values.Sum(value => value.Length)];
        int offset = 0;
        foreach (byte[] value in values)
        {
            value.CopyTo(result, offset);
            offset += value.Length;
        }

        return result;
    }

    private static void WriteUInt16(Span<byte> destination, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), value);

    private static void WriteUInt32(Span<byte> destination, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(offset, 4), value);

    private static void WriteSingle(Span<byte> destination, int offset, float value) =>
        WriteUInt32(destination, offset, unchecked((uint)BitConverter.SingleToInt32Bits(value)));
}
