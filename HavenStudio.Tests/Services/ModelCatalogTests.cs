using HavenStudio.Services.Game;

namespace HavenStudio.Tests.Services;

public sealed class ModelCatalogTests
{
    [Fact]
    public void The_built_in_list_knows_the_models_of_the_game_and_sorts_others_by_name()
    {
        var catalog = ModelCatalog.BuiltIn;

        Assert.Equal(1244, catalog.ModelCount);
        Assert.Equal(ModelCatalog.Other, catalog.Categories[^1]);
        Assert.Equal(catalog.Categories.Count, catalog.Categories.Distinct().Count());
        // Listed: pictures show that these are a burnt car, sandbags and a can.
        Assert.Equal("Vehicles", Find("s01a11a_nv_obj"));
        Assert.Equal("Barriers & fences", Find("s02a22a_sag_MGO"));
        Assert.Equal("Bottles & dishes", Find("s01a_scan_a0_sk"));
        // Not listed.
        Assert.Equal("Vehicles", Find("s09a_car_x0_sk"));
        Assert.Equal("Vehicles", Find("s09a_car_x0_glass"));
        Assert.Equal("Weapons", Find("ak47_asr_def_mid"));
        Assert.Equal("Ammo & attachments", Find("ak47_asr_amo"));
        Assert.Equal("Stage parts", Find("n099a_main"));
        Assert.Equal(ModelCatalog.Other, Find("whatever"));

        string Find(string name) => catalog.GetCategory(Utils.String.HashFileName(name), name);
    }

    [Theory]
    [InlineData("box_car", "Names")]
    [InlineData("BOX_CAR", "Names")]
    [InlineData("red_car_a", "Car")]
    [InlineData("red_car_glass", "Glass")]
    [InlineData("car", "Other")]
    [InlineData("a_ca", "Other")]
    // The end of a pattern cannot use text that its start has used.
    [InlineData("aba", "Other")]
    [InlineData("abba", "Ends")]
    public void Names_come_first_and_then_the_most_specific_pattern(string name, string expected)
    {
        var catalog = ModelCatalog.Parse(
            ["# Comment", "[Car]", "*_car*", "", "[Glass]", "*_car*glass", "[Names]", "box_car", "BOX_CAR", "[Ends]", "ab*ba"]);

        Assert.Equal(expected, catalog.GetCategory(Utils.String.HashFileName(name), name));
    }

    [Fact]
    public void A_model_whose_file_is_named_after_its_hash_is_found()
    {
        var catalog = ModelCatalog.Parse(["[Boxes]", "crate"]);

        var hash = Utils.String.HashFileName("crate");
        Assert.Equal("Boxes", catalog.GetCategory(hash, $"{hash:x8}"));
    }

    [Theory]
    [InlineData("crate")]
    [InlineData("[A]", "crate", "[B]", "crate")]
    public void Mistakes_in_the_list_are_reported(params string[] lines) =>
        Assert.Throws<InvalidDataException>(() => ModelCatalog.Parse(lines));
}
