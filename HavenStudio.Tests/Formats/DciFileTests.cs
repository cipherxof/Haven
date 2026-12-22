using HavenStudio.Extensions;
using HavenStudio.Formats.Dci;
using HavenStudio.Formats.Dld;

namespace HavenStudio.Tests.Formats;

public sealed class DciFileTests
{
    /// <summary>A table with an unused entry, two lists without one, unknown header values and bytes at the end.</summary>
    private static readonly byte[] Sample = Convert.FromHexString(
        "00F5B405" + "00001234" + "00000003" + "00000007" +
        "00AAAAAA" + "00000034" + "0003" + "0003" +
        "00BBBBBB" + "00000000" + "0000" + "0000" +
        "00CCCCCC" + "00000001" + "0000" + "0000" +
        "01320000" + "00010001" + "0000FFFF" +
        "DEADBEEF");

    [Fact]
    public void A_file_that_is_saved_without_a_change_stays_the_same() => Assert.Equal(Sample, Save(Read(Sample)));

    [Fact]
    public void Entries_belong_to_the_images_that_the_game_gives_them()
    {
        var index = new DciIndex([Read(Sample)]);
        var table = index.Find(0xAAAAAA, DldPriority.Mipmaps)!;

        // An entry that the table does not name belongs to the image with its number.
        Assert.Equal([0, 1, -1, 7], new uint[] { 0x132, 1, 0, 7 }.Select(table.ImageOf));
        Assert.Equal(5, index.Find(0xBBBBBB, DldPriority.Main)!.ImageOf(5));
        Assert.Equal(-1, index.Find(0xCCCCCC, DldPriority.Main)!.ImageOf(5));
        Assert.Null(index.Find(0xAAAAAA, DldPriority.Main));
        Assert.Null(index.Find(0xDDDDDD, DldPriority.Main));
    }

    [Fact]
    public void Bytes_between_the_tables_stay()
    {
        // Some files of the game leave four bytes free before a table.
        var data = Convert.FromHexString(
            "00F5B405" + "00001000" + "00000002" + "00000000" +
            "00AAAAAA" + "00000028" + "0000" + "0001" +
            "00BBBBBB" + "00000030" + "0000" + "0001" +
            "00050000" + "12345678" + "00060001");

        var file = Read(data);

        Assert.Equal(data, Save(file));
        Assert.Equal(1, file.Entries[1].ImageOf(6));
        // The bytes move with the table that follows them.
        file.Entries[0].Set(7, 1);
        var saved = Save(file);
        Assert.Equal(data.Length + 4, saved.Length);
        Assert.Equal(data[^8..], saved[^8..]);
        Assert.Equal(1, Read(saved).Entries[1].ImageOf(6));
    }

    [Fact]
    public void The_first_file_that_names_a_list_decides()
    {
        var other = new DciFile();
        other.Entries.Add(new DciEntry(0xAAAAAA, (ushort)DldPriority.Mipmaps));
        other.Entries.Add(new DciEntry(0xDDDDDD, (ushort)DldPriority.Main) { Offset = DciEntry.DropAll });

        var index = new DciIndex([Read(Sample), other]);

        Assert.True(index.Find(0xAAAAAA, DldPriority.Mipmaps)!.HasTable);
        Assert.Equal(-1, index.Find(0xDDDDDD, DldPriority.Main)!.ImageOf(0));
    }

    [Fact]
    public void A_new_image_gets_a_number_that_the_game_takes_for_it()
    {
        var file = Read(Sample);
        var index = new DciIndex([file]);

        Assert.Equal(0x141, index.AddImage(0xAAAAAA, DldPriority.Mipmaps, 2, [0x140]));
        // Without a table the number of the image is right.
        Assert.Equal(4, index.AddImage(0xBBBBBB, DldPriority.Main, 4, [0, 1]));
        Assert.Equal(4, index.AddImage(0xEEEEEE, DldPriority.Main, 4, []));
        // A list of which nothing is used gets a table, which has to hide the old entries.
        Assert.Equal(2, index.AddImage(0xCCCCCC, DldPriority.Main, 2, [0, 1]));

        var saved = Read(Save(file));
        Assert.Equal(
            [new DciAlias(0x132, 0), new DciAlias(1, 1), new DciAlias(0x141, 2), new DciAlias(0, -1)],
            saved.Entries[0].Aliases);
        Assert.Equal(3, saved.Entries.Count);
        Assert.Equal(DciEntry.KeepAll, saved.Entries[1].Offset);
        Assert.Equal([-1, -1, 2], new uint[] { 0, 1, 2 }.Select(saved.Entries[2].ImageOf));
        // The values that nobody knows stay.
        Assert.Equal(Sample[4..8], Save(file)[4..8]);
        Assert.Equal(Sample[^4..], Save(file)[^4..]);
    }

    [Theory]
    [InlineData("00F5B406" + "00001000" + "00000000" + "00000000")]
    [InlineData("00F5B405" + "00001000" + "00000002" + "00000000")]
    // The table is not behind the entries.
    [InlineData("00F5B405" + "00001000" + "00000001" + "00000000" + "00AAAAAA" + "00000018" + "0000" + "0001" + "00000000" + "00000000")]
    // The table is longer than the file.
    [InlineData("00F5B405" + "00001000" + "00000001" + "00000000" + "00AAAAAA" + "0000001C" + "0000" + "0002" + "00000000")]
    public void Files_that_cannot_be_saved_as_they_are_are_refused(string hex) =>
        Assert.Throws<InvalidDataException>(() => Read(Convert.FromHexString(hex)));

    private static DciFile Read(byte[] data) => DciFile.Read(new MemoryStream(data), Endianness.Big);

    private static byte[] Save(DciFile file)
    {
        using var stream = new MemoryStream();
        file.Save(stream, Endianness.Big);
        return stream.ToArray();
    }
}
