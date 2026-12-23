using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HavenStudio.Services;

/// <summary>
/// The pictures that the game shows as the minimap of a stage. Their names are in the program, so a stage has to have
/// exactly these.
/// </summary>
/// <param name="Map">The part of the names that stands for the map.</param>
/// <param name="Floors">The part of each name behind it.</param>
public sealed partial record MinimapSet(string Map, IReadOnlyList<string> Floors, int Width = 256, int Height = 256)
{
    private static readonly string[] SingleFloor = [""];
    private static readonly string[] WithBasement = ["_1F", "_2F", "_B1F"];

    private static readonly MinimapSet ShadowMoses = new("moses", ["_1F", "_2F"]);

    private static readonly Dictionary<string, MinimapSet> Stages = new MinimapSet[]
        {
            new("n001a", SingleFloor), new("n002a", SingleFloor), new("n003a", ["_1F", "_2F"]),
            // The small ones are for matches with few players.
            new("n004a", ["_1F_mini", "_2F_mini", "_3F_mini", "_1F", "_2F", "_3F"]),
            new("n005a", WithBasement), new("n006a", WithBasement), new("n007a", ["_1F", "_B1F"]), new("n008a", SingleFloor),
            new("n009a", WithBasement), new("n010a", ["_2F", "_3F", "_1F"]), new("n012a", SingleFloor, Width: 512),
            new("n013a", ["_1F", "_2F2", "_3F"]), new("n014a", SingleFloor), new("n015a", ["", "_2F", "_B1F"])
        }
        .ToDictionary(set => set.Map);

    /// <summary>What a new map can have, because the plugin of SaveMGO gives new maps one of these.</summary>
    public static IReadOnlyList<MinimapSet> Choices { get; } = [Stages["n014a"], Stages["n006a"]];

    public string Title => Floors.Count == 1 ? $"One floor, like {Map}" : $"Basement and two floors, like {Map}";
    public IEnumerable<string> Names => Floors.Select(floor => $"map_{Map}{floor}_alp");
    public string GridName => $"map_{Map}_grid_alp";

    /// <summary>How strong the game shows the pictures of the small map. The names are those of SaveMGO.</summary>
    public string Alphas => Map switch
    {
        _ when Floors.Count == 1 => "kNone",
        "n003a" => "kFirstHalf",
        "n004a" => "kQuarter",
        "n007a" or "moses" => "kSecondHalf",
        _ => "kRestHalf"
    };

    /// <summary>The set that a picture belongs to, or null.</summary>
    public static MinimapSet? FindByPicture(string name) =>
        Stages.Values.Append(ShadowMoses).FirstOrDefault(set => set.Names.Contains(name, StringComparer.OrdinalIgnoreCase));

    /// <returns>Null when neither the game nor the plugin of SaveMGO knows the stage.</returns>
    public static MinimapSet? Find(string stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        stage = stage.ToLowerInvariant();
        if (!IsMap(stage))
        {
            return null;
        }
        return stage[..5] switch
        {
            "sm_ll" or "sm_dd" or "n020a" or "n022a" => Choices[0],
            "n024a" => Choices[1],
            "n018a" => ShadowMoses,
            // The other letters are variants of the same map.
            _ => Stages.GetValueOrDefault(stage[..4] + "a")
        };
    }

    /// <summary>Whether a stage has the name of a map of MGO2.</summary>
    public static bool IsMap(string stage) => MapPattern().IsMatch(stage);

    [GeneratedRegex(@"^(?:n\d{3}[a-z]|sm_[a-z]{2})", RegexOptions.IgnoreCase)]
    private static partial Regex MapPattern();
}
