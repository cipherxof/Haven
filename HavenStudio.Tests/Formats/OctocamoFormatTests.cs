using System.Buffers.Binary;
using HavenStudio.Formats.Octocamo;
using HavenStudio.Tests.TestSupport;
using OpenTK.Mathematics;

namespace HavenStudio.Tests.Formats;

public sealed class OctocamoFormatTests
{
    private const int RowStart = 0x610;
    private static readonly uint[] Patterns = [0x111111, 0x222222];
    private static readonly uint[] Materials = [0xAAAAAA, 0xBBBBBB, 0xCCCCCC];

    [Fact]
    public void Table_says_the_pattern_of_a_material_and_the_colour_of_the_cloth()
    {
        var table = Load(OctocamoFixtures.Table([(0xAAAAAA, 0x111111)], (0x61C291, 0.1f, 0.2f, 0.3f)));

        Assert.Equal(0x111111u, table.GetPattern(0xAAAAAA));
        Assert.Equal(0u, table.GetPattern(0xBBBBBB));
        Assert.True(table.TryGetColour(0x61C291, out var colour));
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), colour);
    }

    [Fact]
    public void Another_pattern_changes_only_the_row_of_the_material()
    {
        var data = OctocamoFixtures.Table([(0xAAAAAA, 0x111111), (0xBBBBBB, 0x111111)]);

        var changed = Load(data).WithPattern(0xBBBBBB, 0x222222, Used(0xAAAAAA, 0xBBBBBB));

        var row = RowStart + 16;
        Assert.Equal(data[..(row + 4)], changed[..(row + 4)]);
        Assert.Equal(0x222222u, BinaryPrimitives.ReadUInt32BigEndian(changed.AsSpan(row + 4)));
        Assert.Equal(data[(row + 8)..], changed[(row + 8)..]);
    }

    [Fact]
    public void A_new_material_takes_the_row_of_an_unused_one_or_a_free_one()
    {
        var data = OctocamoFixtures.Table([(0xAAAAAA, 0x111111), (0xCCCCCC, 0x111111)]);

        var reused = Load(data).WithPattern(0xBBBBBB, 0x222222, Used(0xAAAAAA, 0xBBBBBB));
        var appended = Load(data).WithPattern(0xBBBBBB, 0x222222, Used(0xAAAAAA, 0xBBBBBB, 0xCCCCCC));

        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(reused.AsSpan(4)));
        Assert.Equal(0u, Load(reused).GetPattern(0xCCCCCC));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32BigEndian(appended.AsSpan(4)));
        Assert.Equal(0x111111u, Load(appended).GetPattern(0xCCCCCC));
        Assert.Equal(0x222222u, Load(appended).GetPattern(0xBBBBBB));
        Assert.Equal(data.Length, appended.Length);
    }

    [Fact]
    public void Materials_and_patterns_outside_the_registry_are_refused()
    {
        var table = Load(OctocamoFixtures.Table([(0xAAAAAA, 0x111111)]));

        Assert.Throws<InvalidOperationException>(() => table.WithPattern(0xAAAAAA, 0x333333, Used(0xAAAAAA)));
        Assert.Throws<InvalidOperationException>(() => table.WithPattern(0xDDDDDD, 0x222222, Used(0xDDDDDD)));
    }

    [Fact]
    public void A_material_with_two_different_rows_is_left_alone()
    {
        var table = Load(OctocamoFixtures.Table([(0xAAAAAA, 0x111111), (0xAAAAAA, 0x222222)]));

        Assert.True(table.IsAmbiguous(0xAAAAAA));
        Assert.Equal(0u, table.GetPattern(0xAAAAAA));
        Assert.Throws<InvalidOperationException>(() => table.WithPattern(0xAAAAAA, 0x222222, Used(0xAAAAAA)));
    }

    [Fact]
    public void Pattern_list_has_a_picture_of_each_pattern()
    {
        var pictures = OctocamoPatternFile.Read(OctocamoFixtures.PatternList(Patterns));

        Assert.Equal(Patterns, pictures.Keys.Order());
        Assert.All(pictures.Values, picture =>
            Assert.Equal(OctocamoPatternFile.Size * OctocamoPatternFile.Size * 4, picture.Length));
    }

    [Fact]
    public void A_cut_off_pattern_list_is_refused()
    {
        var file = OctocamoFixtures.PatternList(Patterns);

        Assert.Throws<InvalidDataException>(() => OctocamoPatternFile.Read(file[..0x810]));
    }

    private static OctocamoTable Load(byte[] table) =>
        new(table, OctocamoFixtures.Registry(Patterns, Materials));

    private static HashSet<uint> Used(params uint[] materials) => [.. materials];
}
