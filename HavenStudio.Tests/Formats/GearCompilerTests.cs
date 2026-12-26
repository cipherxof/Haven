using System.Buffers.Binary;
using HavenStudio.Formats.Gear;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Formats;

public sealed class GearCompilerTests
{
    private static readonly GearToml Source = GearToml.Read(GearFixtures.Source);

    [Fact]
    public void The_file_has_all_rows_and_is_read_back_as_it_was()
    {
        var result = Compile(Source, revision: 7);

        Assert.Empty(result.Problems);
        Assert.Equal(["First Camo", "Second Camo", "Own Red"], result.Bin.Names);
        var data = result.Bin.Build();
        Assert.Equal("GEAR"u8, data.AsSpan(0, 4));
        Assert.Equal((uint)data.Length, BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8)));
        var back = GearBin.Read(data);
        Assert.Equal(7u, back.Revision);
        Assert.Equal(data, back.Build());
        foreach (var section in Enum.GetValues<GearSection>())
        {
            Assert.Equal(result.Bin[section], back[section]);
        }
    }

    [Fact]
    public void A_damaged_file_is_refused()
    {
        var data = Compile(Source).Bin.Build();
        data[^1] ^= 1;

        Assert.Throws<InvalidDataException>(() => GearBin.Read(data));
        Assert.Throws<InvalidDataException>(() => GearBin.Read([1, 2, 3]));
    }

    [Fact]
    public void Mistakes_are_errors_and_colors_that_never_show_are_warnings()
    {
        var hidden = Compile(Source.Add(0x1D, new ColorRow(0, "Night", null, new ColorSide(4, 0xC10005), null), 0xAAAA01));
        Assert.False(hidden.HasErrors);
        Assert.Contains(hidden.Problems, problem => problem.Text.Contains("never shown"));

        Assert.True(Compile(Source.Add(0x1D, new ColorRow(0x11, "Night", null, new ColorSide(4, 0xC10005), null), 0xAAAA01)).HasErrors);
        Assert.True(Compile(Source.Add(new NewPieceRow(0x1D, 0x21, new NewPieceSide(0xB00002, 3), null), "")).HasErrors);
        Assert.True(Compile(Source.Add(new NewPieceRow(0x94, 0x99, new NewPieceSide(0xB00002, 3), null), "")).HasErrors);
    }

    [Fact]
    public void More_new_pieces_than_the_game_has_room_for_are_an_error()
    {
        var source = Source;
        // The first ones are for the head, the others for the chest and waist.
        foreach (var number in Enumerable.Range(0x80, 0x20).Where(number => number != 0x92))
        {
            source = source.Add(new NewPieceRow(number, 0x21, new NewPieceSide((uint)(0xB10000 + number), 3), null), "");
        }
        Assert.False(Compile(source).HasErrors);
        Assert.Equal((32, 32), Compile(source).Room.Where(room => room.Name == "New pieces").Select(room => (room.Used, room.Limit)).Single());

        source = source.Add(new NewPieceRow(0xC0, 0x21, new NewPieceSide(0xB20000, 3), null), "");
        Assert.True(Compile(source).HasErrors);
    }

    [Fact]
    public void Only_changes_that_give_a_saved_number_another_meaning_are_breaking()
    {
        var old = Compile(Source).Bin;

        Assert.Empty(GearCompiler.FindBreakingChanges(old, Compile(Source).Bin));
        Assert.Empty(GearCompiler.FindBreakingChanges(old, Compile(Source.Add(new CamoRow(0x696903, "Third Camo"))).Bin));
        var color = Source.ColorGroups[0].Colors[1];
        Assert.Empty(GearCompiler.FindBreakingChanges(old, Compile(Source.Replace(color, color.Row with { Name = "Dark Red" })).Bin));

        var other = new ColorRow(1, "Blue", null, new ColorSide(Hue: 500), null);
        Assert.Contains("Own Red", GearCompiler.FindBreakingChanges(old, Compile(Source.Replace(color, other)).Bin).Single());
        Assert.NotEmpty(GearCompiler.FindBreakingChanges(old, Compile(Source.Remove(Source.Camos[0])).Bin));
        Assert.NotEmpty(GearCompiler.FindBreakingChanges(old, Compile(Source.Remove(Source.ColorGroups[0]).Remove(Source.NewPieces[0])).Bin));
    }

    [Fact]
    public void The_source_code_of_the_plugin_has_the_same_bytes()
    {
        var data = Compile(Source).Bin.Build();

        var numbers = GearBin.ToSourceCode(data).Split([',', ' ', '\n', '\r', '\t', '{', '}', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.StartsWith("0x", StringComparison.Ordinal))
            .Select(word => Convert.ToUInt32(word, 16)).ToArray();

        Assert.Equal(data, numbers.Length == data.Length
            ? numbers.Select(number => (byte)number).ToArray()
            : numbers.SelectMany(number => new[] { (byte)(number >> 24), (byte)(number >> 16), (byte)(number >> 8), (byte)number }).ToArray());
    }

    [Fact]
    public void The_gear_of_the_game_comes_with_Haven()
    {
        var stock = StockGear.Current;

        Assert.Equal("Beret", stock.GetPieces(GearGender.Male)[0x21].Name);
        Assert.All(stock.GetPieces(GearGender.Male).Keys.Concat(stock.GetPieces(GearGender.Female).Keys), number => Assert.NotNull(GearPlace.Of(number)));
        Assert.NotEmpty(stock.FitRules);
    }

    private static GearCompiler.Result Compile(GearToml source, uint revision = 1) =>
        GearCompiler.Compile(source, GearFixtures.Stock, revision);
}
