using HavenStudio.Extensions;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Gear;
using HavenStudio.Formats.Mdn;
using HavenStudio.Services.Game;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.GameFixtures;
using static HavenStudio.Tests.TestSupport.SlotFixtures;

namespace HavenStudio.Tests.Services;

public sealed class GearLibraryTests
{
    private static readonly GearPlace Head = GearPlace.Of(0x1D)!;
    private static readonly GearPiece Cap = new(0x1D, Hash("cap"), 1, GearColorKind.Texture, "Cap");

    [Fact]
    public async Task Pages_say_what_they_hold_and_need_of_the_memory()
    {
        using var temp = new TempDirectory();
        var library = await OpenAsync(temp);

        Assert.True(library.HasPages);
        Assert.Equal(3, library.CountPages("head"));
        Assert.Equal(new GearBuffers(16, 0x8000), library.GetBuffers("head"));
        var page = library.GetPage("head", 1)!;
        Assert.Equal([Hash("cap")], page.Models);
        Assert.Equal([Hash("cloth"), Hash("mask"), Hash("pattern")], page.Textures);
        Assert.Equal((0x8000L, true), (page.Buffer, page.MainMemory is > 0 and < 0x8000));
        // Three textures of 8 bytes each.
        Assert.True(page.VideoMemory >= 24, $"{page.VideoMemory} bytes");
        Assert.True(library.HasModel(Hash("cap"), page));
        Assert.False(library.HasModel(Hash("cap"), library.GetPage("head", 2)));
        Assert.Null(library.GetPage("head", 0));
        Assert.Null(library.GetPage("head", 3));
        Assert.Null(library.GetPage("chest", 1));
        Assert.Equal([1, 2], library.GetPages("head").Select(found => found.Number));
    }

    [Fact]
    public async Task Models_that_are_always_loaded_need_no_page()
    {
        using var temp = new TempDirectory();
        var library = await OpenAsync(temp);
        var jacket = new GearPiece(0x0B, Hash("jacket"), 0, GearColorKind.Texture, "Jacket");

        Assert.True(library.HasModel(jacket.Model, page: null));
        Assert.True(library.GetSharedModelSize(jacket.Model) > 0);
        Assert.NotNull(library.Read(GearPlace.Of(0x0B)!, jacket, color: null).Picture);
        Assert.Null(library.Read(GearPlace.Of(0x0B)!, jacket with { Model = 0x123456 }, color: null).Picture);
    }

    [Fact]
    public async Task A_color_replaces_the_pattern_and_tells_when_its_texture_is_not_loaded()
    {
        using var temp = new TempDirectory();
        var library = await OpenAsync(temp);
        Assert.Equal((Hash("pattern"), 0x4321u), library.FindPattern(Head, Cap));

        var plain = Draw(color: null);
        var night = Draw(Color(page: 1, "night"));
        // The page of the other color has another list number, as some pages of SaveMGO do.
        var also = Draw(Color(page: 2, "also_night"));

        Assert.NotEqual(plain, night);
        Assert.Equal(night, also);
        Assert.Equal([Hash("night")], library.Read(Head, Cap, Color(page: 2, "night")).MissingTextures);

        byte[] Draw(GearColor? color)
        {
            var look = library.Read(Head, Cap, color);
            Assert.Empty(look.MissingTextures);
            return look.Picture!.Draw(0, 32, 32);
        }

        static GearColor Color(int page, string texture) =>
            new(0x1D, 0, 0, page, Hash("pattern"), Hash(texture), 0, 0, 0, 0);
    }

    [Fact]
    public async Task A_folder_without_gear_has_no_pages()
    {
        using var temp = new TempDirectory();
        WriteStage(temp, "game/o/stage/n001a", ("crate.mdn", [1]));

        var library = GearLibrary.Open(GameIndex.Scan(temp.GetPath("game")), shared: null, Endianness.Big);

        Assert.False(library.HasPages);
        Assert.Null(library.GetPage("head", 1));
        await Task.CompletedTask;
    }

    /// <summary>A game with one cap in two colors and one jacket.</summary>
    internal static async Task<GearLibrary> OpenAsync(TempDirectory temp)
    {
        var head = Build(
            [
                Resource.TextureList("cap_list", "cloth", "mask", "pattern"), Resource.Model("cap", Clothes()),
                Resource.TextureData(TextureData(".dlz",
                    ("cap_list", 0, DldPriority.Main, 0xAA), ("cap_list", 1, DldPriority.Main, 0xAA), ("cap_list", 2, DldPriority.Main, 0xAA)))
            ],
            [Resource.TextureList("empty_list", "other"), Resource.TextureData(TextureData(".dlz", ("empty_list", 0, DldPriority.Main, 1)))]);
        var colors = Build(
            [Resource.TextureList("night_list", "night"), Resource.TextureData(TextureData(".dlz", ("night_list", 0, DldPriority.Main, 0x18)))],
            [
                new Resource(0x03000000 | Hash("also_list"), TextureList("wrong_list", "also_night")),
                Resource.TextureData(TextureData(".dlz", ("also_list", 0, DldPriority.Main, 0x18)))
            ]);
        File.WriteAllBytes(temp.GetPath("game/o/dl/p/slotdat/slot_online_head.slot"), head.Data);
        // The update replaces this one.
        File.WriteAllBytes(temp.GetPath("game/o/slotdat/slot_online_head.slot"), Build([new Resource(0x0D000001, [1])]).Data);
        File.WriteAllBytes(temp.GetPath("game/o/slotdat/slot_online_head_color.slot"), colors.Data);

        // The time tells the game, and with it the kind of script.
        var script = "gcx timestamp=0x49d307e4\n\nproc 1 {\n    [082bc9] [247b25] \\\n        -h[35a084] $res:0 \\\n        -h[747454] $res:4\n}\n\nmain {\n    @proc1\n}";
        var rows = new[]
        {
            "v 0 0 0", $"v 1 {head.Sectors[0]} 1", $"v 2 {head.Sectors[1]} 1", "v -1 0 0",
            "v 0 0 0", $"v 1 {colors.Sectors[0]} 1", $"v 2 {colors.Sectors[1]} 1", "v -1 0 0"
        };
        WriteStage(temp, "game/o/stage/lobby",
            ("scenerio.gcx", MapFixture.Compile(script, string.Join('\n', rows.Select((row, index) => $"{index} {row}")))));
        WriteStage(temp, "game/o/stage/r_sna01_n",
            ("data.cnf", ".slot slot_online_head 16 524288\r\n.cache\r\n.resident\r\n@resident.qar\r\n"u8.ToArray()),
            ("resident.dar", Dar(("jacket.mdn", Clothes()))));

        var index = GameIndex.Scan(temp.GetPath("game"));
        return GearLibrary.Open(index, await GameFixtures.OpenAsync(index.SharedStage!.Folder), Endianness.Big);
    }

    /// <summary>A square of cloth with a pattern.</summary>
    private static byte[] Clothes()
    {
        var model = Square((int)Hash("cloth"));
        var vertices = model.VertexBuffers[0];
        foreach (var type in new[] { MdnVertexBuffer.TypeTextureCoords0, MdnVertexBuffer.TypeTextureCoords3 })
        {
            var coordinates = vertices.GetElementByType(type);
            coordinates.Format = MdnVertexBuffer.FormatHalfFloat;
            coordinates.GetShortData().AddRange(
                new[] { 0, 0, 1, 0, 1, 1, 0, 1 }.Select(value => BitConverter.HalfToInt16Bits((Half)value)));
            vertices.Elements.Add(coordinates);
        }
        model.Textures.AddRange(new[] { "mask", "pattern" }.Select(name => new MdnTexture { NameHash = (int)Hash(name) }));
        model.Materials[0] = new MdnMaterial
        {
            Flag = 0x13, NameHash = 0x4321, DiffuseIndex = 0, AmbientIndex = 1, FilterIndex = 2, TextureCount = 3,
            UnknownR = BitConverter.HalfToInt16Bits((Half)1)
        };
        using var stream = new MemoryStream();
        MdnFile.Write(stream, model, Endianness.Big);
        return stream.ToArray();
    }
}
