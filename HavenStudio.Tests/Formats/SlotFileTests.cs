using HavenStudio.Formats.Slot;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.SlotFixtures;

namespace HavenStudio.Tests.Formats;

public sealed class SlotFileTests
{
    [Fact]
    public void Pages_have_their_resources_and_the_size_that_the_game_loads()
    {
        var (data, sectors) = Build(
            [new Resource(0x0D000011, [1, 2, 3, 4]), new Resource(0x03000012, [5, 6]), new Resource(0x21000001, new byte[0x900], Streamed)],
            [new Resource(0x0D000022, [7, 8, 9])]);

        var file = SlotFile.Read(data);

        Assert.Equal(sectors, file.Pages.Select(page => page.Sector));
        Assert.Equal([0x11u, 0x12u, 1u], file.Pages[0].Resources.Select(resource => resource.Hash));
        Assert.Equal([5, 6], ReadAll(file, file.Pages[0].Resources[1]));
        Assert.Equal([7, 8, 9], ReadAll(file, file.Pages[1].Resources.Single()));
        // The table and the first section, but not the texture data.
        Assert.Equal(0x1000, file.Pages[0].LoadedSize);
        Assert.Equal(0x1000, file.Pages[1].LoadedSize);
    }

    [Fact]
    public void A_damaged_file_is_refused()
    {
        var (data, _) = Build([new Resource(0x0D000011, [1, 2, 3, 4])]);

        Assert.Throws<InvalidDataException>(() => SlotFile.Read(data[..0x400]));
        Assert.Throws<InvalidDataException>(() => SlotFile.Read(data[..0x804]));
        // A page that has more entries than the file.
        data[0x801] = 0xFF;
        Assert.Throws<InvalidDataException>(() => SlotFile.Read(data));
    }

    private static byte[] ReadAll(SlotFile file, SlotResource resource)
    {
        using var stream = file.Open(resource);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
