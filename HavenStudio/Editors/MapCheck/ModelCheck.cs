using System.Linq;
using System.Threading;

namespace HavenStudio.Editors.MapCheck;

/// <summary>Whether the stage, or the one that all share, has the models that the script uses.</summary>
public sealed class ModelCheck : IMapCheck
{
    public string Name => "Models";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken)
    {
        if (map.Script == null)
        {
            return MapCheckResult.NotRun("No script is open.");
        }
        var missing = map.Objects.SelectMany(placed => placed.Models)
            .Concat(map.StageModels)
            .Where(hash => hash != 0)
            .Distinct()
            .Where(hash => !map.HasModel(hash))
            .ToArray();
        if (missing.Length > 0 && map.Shared == null)
        {
            return MapCheckResult.NotRun(
                "Some models are not in this stage. Choose the game folder in Preferences to tell which of them all stages share.");
        }
        return new MapCheckResult(missing
            .Select(hash => new MapFinding(
                FindingSeverity.Problem,
                $"The model {map.NameModel(hash)} is not in the stage, so the game cannot show it" +
                map.Objects.Count(placed => placed.Models.Contains(hash)) switch
                {
                    0 => ".",
                    1 => ". The script places it once.",
                    var count => $". The script places it {count} times."
                },
                map.FindModel(hash)))
            .ToArray());
    }
}
