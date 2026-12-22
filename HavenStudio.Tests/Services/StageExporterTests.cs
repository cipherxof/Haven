using System.Text;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dar;
using HavenStudio.Formats.Dci;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Dlz;
using HavenStudio.Formats.Platform;
using HavenStudio.Formats.Qar;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

public sealed class StageExporterTests
{
    private const string Name = "n000a";
    private static readonly byte[] Script = [1, 2, 3, 4, 5, 6, 7, 8, 9];
    private static readonly byte[] Shaders = [9, 8, 7, 6, 5, 4, 3, 2, 1, 0];

    private static readonly string[] Manifest =
    [
        ".cache", "@cache.qar", "cache_012000.dar", "cache.dar", "cache.vfp", "n000a.geom",
        ".cache", "cache.dci",
        ".delayload_w", "cache_012000.dlz", "cache.dlz",
        ".cache", "scenerio.gcx"
    ];

    [Fact]
    public void A_stage_of_MGO2_becomes_a_stage_of_the_Arcade_version()
    {
        using var temp = new TempDirectory();
        var stage = WriteOnlineStage(temp);
        var arcade = WriteArcadeGame(temp);
        var before = Snapshot(temp.GetPath("mgo2"));

        var result = StageExporter.Export(stage, GameType.MetalGearOnline2, temp.GetPath("out"), arcade);

        Assert.Equal(temp.GetPath($"out/{Name}"), result.Folder);
        Assert.Single(result.Warnings);
        Assert.Equal(
            [
                ".cache", "@cache.qar", "cache_012000.dar", "cache.dar", "n000a.geom", "n000a.nv2",
                ".delayload_w", "cache_012000.dlz", "cache.dlz",
                ".cache", "scenerio.gcx", "hud.xml", "?loading.afp"
            ],
            Lines(File.ReadAllBytes(Path.Combine(result.Folder, "data.cnf"))));
        Assert.Equal(
            ["cache.dar", "cache.dlz", "cache.qar", "cache_012000.dar", "cache_012000.dlz", "data.cnf",
                "n000a.geom", "n000a.nv2", "scenerio.gcx"],
            Directory.GetFiles(result.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        byte[] Read(string name) => File.ReadAllBytes(Path.Combine(result.Folder, name));

        Assert.Equal(Script, Read("scenerio.gcx"));
        Assert.Equal(GeomByteOrder.Swap(GeomFixtures.Build(Endianness.Big, 0x111111), Endianness.Big), Read("n000a.geom"));
        // The entry that the dci does not use is gone, and the others have the numbers of their images.
        Assert.Equal([(1u, 11)], Textures(Read("cache.dlz"), Endianness.Little));
        Assert.Equal([(0u, 22)], Textures(Read("cache_012000.dlz"), Endianness.Little));

        var archive = DarFile.Read(new MemoryStream(Read("cache.dar")), Endianness.Big).Entries;
        Assert.Equal(TxnByteOrder.Swap(TextureList("list", "first"), Endianness.Big), archive[0].Bytes);
        Assert.Equal(MdnByteOrder.Swap(Model("list", "first"), Endianness.Big), archive[1].Bytes);
        Assert.Equal(Script, archive[2].Bytes);
        var list = Assert.Single(QarFile.Read(new MemoryStream(Read("cache.qar")), Endianness.Big).Entries);
        Assert.Equal(TxnByteOrder.Swap(TextureList("other", "second"), Endianness.Big), list.Data);
        // The stage that was exported stays as it is.
        Assert.Equal(before, Snapshot(temp.GetPath("mgo2")));
    }

    [Fact]
    public void A_stage_of_the_Arcade_version_becomes_a_stage_of_MGO2()
    {
        using var temp = new TempDirectory();
        var stage = WriteOnlineStage(temp);
        var arcade = StageExporter.Export(
            stage, GameType.MetalGearOnline2, temp.GetPath("arcade-stage"), WriteArcadeGame(temp));

        var result = StageExporter.Export(
            arcade.Folder, GameType.MetalGearArcade, temp.GetPath("out"), temp.GetPath("mgo2"));

        var crypto = new CryptoService();
        byte[] Read(string name) =>
            crypto.TryDecrypt(File.ReadAllBytes(Path.Combine(result.Folder, name)), $"stage/{Name}")
            ?? throw new InvalidDataException($"{name} is not encrypted.");
        Assert.Equal(
            [
                ".cache", "@cache.qar", "cache_012000.dar", "cache.dar", "cache.vfp", "n000a.geom",
                ".delayload_w", "cache_012000.dlz", "cache.dlz",
                ".cache", "scenerio.gcx"
            ],
            Lines(Read("data.cnf")));
        Assert.Equal(Shaders, Read("cache.vfp"));
        Assert.Equal(Script, Read("scenerio.gcx"));
        Assert.Equal(GeomFixtures.Build(Endianness.Big, 0x111111), Read("n000a.geom"));
        Assert.Equal([(1u, 11)], Textures(Read("cache.dlz"), Endianness.Big));
        Assert.False(File.Exists(Path.Combine(result.Folder, "n000a.nv2")));
    }

    [Fact]
    public void What_the_stage_lacks_without_the_other_game_is_reported()
    {
        using var temp = new TempDirectory();

        var result = StageExporter.Export(
            WriteOnlineStage(temp), GameType.MetalGearOnline2, temp.GetPath("out"), targetGame: null);

        Assert.Contains(result.Warnings, warning => warning.Contains("HUD"));
        Assert.DoesNotContain("hud.xml", Lines(File.ReadAllBytes(Path.Combine(result.Folder, "data.cnf"))));
    }

    [Fact]
    public void An_updated_file_that_the_game_ignores_is_not_exported()
    {
        using var temp = new TempDirectory();
        var stage = WriteOnlineStage(temp);
        WriteStage(temp, $"mgo2/o/dl/p/stage/{Name}", Encrypt(("scenerio.gcx", [6, 6, 6])));
        File.WriteAllBytes(temp.GetPath("mgo2/o/dl/.p"), BuildUpdateList(
            $"stage/{Name}/data.cnf", $"stage/{Name}/cache_012000.dar", $"stage/{Name}/cache_012000.dlz"));

        var result = StageExporter.Export(stage, GameType.MetalGearOnline2, temp.GetPath("out"), targetGame: null);

        Assert.Equal(Script, File.ReadAllBytes(Path.Combine(result.Folder, "scenerio.gcx")));
    }

    [Fact]
    public void Nothing_is_written_over_other_files()
    {
        using var temp = new TempDirectory();
        var stage = WriteOnlineStage(temp);
        var before = Snapshot(temp.GetPath("mgo2"));
        WriteStage(temp, $"taken/{Name}", ("keep.txt", Script));

        void Export(string output, GameType game = GameType.MetalGearOnline2) =>
            StageExporter.Export(stage, game, output, targetGame: null);

        Assert.Throws<InvalidOperationException>(() => Export(temp.GetPath("taken")));
        Assert.Throws<InvalidOperationException>(() => Export(temp.GetPath("mgo2/o/stage")));
        Assert.Throws<InvalidOperationException>(() => Export(stage));
        Assert.Throws<NotSupportedException>(() => Export(temp.GetPath("out"), GameType.MetalGearSolid4));
        Assert.Equal(before, Snapshot(temp.GetPath("mgo2")));
        Assert.False(Directory.Exists(temp.GetPath("out/" + Name)));
    }

    [Fact]
    public void A_list_that_names_a_file_outside_the_stage_is_refused()
    {
        using var temp = new TempDirectory();
        var stage = WriteStage(temp, $"stage/{Name}", ("data.cnf", Text([".cache", "x/../../secret.gcx"])));

        Assert.Throws<InvalidDataException>(() =>
            StageExporter.Export(stage, GameType.MetalGearOnline2, temp.GetPath("out"), targetGame: null));
    }

    /// <summary>A stage with the files of an update beside those of the release, encrypted as the game has them.</summary>
    private static string WriteOnlineStage(TempDirectory temp)
    {
        var dci = new DciFile();
        var entry = new DciEntry(Hash("skin"), (ushort)DldPriority.Main);
        entry.Set(2, 0);
        entry.Set(0, -1);
        dci.Entries.Add(entry);
        using var names = new MemoryStream();
        dci.Save(names, Endianness.Big);

        var released = Encrypt(
            ("data.cnf", Text([".cache", "stale.gcx"])),
            ("cache.qar", Qar(("other.txn", TextureList("other", "second")))),
            ("cache.dar", Dar(("list.txn", TextureList("list", "first")), ("square.mdn", Model("list", "first")), ("walk.la2", Script))),
            ("cache.vfp", Shaders),
            ("cache.dci", names.ToArray()),
            ("cache.dlz", TextureData(".dlz", ("skin", 0, DldPriority.Main, 10), ("skin", 1, DldPriority.Main, 11))),
            ("n000a.geom", GeomFixtures.Build(Endianness.Big, 0x111111)),
            ("scenerio.gcx", Script));
        var update = Encrypt(
            ("data.cnf", Text(Manifest)),
            ("cache_012000.dar", Dar(("walk.la2", Script))),
            ("cache_012000.dlz", TextureData(".dlz", ("skin", 2, DldPriority.Main, 22))));
        WriteStage(temp, $"mgo2/o/stage/{Name}", released);
        return WriteStage(temp, $"mgo2/o/dl/p/stage/{Name}", update);
    }

    /// <summary>The same stage of the Arcade version, which has navigation and lists the data of its HUD.</summary>
    private static string WriteArcadeGame(TempDirectory temp)
    {
        WriteStage(temp, $"arcade/cdrom.img/stage/{Name}",
            ("data.cnf", Text([".cache", "n000a.geom", "n000a.nv2", ".cache", "scenerio.gcx", "hud.xml", "?loading.afp"])),
            ("n000a.geom", GeomFixtures.Build(Endianness.Little, 0x111111)),
            ("n000a.nv2", NavigationFixtures.Nv2()),
            ("scenerio.gcx", Script));
        return temp.GetPath("arcade");
    }

    private static (string, byte[])[] Encrypt(params (string Name, byte[] Data)[] files)
    {
        var crypto = new CryptoService();
        return files.Select(file => (file.Name, crypto.Encrypt(file.Data, $"stage/{Name}"))).ToArray();
    }

    private static byte[] Text(string[] lines) => Encoding.Latin1.GetBytes(string.Join('\n', lines) + "\n");

    private static string[] Lines(byte[] text) => Encoding.Latin1.GetString(text).TrimEnd('\n').Split('\n');

    private static (uint, int)[] Textures(byte[] dlz, Endianness order)
    {
        using var unpacked = new MemoryStream();
        new DlzFile(new MemoryStream(dlz), order).Unpack(unpacked);
        unpacked.Position = 0;
        return new DldFile(unpacked, order).Textures.Select(t => (t.EntryNumber, (int)t.Data[0])).ToArray();
    }

    private static string[] Snapshot(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(path => $"{path} {Convert.ToHexString(File.ReadAllBytes(path))}")
        .ToArray();
}
