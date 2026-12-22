using System;
using System.Collections.Generic;

namespace HavenStudio.Services.Game;

/// <summary>The names that players know the maps of Metal Gear Online 2 by.</summary>
/// <remarks>
/// The official ones are the texts MapName_n001 to MapName_n015 of the game's scripts. The game shows the one of n011
/// for the stage n018a. The others are those that SaveMGO gave to its own maps. Metal Gear Arcade has many of the same
/// stages under other names, so these are only right for MGO2.
/// </remarks>
public static class StageTitles
{
    private static readonly Dictionary<string, string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["n001a"] = "Forest Firefight",
        ["n002a"] = "Ambush Alley",
        ["n003a"] = "Urban Ultimatum",
        ["n004a"] = "Gronznyj Grad",
        ["n005a"] = "Coppertown Conflict",
        ["n006a"] = "Hazard House",
        ["n007a"] = "Blood Bath",
        ["n008a"] = "Tomb of Tubes",
        ["n009a"] = "Ravaged Riverfront",
        ["n010a"] = "Silo Sunset",
        ["n012a"] = "Midtown Maelstrom",
        ["n013a"] = "Winter Warehouse",
        ["n014a"] = "Virtuous Vista",
        ["n015a"] = "Outer Outlet",
        ["n018a"] = "Icebound Inferno",
        ["n020a"] = "Eastern Europe",
        ["n022a"] = "Quaint Quarrel",
        ["n023a"] = "Jade Junction",
        ["n024a"] = "Perilous Palace",
        ["sm_dd"] = "Desert Duel",
        ["sm_ll"] = "Lethal Leviathan"
    };

    public static string? Find(GameType game, string stage) =>
        game == GameType.MetalGearOnline2 ? Titles.GetValueOrDefault(stage) : null;
}
