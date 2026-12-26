using HavenStudio.Formats.Gear;

namespace HavenStudio.Tests.TestSupport;

/// <summary>A small table of stock gear and a gear.toml that adds to it.</summary>
internal static class GearFixtures
{
    public const string Source = """
        # Gear of a test
        camos = [
          { texture = 0x696901, name = "First Camo" }, # one
          { texture = 0x696902, name = "Second Camo" },
        ]

        camo_pieces = [
          { piece = 0x1D, first_color = 0x10, both = { page = 1, model_texture = 0xAAAA01 } }, # cap
        ]

        new_pieces = [
          { piece = 0x92, like = 0x21, male = { model = 0xB00001, slot = 2 } }, # beret (emblem)
        ]

        fit_rules = [
          { like = 0xB09BA0, model = 0xB00001 },
        ]

        skin_colors = [
          0x0ADC00, # 1
        ]

        skin_slots = [
          { base = 0xC6DFAD }, # 0
        ]

        # beret (emblem)
        [[colors]]
        piece = 0x92
        male = 0xAAAA02
        list = [
          { color = 0x00, icon = 1, male = { hue = 100, shade = 200 } },
          { color = 0x01, name = "Own Red", male = { hue = 300 } }, # mine
        ]
        """;

    public static StockGear Stock { get; } = StockGear.Read(new StringReader("""
        [pieces male]
        1D CA0001 258 1 1 Cap
        21 B09BA0 258 2 3 Beret
        B B0D001 C8 0 1 Jacket
        [pieces female]
        1D CA0001 258 1 1 Cap
        B B0D002 C8 0 1 Jacket
        [colors male]
        1D 0 1 1 AAAA01 C10001 0 0 0 0
        21 0 1 0 AAAA02 0 64 C8 0 0
        [colors female]
        1D 0 1 1 AAAA01 C10001 0 0 0 0
        [fit rules]
        B09BA0 2
        CA0001 1
        [color names]
        1 Sand
        2 Olive
        [face paint names]
        1 Woodland
        """));
}
