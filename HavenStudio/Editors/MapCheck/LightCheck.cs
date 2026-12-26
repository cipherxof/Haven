using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using HavenStudio.Formats.Lit;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapCheck;

/// <summary>
/// Whether lights reach into the bounds of their group. Every map of the game has some lights that are outside of them,
/// but all of these shine into the bounds.
/// </summary>
public sealed class LightCheck : IMapCheck
{
    private const float Meter = 1000;

    public string Name => "Lights";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken) => map.Lights.Count == 0
        ? MapCheckResult.NotRun("No lights are open.")
        : new MapCheckResult(map.Lights.SelectMany(Find).ToArray());

    private static IEnumerable<MapFinding> Find(LightFileCopy file)
    {
        for (var groupIndex = 0; groupIndex < file.Copy.Groups.Count; groupIndex++)
        {
            var group = file.Copy.Groups[groupIndex];
            if ((group.Type & LitGroup.TypeSkipped) != 0)
            {
                continue;
            }
            for (var index = 0; index < group.Lights.Count; index++)
            {
                if (GetReach(group.Lights[index]) is not var (position, reach) || reach <= 0)
                {
                    continue;
                }
                var distance = Vector3.Distance(
                    position, Vector3.Clamp(position, group.BoundsMin.Xyz, group.BoundsMax.Xyz));
                if (distance > reach)
                {
                    yield return new MapFinding(
                        FindingSeverity.Warning,
                        $"A light of {file.Name} is {ToMeters(distance)} m away from the bounds of its group but only shines {ToMeters(reach)} m far, so it lights nothing.",
                        new LightTarget(file.Lights.Groups[groupIndex].Lights[index]));
                }
            }
        }
    }

    /// <returns>Null for lights without a position. The reach is 0 where the file does not have it.</returns>
    private static (Vector3 Position, float Reach)? GetReach(LitLight light) => light switch
    {
        LitPointLight point => (point.Point.Xyz, point.Range),
        LitSpotLight spot => (spot.Point.Xyz, spot.Range),
        LitLineLight line => (line.Point.Xyz, line.Range + line.Length),
        LitBlackPoint black => (black.Point.Xyz, black.Range),
        _ => null
    };

    private static string ToMeters(float distance) => (distance / Meter).ToString("0.0", CultureInfo.InvariantCulture);
}
