using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>What the full map of the game shows for the things of a mode.</summary>
public enum MapSign
{
    RedTerminal,
    BlueTerminal,
    Base,
    RedGoal,
    BlueGoal,
    Kerotan,
    GaKo,
    Bomb
}

/// <param name="Number">The number on the sign of a base or a checkpoint.</param>
public sealed record MapObjective(uint Marker, MapSign Sign, int? Number = null);

/// <summary>The signs belong to the same things as the models at the markers, so the models tell which one it is.</summary>
internal static class MapSigns
{
    private static readonly Dictionary<uint, MapSign> ByModel = new()
    {
        [GclNames.Hash("mgo2_terminal_line_red_sk")] = MapSign.RedTerminal,
        [GclNames.Hash("mgo2_terminal_line_blue_sk")] = MapSign.BlueTerminal,
        [GclNames.Hash("mgo2_terminal_line_gray_sk")] = MapSign.Base,
        [GclNames.Hash("mgo2_goal_line_red_sk")] = MapSign.RedGoal,
        [GclNames.Hash("mgo2_goal_line_blue_sk")] = MapSign.BlueGoal,
        [GclNames.Hash("kerotan_sk")] = MapSign.Kerotan,
        [GclNames.Hash("gako_sk")] = MapSign.GaKo,
        [GclNames.Hash("tmbm_put_def")] = MapSign.Bomb
    };

    /// <summary>The teams start a race at the first two checkpoints, so their terminals are there.</summary>
    public static (MapSign Sign, int? Number) OfCheckpoint(int number) => number switch
    {
        0 => (MapSign.RedTerminal, null),
        1 => (MapSign.BlueTerminal, null),
        _ => (MapSign.Base, number)
    };

    /// <returns>Null for what the map of the game does not show, such as items.</returns>
    public static MapSign? Find(IEnumerable<EffectModel> models) => models
        .Select(model => ByModel.TryGetValue(model.Hash, out var sign) ? sign : (MapSign?)null)
        .FirstOrDefault(sign => sign != null);
}
