using HavenStudio.Editors;
using HavenStudio.Extensions;
using HavenStudio.Formats.Mdn;
using HavenStudio.Tests.TestSupport;
using static HavenStudio.Tests.TestSupport.MapFixture;

namespace HavenStudio.Tests.Editors;

public sealed class StagePolygonsTests
{
    [Fact]
    public void Every_copy_of_an_object_counts_and_grass_is_apart()
    {
        // One plant.
        var places = new byte[0x50];
        places[3] = 1;
        MapFixture.Run(
            """
            main {
                chara [7e641f] [000013] -model hall
                chara [1e20bf] [111111] -mdl weed -pdl places
                chara [07a516] [222222] -model crate -pos 1 2 3
                chara [07a516] [333333] -model crate -pos 4 5 6
            }
            """,
            GeomFixtures.Build(EndianBinaryReader.DefaultEndianness, 0x10),
            async (map, _, _) =>
            {
                // Every model is a square of two triangles.
                Assert.Equal(new StagePolygons(2, 4, 2), map.Polygons);
                Assert.Equal(6, map.Polygons.Total);

                // What is hidden in the editor is still in the stage.
                map.IsGrassVisible = false;
                Assert.Equal(new StagePolygons(2, 4, 2), map.Polygons);

                var changes = 0;
                map.PropertyChanged += (_, change) => changes += change.PropertyName == nameof(map.Polygons) ? 1 : 0;
                var crate = map.Outline.SelectMany(group => group.Children).OfType<PlacementEntity>().First();
                await Pump(map.DuplicatePlacementAsync(crate));
                Assert.Equal(6, map.Polygons.Objects);
                map.Undo();
                Assert.Equal(4, map.Polygons.Objects);
                Assert.True(changes >= 2);
            },
            ("hall.mdn", Model()), ("weed.mdn", Model()), ("places.pdl", places));
    }

    [Theory]
    [InlineData(150_000, 71_300, "221 / 250k", false)]
    [InlineData(200_000, 50_000, "250 / 250k", false)]
    [InlineData(203_000, 171_000, "374 / 250k", true)]
    public void The_bar_warns_above_the_usual_number(int built, int objects, string text, bool isMore)
    {
        var polygons = new StagePolygons(built, objects, 500_000);

        Assert.Equal((text, isMore), (polygons.Text, polygons.IsMoreThanUsual));
        Assert.Contains("Grass: 500,000, not in the total", polygons.Details);
        Assert.DoesNotContain("Grass", (polygons with { Grass = 0 }).Details);
    }

    private static byte[] Model()
    {
        using var file = new MemoryStream();
        MdnFile.Write(file, GameFixtures.Square(0x77), EndianBinaryReader.DefaultEndianness);
        return file.ToArray();
    }
}
