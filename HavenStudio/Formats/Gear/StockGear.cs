using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace HavenStudio.Formats.Gear;

/// <summary>The gear that comes with MGO2. It is in the program of the game, so Haven has a copy of the tables.</summary>
public sealed class StockGear
{
    private const string ResourceName = "HavenStudio.Assets.Gear.stock.txt";

    private static readonly Lazy<StockGear> LazyInstance = new(() =>
    {
        using var stream = typeof(StockGear).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new FileNotFoundException($"Haven was built without {ResourceName}.");
        using var reader = new StreamReader(stream);
        return Read(reader);
    });

    private readonly Dictionary<GearGender, IReadOnlyDictionary<int, GearPiece>> _pieces = [];
    private readonly Dictionary<GearGender, ILookup<int, GearColor>> _colors = [];
    private readonly Dictionary<GearGender, HashSet<(int Piece, int Color)>> _colorNumbers = [];

    public static StockGear Current => LazyInstance.Value;

    public IReadOnlyDictionary<uint, int> FitRules { get; private init; } = new Dictionary<uint, int>();
    public IReadOnlyDictionary<int, string> ColorNames { get; private init; } = new Dictionary<int, string>();
    public IReadOnlyDictionary<int, string> FacePaintNames { get; private init; } = new Dictionary<int, string>();

    public IReadOnlyDictionary<int, GearPiece> GetPieces(GearGender gender) => _pieces[gender];
    public IEnumerable<GearColor> GetColors(GearGender gender, int piece) => _colors[gender][piece];
    public bool HasColor(GearGender gender, int piece, int color) => _colorNumbers[gender].Contains((piece, color));

    public static StockGear Read(TextReader reader)
    {
        var sections = new Dictionary<string, List<string[]>>();
        List<string[]>? rows = null;
        var columns = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }
            if (line[0] == '[')
            {
                var name = line.Trim('[', ']');
                rows = sections[name] = [];
                // The last column of these is a name with spaces.
                columns = name.StartsWith("pieces", StringComparison.Ordinal) ? 6
                    : name.EndsWith("names", StringComparison.Ordinal) ? 2
                    : int.MaxValue;
                continue;
            }
            rows!.Add(line.Split(' ', columns));
        }

        var stock = new StockGear
        {
            FitRules = sections["fit rules"].ToDictionary(row => Number(row[0]), row => (int)Number(row[1])),
            ColorNames = sections["color names"].ToDictionary(row => (int)Number(row[0]), row => row[1]),
            FacePaintNames = sections["face paint names"].ToDictionary(row => (int)Number(row[0]), row => row[1])
        };
        foreach (var (gender, name) in new[] { (GearGender.Male, "male"), (GearGender.Female, "female") })
        {
            // The third column names the group of a model, which nothing here needs.
            stock._pieces[gender] = sections[$"pieces {name}"]
                .Select(row => new GearPiece((int)Number(row[0]), Number(row[1]), (int)Number(row[3]), (int)Number(row[4]), row[5]))
                .ToDictionary(piece => piece.Number);
            var colors = sections[$"colors {name}"].Select(row => row.Select(Number).ToArray()).Select(row => new GearColor(
                (int)row[0], (int)row[1], (int)row[2], (int)row[3], row[4], row[5], row[6], row[7], row[8], row[9])).ToArray();
            stock._colors[gender] = colors.ToLookup(color => color.Piece);
            stock._colorNumbers[gender] = colors.Select(color => (color.Piece, color.Number)).ToHashSet();
        }
        return stock;
    }

    private static uint Number(string text) => uint.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
