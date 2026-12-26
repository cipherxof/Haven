using System.Linq;
using System.Threading;
using HavenStudio.Formats.Zon;

namespace HavenStudio.Editors.MapCheck;

/// <summary>Whether the nodes of the navigation are connected in a way that makes sense.</summary>
public sealed class NavigationCheck : IMapCheck
{
    public string Name => "Navigation";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken) => map.Navigation is { } navigation
        ? new MapCheckResult(ZonGraphValidator.Validate(navigation)
            .Select(diagnostic =>
            {
                var zone = navigation.Zones[diagnostic.ZoneIndex];
                var place = diagnostic.NodeIndex is { } node ? $"Node {zone.Nodes[node].NodeId} of zone" : "Zone";
                return new MapFinding(
                    FindingSeverity.Warning,
                    $"{place} {zone.ZoneId} of the navigation: {diagnostic.Message} Bots can lose their way there.",
                    new NavigationTarget(diagnostic.ZoneIndex, diagnostic.NodeIndex));
            })
            .ToArray())
        : MapCheckResult.NotRun("No ZON is open.");
}
