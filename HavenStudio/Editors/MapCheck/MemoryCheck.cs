using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using HavenStudio.Services.Game;

namespace HavenStudio.Editors.MapCheck;

/// <summary>Whether the files of the stage need more memory than those of any map that came with the game.</summary>
public sealed class MemoryCheck : IMapCheck
{
    public string Name => "Memory";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken)
    {
        if (!map.IsOnline)
        {
            return MapCheckResult.NotRun("The limits are only known for Metal Gear Online 2.");
        }
        if (new StageMemoryReader().Read(map.Files, cancellationToken) is not { } memory)
        {
            return MapCheckResult.NotRun("This stage has no data.cnf, which lists the files that the game loads.");
        }
        var findings = new List<MapFinding>();
        Add("The textures need", "video memory", memory.Video);
        Add("The models, collision and other files need", "main memory", memory.Main);
        return new MapCheckResult(findings);

        void Add(string files, string kind, MemoryUse use)
        {
            // The bars at the bottom of the window warn before the limit. Two maps of the game are right below it.
            if (use.Level == MemoryLevel.Danger)
            {
                findings.Add(new MapFinding(
                    FindingSeverity.Warning,
                    $"{files} {ToMegabytes(use.Used)} MB of the {kind}. The largest map of the game needs {ToMegabytes(use.Limit)} MB, so the PS3 may not be able to load this one."));
            }
        }
    }

    private static string ToMegabytes(long bytes) =>
        ((double)bytes / StageMemory.Megabyte).ToString("0.0", CultureInfo.InvariantCulture);
}
