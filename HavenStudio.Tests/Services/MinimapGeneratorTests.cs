using System.Globalization;
using System.Text.RegularExpressions;
using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Dds;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Txn;
using HavenStudio.Navigation;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using HavenStudio.Utils;
using OpenTK.Mathematics;
using static HavenStudio.Tests.TestSupport.GameFixtures;

namespace HavenStudio.Tests.Services;

public sealed class MinimapGeneratorTests
{
    static MinimapGeneratorTests() => SettingsStore.Current.IsTemporary = true;

    /// <summary>The picture has this many pixels in each direction, and a pixel is <see cref="Pixel"/> wide.</summary>
    private const int Size = 32;
    private const float Pixel = 400;
    private const ulong Player = GeoCollisionAttributes.Player;

    private static readonly MinimapPlane Plane = new(1 / (Size * Pixel), 0, 1 / (Size * Pixel), 0);
    private static readonly MinimapRange Everything = new(-100000, 100000);

    [Fact]
    public void Ground_is_faint_and_has_an_outline_that_is_stronger_on_the_main_floor()
    {
        var ground = Find([.. Floor(8, 8, 24, 24, 0)], At(10, 10, 0));

        var main = Paint(ground, isMain: true);
        Assert.Equal([0, 0, 255, 255, 26, 26], Row(main, 16)[4..10]);
        Assert.Equal([26, 26, 255, 255, 0, 0], Row(main, 16)[22..28]);
        var other = Paint(ground, isMain: false);
        Assert.Equal([0, 0, 0, 255, 26, 26], Row(other, 16)[4..10]);
    }

    [Fact]
    public void Walls_are_lines_and_low_things_have_a_weaker_one()
    {
        var ground = Find(
            [
                .. Floor(4, 4, 28, 28, 0),
                .. Wall(16, 4, 16, 20, 0, 3000),
                .. Box(8, 22, 12, 26, 1000),
                .. Box(20, 22, 24, 26, 4000)
            ],
            At(6, 6, 0));

        var picture = Paint(ground);
        Assert.Equal(1, Row(picture, 10)[13..20].Count(alpha => alpha == 255));
        // A player can look over the first box, but not over the second.
        Assert.Contains((byte)84, Row(picture, 24)[6..14]);
        Assert.DoesNotContain((byte)255, Row(picture, 24)[6..14]);
        Assert.Contains((byte)255, Row(picture, 24)[18..26]);
        Assert.Equal(0, Row(picture, 24)[22]);
    }

    [Fact]
    public void Things_that_do_not_stop_players_are_not_drawn()
    {
        var ground = Find([.. Floor(4, 4, 28, 28, 0), .. Wall(16, 4, 16, 28, 0, 3000, GeoCollisionAttributes.Bullet)], At(6, 6, 0));

        Assert.All(Row(Paint(ground), 16)[6..26], alpha => Assert.Equal(26, alpha));
    }

    [Fact]
    public void Roofs_are_found_but_do_not_belong_to_the_map()
    {
        var spawns = Enumerable.Range(0, 120).Select(index => At(6 + index % 12, 6 + index / 12, 0));
        var ground = Find([.. Floor(4, 4, 28, 28, 0), .. Floor(4, 4, 28, 28, 9000)], [.. spawns, At(9, 9, 9000)]);

        Assert.Equal(2, ground.Areas.Count);
        // One marker on a flat roof is an accident.
        Assert.Equal(0, Assert.Single(ground.Areas, area => area.IsPlayable).Lowest, 100f);
    }

    [Fact]
    public void Floors_above_each_other_are_separated_where_nobody_walks()
    {
        var ground = Find(
            [
                .. Floor(4, 4, 28, 28, 0),
                .. Floor(4, 4, 16, 28, 4000),
                .. Slope(16, 12, 28, 16, 4000, 0, Player | GeoCollisionAttributes.Stairway)
            ],
            At(6, 6, 0), At(6, 6, 4000));
        var areas = ground.Areas.Where(area => area.IsPlayable).ToArray();

        var floors = MinimapFloors.Suggest(ground, areas, 2);

        Assert.Equal(2, floors.Count);
        Assert.Equal(floors[0].To, floors[1].From);
        Assert.InRange(floors[0].To, 250, 4000);
        var upper = Paint(ground, floors[1]);
        Assert.Equal(65, Row(upper, 22)[10]);
        Assert.Equal(0, Row(upper, 22)[24]);
        Assert.Equal(26, Row(Paint(ground, floors[0]), 22)[24]);
        // A map with one floor leaves the other pictures empty.
        var three = MinimapFloors.Suggest(Find([.. Floor(4, 4, 28, 28, 0)], At(6, 6, 0)), areas, 3);
        Assert.Equal(3, three.Count);
    }

    [Theory]
    [InlineData(28, 12, "-, 0, 4000")]
    [InlineData(12, 28, "0, 4000, -")]
    public void A_map_with_fewer_floors_than_pictures_is_on_the_main_one(int lower, int upper, string expected)
    {
        var ground = Find([.. Floor(4, 4, lower, 28, 0), .. Floor(4, 4, upper, 28, 4000)], At(6, 6, 0), At(6, 6, 4000));

        var ranges = MinimapFloors.Assign(ground, ground.Areas.ToArray(), 3, main: 1);

        Assert.Equal(expected.Split(", "), ranges.Select(range =>
            range.Contains(0) ? "0" : range.Contains(4000) ? "4000" : range.To > range.From ? "?" : "-"));
    }

    [Fact]
    public void Stairs_are_hatched_across_the_way_up()
    {
        var ground = Find([.. Slope(4, 10, 28, 20, 0, 6000, Player | GeoCollisionAttributes.Stairway)], At(6, 15, 500));

        var picture = Paint(ground);

        // Every third pixel along the way, and the same in every row.
        Assert.Equal(Row(picture, 13)[8..24].Select(alpha => alpha == 255), Row(picture, 16)[8..24].Select(alpha => alpha == 255));
        Assert.Equal([9, 12, 15, 18, 21], Enumerable.Range(8, 16).Where(x => Row(picture, 14)[x] == 255));
    }

    [Theory]
    [InlineData("map_n005a_1F_alp", 1)]
    [InlineData("map_n005a_B1F_alp", -1)]
    [InlineData("map_n013a_2F2_alp", 2)]
    [InlineData("map_n014a_alp", 1)]
    public void The_name_of_a_picture_says_the_floor(string name, int storey) => Assert.Equal(storey, MinimapFloors.GetStorey(name));

    [Fact]
    public void Pictures_keep_their_exact_strengths_as_a_texture()
    {
        var alpha = new byte[Size * Size];
        for (var pixel = 0; pixel < alpha.Length; pixel++)
        {
            alpha[pixel] = (pixel / 5 % 4) switch { 0 => 0, 1 => 26, 2 => 65, _ => 255 };
        }

        var texture = Dxt5Encoder.EncodeWhite(Size, Size, alpha);

        var rgba = DxtDecoder.DecodeToRgba(Size, Size, "DXT5", texture.MainData);
        Assert.Equal(alpha, Enumerable.Range(0, alpha.Length).Select(pixel => rgba[pixel * 4 + 3]));
        Assert.All(Enumerable.Range(0, alpha.Length), pixel => Assert.Equal(255, rgba[pixel * 4]));
        // 16, 8, 4, 2 and 1 pixels, of which the last three need a whole block.
        Assert.Equal((6, (16 + 4 + 1 + 1 + 1) * 16), (texture.MipMapCount, texture.MipData.Length));
    }

    [Fact]
    public void An_unknown_map_has_the_same_scale_in_both_directions()
    {
        GeoEffect[] effects =
        [
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_01"), 2, new Vector3(1000, 0, 0)),
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_02"), 2, new Vector3(5000, 0, 2000))
        ];

        var plane = MinimapSpawns.GetPlane(effects, null);

        Assert.Equal((0, 1), (plane.U(1000), plane.U(5000)));
        Assert.Equal((0.25, 0.75), (plane.V(0), plane.V(2000)));
    }

    [Fact]
    public void A_map_that_lies_somewhere_else_is_fitted_on_the_picture() => SingleThreadPump.Run(async () =>
    {
        // As a new map in the stage of n002a, whose own map is far away.
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n002a",
            ("online_map.txn", WriteList("n002a", "")),
            ("cache.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1)))));
        var before = stage.ReadAllBytes(PathOf(stage, "cache.dld"));
        var away = new Vector3(55000, 0, -30000);
        using var generator = new MinimapGeneratorViewModel(
            stage, Move(Floor(4, 6, 28, 26, 0), away), Effects(away), changes =>
            {
                stage.Edit(changes);
                return Task.CompletedTask;
            });

        await generator.LoadAsync();

        Assert.False(generator.IsScaleKnown);
        Assert.True(generator is { CanUseGameScale: true, HasCode: true, CanApply: true });
        // The ground is 9600 wide and around 6400, 6400. The game shows this map 9638 units large.
        Assert.Equal(-61400, generator.OffsetX, 60.0);
        Assert.Equal(23600, generator.OffsetZ, 60.0);
        Assert.Equal(9638 * (1 - 2.0 / 32) / 9600, generator.ScaleX, 0.02);
        Assert.Equal(generator.ScaleX, generator.ScaleZ);

        await generator.ApplyAsync();
        var scale = new MinimapProjection(generator.ScaleX, generator.ScaleZ, generator.OffsetX, generator.OffsetZ, 9638, 9638);
        Assert.Equal(scale, Assert.Single(MinimapService.Load(stage)).Projection);
        // The picture from before belongs to the values of the game again.
        stage.Edit([new WorkspaceChange(PathOf(stage, "cache.dld"), before)]);
        Assert.Equal(MinimapService.FindGameScale("n002a"), Assert.Single(MinimapService.Load(stage, withEmpty: true)).Projection);

        generator.UseGameScale();
        await WaitAsync(generator);
        Assert.True(generator is { IsScaleKnown: true, CanUseGameScale: false, HasCode: false });
        Assert.Contains("not on the picture", generator.ScaleText);
        await generator.FitAsync();
        Assert.Equal(scale.ScaleX, generator.ScaleX);
    });

    [Theory]
    [InlineData("n002a", 9638, 9638)]
    [InlineData("n012a", 16384, 8192)]
    [InlineData("n014a", 8192, 8192)]
    public void The_code_puts_players_where_the_picture_shows_them(string stage, double canvasWidth, double canvasHeight)
    {
        var set = MinimapSet.Find(stage)!;
        var (size, centre) = (new Vector2(48372, 64093), new Vector2(55209, -30549));
        var projection = new MinimapProjection(0.11, 0.11, -57000, 31000, canvasWidth, canvasHeight);
        var plane = MinimapSpawns.GetPlane([], projection);

        var code = MinimapCode.Create(stage, set, projection, size, centre, new Vector2(48000, 64000), -250, 8500);

        Assert.Equal($"{{\"{stage}\", 0.11f, 0.11f, -57000.0f, 31000.0f}},", code.FullMap);
        Assert.Equal(string.Empty, code.Hint);
        Assert.StartsWith($"{{\"{stage}\", {{\"map_{stage}_alp\"}}, {{}}, Alphas::kNone, ", code.SmallMap);
        Assert.EndsWith($"kScaleNear, {(stage == "n012a" ? "true" : "false")}, 9350, 600}},", code.SmallMap);
        var v = Regex.Matches(code.SmallMap!, @"(-?[\d.]+)f").Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
        foreach (var player in new[] { new Vector2(55209, -30549), new Vector2(36276, -58363), new Vector2(77581, 450) })
        {
            // The calculation of UpdateMap in minimap.cpp. The player is in the middle of the part that it shows.
            var isHalf = stage == "n012a";
            var u = (v[2] + player.X - centre.X) / (v[0] * size.X * 0.5) * 0.5 + 0.5 + (isHalf ? 0.25 : 0) + v[5];
            var w = isHalf ? v[4] * 0.5 : v[4];
            Assert.Equal(plane.U(player.X), u + w / 2, 0.0005);
            Assert.Equal(plane.V(player.Y), (v[3] + player.Y - centre.Y) / (v[1] * size.Y * 0.5) * 0.5 + v[6] + v[4] / 2, 0.0005);
        }
        // The disc is 1712 units large, at 0.052 units for each millimetre.
        Assert.Equal(2 * 1712 / 0.052 * 0.11 / canvasHeight, v[4], 0.0001);
    }

    [Fact]
    public void The_code_for_the_maps_of_the_game_is_close_to_what_the_game_has()
    {
        // n005a: 1.05, 1.185, 1500, 1200, 0.95, -0.475, 0.025, 5920 and -4200.
        var code = MinimapCode.Create(
            "n005a", MinimapSet.Find("n005a")!, MinimapService.FindGameScale("n005a")!.Value,
            new Vector2(100000, 90000), new Vector2(-4000, -4000), new Vector2(95000, 80000), -5000, 5300);

        Assert.Equal(
            "{\"n005a\", {\"map_n005a_1F_alp\", \"map_n005a_2F_alp\", \"map_n005a_B1F_alp\"}, {}, Alphas::kRestHalf, " +
            "1.05026f, 1.13778f, 1500.0f, 1500.0f, 1.01326f, -0.50663f, -0.00663f, kScaleDefault, false, 6150, -4150},",
            code.SmallMap);
    }

    [Theory]
    [InlineData(4, 5, true)]
    [InlineData(1, 5, false)]
    [InlineData(0, 0, false)]
    public void A_scale_belongs_to_a_map_when_most_start_points_are_on_the_picture(int inside, int count, bool expected)
    {
        var spawns = Enumerable.Range(0, count).Select(index => index < inside ? At(6, 6, 0) : new Vector3(90000, 0, 0)).ToArray();

        Assert.Equal(expected, MinimapFit.IsOnPicture(spawns, Plane));
    }

    [Fact]
    public void A_map_around_the_origin_has_no_negative_zero()
    {
        var projection = MinimapFit.Find([], [], [new Vector3(-9000, 0, -9000), new Vector3(9000, 0, 9000)], Size, Size, 8192, 8192);

        Assert.Equal("0, 0", FormattableString.Invariant($"{projection.OffsetX}, {projection.OffsetZ}"));
    }

    [Fact]
    public void Only_the_small_map_shares_its_values_with_the_variants_of_a_map()
    {
        var code = MinimapCode.Create(
            "n002b", MinimapSet.Find("n002b")!, new MinimapProjection(0.1, 0.1, 0, 0, 9638, 9638),
            new Vector2(80000), Vector2.Zero, new Vector2(80000), 0, 0);

        Assert.StartsWith("{\"n002b\", ", code.FullMap);
        Assert.StartsWith("{\"n002a\", ", code.SmallMap);
    }

    [Fact]
    public void A_new_stage_needs_more_than_the_lines_and_the_size_markers()
    {
        var code = MinimapCode.Create(
            "n030b", MinimapSet.Choices[0], new MinimapProjection(0.1, 0.1, 0, 0, 8192, 8192), null, null, new Vector2(80000), 0, 0);

        Assert.StartsWith("{\"n030b\", ", code.FullMap);
        Assert.Null(code.SmallMap);
        Assert.Contains("return \"n014a\" for n030b", code.Hint);
    }

    [Fact]
    public void A_map_with_the_pictures_of_another_one_gets_a_scale_of_its_own() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n999a", ("online_map.txn", WriteList("n006a", "_1F", "_2F")), ("cache.dld", WriteTextures())));
        var away = new Vector3(500000, 0, -300000);
        var collision = Move(Floor(4, 4, 28, 28, 0), away);
        GeoEffect[] effects =
        [
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_01"), 2, away),
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_02"), 2, away + new Vector3(Size * Pixel, 0, Size * Pixel)),
            GeomFixtures.Marker(Hash("START"), 2, away, GeomFixtures.Marker(1, 2, away + At(6, 6, 0)))
        ];
        using var generator = new MinimapGeneratorViewModel(stage, collision, effects, _ => Task.CompletedTask);

        await generator.LoadAsync();

        Assert.False(generator.IsScaleKnown);
        Assert.Equal(-500000 - Size * Pixel / 2, generator.OffsetX, 1.0);
        Assert.False(generator.HasMessage);
        Assert.True(generator.CanApply);
    });

    [Fact]
    public void The_generator_replaces_the_pictures_of_the_stage() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        DictionaryFile.Lookup[Hash("map_test_1F_alp")] = "map_test_1F_alp";
        DictionaryFile.Lookup[Hash("map_test_2F_alp")] = "map_test_2F_alp";
        var stage = await OpenAsync(WriteStage(temp, "n999a",
            ("online_map.txn", WriteList("test", "_1F", "_2F")),
            ("cache.dld", WriteTextures()),
            ("other.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1)))));
        var before = stage.ReadAllBytes(PathOf(stage, "cache.dld"));
        NavTriangle[] collision = [.. Floor(4, 4, 28, 28, 0), .. Floor(4, 4, 12, 28, 4000), .. Floor(16, 4, 28, 16, 9000)];
        GeoEffect[] effects =
        [
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_01"), 2, Vector3.Zero),
            GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_02"), 2, new Vector3(Size * Pixel, 0, Size * Pixel)),
            GeomFixtures.Marker(Hash("START"), 2, Vector3.Zero, [.. Enumerable.Range(0, 5).SelectMany(index => new[]
            {
                GeomFixtures.Marker(1, 2, At(6 + index, 6, 0)), GeomFixtures.Marker(2, 2, At(6 + index, 8, 4000))
            })])
        ];
        IReadOnlyList<WorkspaceChange> applied = [];
        using var generator = new MinimapGeneratorViewModel(stage, collision, effects, changes =>
        {
            applied = changes;
            stage.Edit(changes);
            return Task.CompletedTask;
        });

        await generator.LoadAsync();
        await generator.Work;

        Assert.False(generator.IsScaleKnown);
        Assert.Equal([1, 2], generator.Floors.Select(floor => floor.Storey));
        Assert.Equal(generator.Floors[0].To, generator.Floors[1].From);
        Assert.NotNull(generator.Picture);

        // A roof can be added with a click, and left out again.
        generator.SelectedFloor = generator.Floors[1];
        generator.Floors[1].To = 9500;
        await generator.Work;
        var plain = generator.Picture!.Rgba;
        Click(generator, At(22, 9, 0));
        await generator.Work;
        Assert.NotEqual(plain, generator.Picture!.Rgba);
        Click(generator, At(22, 9, 0));
        await generator.Work;
        Assert.Equal(plain, generator.Picture!.Rgba);

        generator.Floors[0].IsWritten = false;
        await generator.ApplyAsync();

        Assert.DoesNotContain(applied, change => change.Path.FileName == "other.dld");
        var written = MinimapService.Load(stage);
        Assert.All(Alpha(written, "1F"), alpha => Assert.Equal(7, alpha));
        Assert.Equal(65, Alpha(written, "2F")[PixelOf(generator, At(8, 16, 0))]);
        Assert.Equal(0, Alpha(written, "2F")[PixelOf(generator, At(20, 24, 0))]);
        stage.Edit([new WorkspaceChange(PathOf(stage, "cache.dld"), before)]);
        Assert.All(Alpha(MinimapService.Load(stage), "2F"), alpha => Assert.Equal(7, alpha));
    });

    [Theory]
    [InlineData("n005a", "map_n005a_B1F_alp map_n005a_1F_alp map_n005a_2F_alp")]
    [InlineData("n018a", "map_moses_1F_alp map_moses_2F_alp")]
    [InlineData("n012b", "map_n012a_alp")]
    [InlineData("n022a", "map_n014a_alp")]
    [InlineData("n024a", "map_n006a_B1F_alp map_n006a_1F_alp map_n006a_2F_alp")]
    public void The_pictures_of_a_map_have_the_names_that_the_game_looks_for(string stage, string names) =>
        Assert.Equal(names.Split(' ').Order(), MinimapSet.Find(stage)!.Names.Order());

    [Fact]
    public void A_new_map_can_choose_between_the_sets_of_the_plugin()
    {
        Assert.Null(MinimapSet.Find("n999a"));
        Assert.Null(MinimapSet.Find("s01a10l"));
        Assert.Equal(["n014a", "n006a"], MinimapSet.Choices.Select(set => set.Map));
    }

    [Fact]
    public void A_map_without_a_minimap_gets_the_list_the_pictures_and_the_grid() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n999a",
            ("cache.qar", Qar(("stage_01.txn", TextureList("stage_01", "wall")))),
            ("cache.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1))),
            ("cache_nodld.dld", TextureData(".dld", ("other", 0, DldPriority.Main, 1)))));
        var count = stage.Snapshot!.Files.Count;
        using var generator = new MinimapGeneratorViewModel(stage, Floor(4, 4, 28, 28, 0), Effects(), changes =>
        {
            stage.Edit(changes);
            return Task.CompletedTask;
        });

        await generator.LoadAsync();
        Assert.True(generator is { IsNew: true, HasChoice: true, CanApply: true });
        Assert.Equal("map_n014a_alp", Assert.Single(generator.Floors).Name);
        generator.SelectedSet = generator.Sets[1];
        await WaitAsync(generator);
        Assert.Equal([-1, 1, 2], generator.Floors.Select(floor => floor.Storey));
        // The map has only one floor, which is on the main picture.
        Assert.Equal([false, true, false], generator.Floors.Select(floor => floor.To > floor.From));
        Assert.All(generator.Floors, floor => Assert.False(floor.CanStay));
        await generator.ApplyAsync();

        // The other archives stay as they are.
        Assert.Equal(count + 1, stage.Snapshot!.Files.Count);
        Assert.Single(TextureContainer.Read(stage, PathOf(stage, "cache.dld")).Textures);
        var written = MinimapService.Load(stage);
        Assert.Equal(["map_n006a_1F_alp", "map_n006a_2F_alp", "map_n006a_B1F_alp"], written.Select(picture => picture.Label));
        Assert.Contains((byte)26, Alpha(written, "_1F_alp"));

        // As in the lists of the game, but for the places of the data, which are in the other file.
        using var stream = stage.OpenRead(PathOf(stage, "online_map.txn"));
        var list = new TxnFile(stream, Endianness.Big);
        Assert.Equal(0x160u, list.Header.Flags);
        Assert.Equal(
            new[] { "map_n006a_1F_alp", "map_n006a_2F_alp", "map_n006a_B1F_alp", "map_n006a_grid_alp" }.Select(Hash),
            list.ImageInfo.Select(info => info.TexId));
        Assert.All(list.ImageInfo, info => Assert.Equal((4u, Hash("online_map"), 256, 256), (info.Flag, info.TriId, info.Width, info.Height)));
        Assert.All(list.Images, image => Assert.Equal((11, 0xF1), (image.FourCC, image.Flag)));
        var data = TextureContainer.Read(stage, PathOf(stage, "cache_nodld.dld")).Textures.Where(texture => texture.HashId == Hash("online_map"));
        Assert.Equal(8, data.Count());

        // Drawn a second time, everything is there already.
        await generator.ApplyAsync();
        Assert.Equal(count + 1, stage.Snapshot!.Files.Count);
        Assert.Equal(3, MinimapService.Load(stage).Count);
    });

    [Fact]
    public void Pictures_that_the_list_has_but_not_the_data_are_added() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n014a",
            ("online_map.txn", WriteList("n006a", "_1F", "_grid")),
            ("cache.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1)))));
        Assert.Empty(MinimapService.Load(stage));
        using var generator = new MinimapGeneratorViewModel(stage, Floor(4, 4, 28, 28, 0), Effects(), changes =>
        {
            stage.Edit(changes);
            return Task.CompletedTask;
        });

        await generator.LoadAsync();
        Assert.False(generator.IsNew || Assert.Single(generator.Floors).CanStay);
        await generator.ApplyAsync();

        Assert.Equal("map_n006a_1F_alp", Assert.Single(MinimapService.Load(stage)).Label);
        Assert.Equal(4, TextureContainer.Read(stage, PathOf(stage, "cache.dld")).Textures.Count(texture => texture.HashId == Hash("online_map")));
    });

    [Fact]
    public void A_list_that_cannot_be_read_is_not_replaced_by_a_new_one() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n005a",
            ("online_map.txn", [.. new byte[8], .. Enumerable.Repeat((byte)0x7F, 0x40)]),
            ("cache.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1)))));
        using var generator = new MinimapGeneratorViewModel(stage, Floor(4, 4, 28, 28, 0), Effects(), _ => Task.CompletedTask);

        await generator.LoadAsync();

        Assert.False(generator.IsNew || generator.CanApply || generator.IsBusy);
        Assert.Contains("could not be read", generator.Message);
    });

    [Fact]
    public void A_list_outside_of_an_archive_is_added_to_the_manifest() => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n005a",
            ("data.cnf", ".cache\r\nstage_01.txn\r\n.delayload\r\ncache.dld\r\n"u8.ToArray()),
            ("stage_01.txn", TextureList("stage_01", "wall")),
            ("cache.dld", TextureData(".dld", ("wall", 0, DldPriority.Main, 1)))));
        var pictures = MinimapSet.Find("n005a")!.Names.ToDictionary(Hash, _ => new byte[256 * 256]);

        stage.Edit(MinimapService.BuildChanges(stage, pictures, MinimapSet.Find("n005a")));

        Assert.Equal(3, MinimapService.Load(stage).Count);
        Assert.Equal(
            ".cache\r\nstage_01.txn\r\nonline_map.txn\r\n.delayload\r\ncache.dld\r\n",
            System.Text.Encoding.ASCII.GetString(stage.ReadAllBytes(PathOf(stage, "data.cnf"))));
    });

    [Fact]
    public async Task A_stage_without_a_place_for_textures_says_so()
    {
        using var temp = new TempDirectory();
        var stage = await OpenAsync(WriteStage(temp, "n005a", ("a.txt", [1]), ("stage_01.txn", TextureList("stage_01", "wall"))));

        var problem = Assert.Throws<InvalidOperationException>(
            () => MinimapService.BuildChanges(stage, new Dictionary<uint, byte[]>(), MinimapSet.Find("n005a")));

        Assert.Contains(".dlz", problem.Message);
    }

    [Fact]
    public void The_grid_goes_around_the_map_with_a_cross_at_every_corner_of_a_field()
    {
        const int size = 256;
        var floor = new byte[size * size];
        for (var y = 80; y < 180; y++)
        {
            floor.AsSpan(y * size + 26, 201).Fill(26);
        }

        var grid = MinimapGrid.Paint(size, size, [floor]);

        // From 20 to 232 and from 74 to 185: five fields of 42 pixels, and three of 37.
        Assert.Equal(20, Array.IndexOf(grid[(74 * size)..(75 * size)], (byte)48));
        Assert.Equal(232, Array.LastIndexOf(grid[(74 * size)..(75 * size)], (byte)48));
        Assert.Equal(185, Array.LastIndexOf(grid, (byte)48) / size);
        Assert.All(Enumerable.Range(-3, 7), arm => Assert.Equal(48, grid[(111 + arm) * size + 62]));
        Assert.All(Enumerable.Range(-3, 7), arm => Assert.Equal(48, grid[111 * size + 62 + arm]));
        Assert.Equal(0, grid[111 * size + 66]);
        Assert.Contains((byte)141, grid);
        Assert.All([0, 255], corner => Assert.Equal(0, grid[corner * size + corner]));
    }

    private static byte[] Alpha(IReadOnlyList<MinimapService.MinimapTexture> pictures, string floor) => pictures
        .Single(picture => picture.Label.Contains(floor)).Rgba
        .Where((_, index) => index % 4 == 3)
        .ToArray();

    private static WorkspacePath PathOf(WorkspaceCatalog stage, string name) =>
        stage.Snapshot!.Files.Single(file => file.Name == name).Path;

    /// <summary>Where a place of the world is on the picture of the generator.</summary>
    private static (double U, double V) PlaceOf(MinimapGeneratorViewModel generator, Vector3 place)
    {
        var plane = MinimapSpawns.GetPlane([], new MinimapProjection(
            generator.ScaleX, generator.ScaleZ, generator.OffsetX, generator.OffsetZ, 8192, 8192));
        return (plane.U(place.X), plane.V(place.Z));
    }

    private static void Click(MinimapGeneratorViewModel generator, Vector3 place)
    {
        var (u, v) = PlaceOf(generator, place);
        generator.ToggleArea(u, v);
    }

    private static int PixelOf(MinimapGeneratorViewModel generator, Vector3 place)
    {
        var (u, v) = PlaceOf(generator, place);
        return (int)(v * Size) * Size + (int)(u * Size);
    }

    /// <summary>Until the calculation is done that a change has started.</summary>
    private static async Task WaitAsync(MinimapGeneratorViewModel generator)
    {
        while (generator.IsBusy)
        {
            await generator.Work;
        }
    }

    /// <summary>A stage that is as large as the picture, with spawns on the ground.</summary>
    private static GeoEffect[] Effects(Vector3 place = default) =>
    [
        GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_01"), 2, place),
        GeomFixtures.Marker(Hash("PRP_STAGE_SIZE_02"), 2, place + new Vector3(Size * Pixel, 0, Size * Pixel)),
        GeomFixtures.Marker(Hash("PRP_STAGE_CENTER"), 2, place + new Vector3(Size * Pixel / 2, 0, Size * Pixel / 2)),
        GeomFixtures.Marker(Hash("START"), 2, place, GeomFixtures.Marker(1, 2, place + At(8, 8, 0)))
    ];

    private static NavTriangle[] Move(NavTriangle[] triangles, Vector3 by) => Array.ConvertAll(triangles, triangle => triangle with
    {
        X0 = triangle.X0 + by.X, X1 = triangle.X1 + by.X, X2 = triangle.X2 + by.X,
        Z0 = triangle.Z0 + by.Z, Z1 = triangle.Z1 + by.Z, Z2 = triangle.Z2 + by.Z
    });

    private static byte[] WriteList(string stage, params string[] pictures)
    {
        var list = new TxnFile();
        foreach (var name in pictures.Select(picture => $"map_{stage}{picture}_alp"))
        {
            var info = new TxnInfo(Hash(name), Hash("online_map"), Size, Size, 0, 0, 0, 1, 1, 0, 0);
            list.Images.Add(new TxnImage(Size, Size, 11, 1, 0, 0));
            list.ImageInfo.Add(info);
            list.IndexLookup[info] = list.Images.Count - 1;
        }
        using var stream = new MemoryStream();
        list.Save(stream, Endianness.Big);
        return stream.ToArray();
    }

    private static byte[] WriteTextures()
    {
        var data = new DldFile();
        var texture = Dxt5Encoder.EncodeWhite(Size, Size, Enumerable.Repeat((byte)7, Size * Size).ToArray());
        foreach (var image in new uint[] { 0, 1 })
        {
            data.Textures.Add(new DldTexture(
                2, DldPriority.Main, Hash("online_map"), 0, (uint)texture.MainData.Length, 1, image, texture.MainData));
        }
        using var stream = new MemoryStream();
        data.Save(stream, Endianness.Big);
        return stream.ToArray();
    }

    private static MinimapGround Find(NavTriangle[] collision, params Vector3[] spawns) =>
        MinimapGround.Find(collision, spawns, Plane, Size, Size);

    private static byte[] Paint(MinimapGround ground, bool isMain = true) => Paint(ground, Everything, isMain);

    private static byte[] Paint(MinimapGround ground, MinimapRange range, bool isMain = true) =>
        MinimapPainter.Paint(ground, ground.Areas.Where(area => area.IsPlayable), range, 0, isMain);

    private static byte[] Row(byte[] picture, int row) => picture[(row * Size)..((row + 1) * Size)];

    /// <summary>A place in pixels of the picture.</summary>
    private static Vector3 At(float x, float z, float height) => new((x + 0.5f) * Pixel, height, (z + 0.5f) * Pixel);

    private static NavTriangle[] Floor(float left, float top, float right, float bottom, float height, ulong attribute = Player) =>
        Slope(left, top, right, bottom, height, height, attribute);

    private static NavTriangle[] Slope(
        float left, float top, float right, float bottom, float from, float to, ulong attribute) => Quad(
        new Vector3(left * Pixel, from, top * Pixel), new Vector3(right * Pixel, to, top * Pixel),
        new Vector3(right * Pixel, to, bottom * Pixel), new Vector3(left * Pixel, from, bottom * Pixel), attribute);

    private static NavTriangle[] Wall(
        float x0, float z0, float x1, float z1, float from, float to, ulong attribute = Player) => Quad(
        new Vector3(x0 * Pixel, from, z0 * Pixel), new Vector3(x1 * Pixel, from, z1 * Pixel),
        new Vector3(x1 * Pixel, to, z1 * Pixel), new Vector3(x0 * Pixel, to, z0 * Pixel), attribute);

    private static NavTriangle[] Box(float left, float top, float right, float bottom, float height) =>
    [
        .. Floor(left, top, right, bottom, height), .. Wall(left, top, right, top, 0, height), .. Wall(right, top, right, bottom, 0, height),
        .. Wall(right, bottom, left, bottom, 0, height), .. Wall(left, bottom, left, top, 0, height)
    ];

    private static NavTriangle[] Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, ulong attribute) =>
    [
        new(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z, attribute), new(a.X, a.Y, a.Z, c.X, c.Y, c.Z, d.X, d.Y, d.Z, attribute)
    ];
}
