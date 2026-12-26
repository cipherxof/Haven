using System.Collections.Generic;
using System.Threading;

namespace HavenStudio.Editors.MapCheck;

public enum FindingSeverity
{
    /// <summary>Something of the map does not work in the game.</summary>
    Problem,
    /// <summary>It is likely a mistake, but the game copes with it.</summary>
    Warning
}

/// <param name="Text">What is wrong, and what that means in the game.</param>
/// <param name="Target">Where it is. Null when it is about the whole map.</param>
public sealed record MapFinding(FindingSeverity Severity, string Text, MapTarget? Target = null)
{
    public bool IsProblem => Severity == FindingSeverity.Problem;
}

/// <param name="WhyNot">Why the check could not look at the map. Null when it did.</param>
public sealed record MapCheckResult(IReadOnlyList<MapFinding> Findings, string? WhyNot = null)
{
    public static MapCheckResult NotRun(string reason) => new([], reason);
}

/// <summary>
/// Looks for one kind of mistake. Every rule was compared with the maps that came with the game, because a list with
/// false alarms is of no use. It runs in the background.
/// </summary>
public interface IMapCheck
{
    /// <summary>What it looks at, for the list of checks that did not run.</summary>
    string Name { get; }

    MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken);
}
