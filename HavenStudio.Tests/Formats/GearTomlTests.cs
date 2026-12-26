using HavenStudio.Formats.Gear;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Formats;

public sealed class GearTomlTests
{
    private static readonly GearToml Source = GearToml.Read(GearFixtures.Source);

    [Fact]
    public void All_lists_are_read_with_their_comments()
    {
        Assert.Empty(Source.Problems);
        Assert.Equal(GearFixtures.Source, Source.Text);
        Assert.Equal(["First Camo", "Second Camo"], Source.Camos.Select(camo => camo.Row.Name));
        Assert.Equal(new CamoSide(1, 0xAAAA01, []), Source.CamoPieces.Single().Row.Female);
        var piece = Source.NewPieces.Single();
        Assert.Equal((0x92, 0x21, "beret (emblem)"), (piece.Row.Piece, piece.Row.Like, piece.Note));
        Assert.Null(piece.Row.Female);
        Assert.Equal([0x0ADC00u], Source.SkinColors.Select(skin => skin.Row));
        Assert.Equal(new ColorRow(1, "Own Red", null, new ColorSide(Hue: 300), null), Source.ColorGroups.Single().Colors[1].Row);
    }

    [Fact]
    public void Adding_and_removing_rows_leaves_the_rest_of_the_text_as_it_was()
    {
        AssertUndone(source => source.Add(new CamoRow(0x696903, "Third Camo")), source => source.Remove(source.Camos[^1]));
        AssertUndone(
            source => source.Add(new NewPieceRow(0x93, 0x21, null, new NewPieceSide(0xB00002, 3)), "helmet"),
            source => source.Remove(source.NewPieces[^1]));
        AssertUndone(source => source.AddSkinColor(0x123456, "2"), source => source.Remove(source.SkinColors[^1]));
        AssertUndone(
            source => source.Add(0x92, new ColorRow(2, "Blue", null, new ColorSide(Hue: 500), null)),
            source => source.Remove(source.ColorGroups[0], source.ColorGroups[0].Colors[^1]));

        static void AssertUndone(Func<GearToml, GearToml> add, Func<GearToml, GearToml> remove)
        {
            var added = add(Source);
            Assert.NotEqual(Source.Text, added.Text);
            Assert.Empty(added.Problems);
            Assert.Equal(Source.Text, remove(added).Text);
        }
    }

    [Fact]
    public void A_changed_row_keeps_its_comment_and_its_place()
    {
        var changed = Source.Replace(Source.ColorGroups[0].Colors[1], new ColorRow(1, "Dark Red", null, new ColorSide(Hue: 310), null));

        Assert.Contains("name = \"Dark Red\", male = { hue = 310 } }, # mine", changed.Text);
        Assert.Equal(Source.Text.Split('\n').Length, changed.Text.Split('\n').Length);
    }

    [Fact]
    public void The_first_color_of_a_piece_gets_a_list_of_its_own()
    {
        var added = Source.Add(0x1D, new ColorRow(5, "Night", null, new ColorSide(4, 0xC10005), null), male: 0xAAAA01, note: "cap");

        Assert.StartsWith(Source.Text, added.Text);
        var group = added.ColorGroups[^1];
        Assert.Equal((0x1D, 0xAAAA01u, 0u), (group.Piece, group.Male, group.Female));
        Assert.Equal(0xAAAA09u, added.SetModelTextures(group, 0xAAAA09, 0).ColorGroups[^1].Male);
        Assert.Equal(Source.Text.TrimEnd(), added.Remove(group).Text.TrimEnd());
    }

    [Fact]
    public void Windows_line_ends_stay()
    {
        var source = GearToml.Read(GearFixtures.Source.Replace("\n", "\r\n"));

        var added = source.Add(new CamoRow(0x696903, "Third Camo")).Add(0x1D, new ColorRow(5, "Night", null, new ColorSide(4, 0xC10005), null), 0xAAAA01);

        Assert.DoesNotContain('\n', added.Text.Replace("\r\n", string.Empty));
    }

    [Fact]
    public void Broken_files_are_refused_and_wrong_values_are_reported()
    {
        Assert.Throws<InvalidDataException>(() => GearToml.Read("camos = ["));
        Assert.Contains(GearToml.Read("camos = []").Problems, problem => problem.IsError && problem.Text.Contains("camo_pieces"));
        var wrong = GearToml.Read(GearFixtures.Source.Replace("texture = 0x696901", "texture = 0x1696901"));
        Assert.Contains(wrong.Problems, problem => problem.IsError);
    }
}
