using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HavenStudio.Editors.GcxEditing;

namespace HavenStudio.Editors.MapCheck;

/// <summary>
/// Whether the scripts are as long as they say. Those of the game often have zeros behind their end, so
/// <see cref="GcxValidationService"/> reports some in every map. Only other bytes there are a mistake.
/// </summary>
public sealed class ScriptCheck : IMapCheck
{
    public string Name => "Script";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken)
    {
        if (map.Script is not { } document)
        {
            return MapCheckResult.NotRun("No script is open.");
        }
        var findings = document.ScriptDefinitions
            .Select((definition, index) => (Name: $"proc{index + 1}", definition.Script?.Bytes))
            .Prepend((Name: "main", document.MainScript?.Bytes))
            .Select(script => Check(script.Name, script.Bytes))
            .OfType<MapFinding>()
            .ToList();
        if (map.PendingText is { } reason)
        {
            findings.Add(new MapFinding(
                FindingSeverity.Warning,
                $"The list does not know the last edits of the script text, because they were not applied. {reason}".TrimEnd()));
        }
        return new MapCheckResult(findings);
    }

    internal static MapFinding? Check(string name, byte[]? bytes)
    {
        // Only procedures have a size.
        if (bytes is not { Length: > 0 } || (bytes[0] & 0xF0) != 0x80)
        {
            return null;
        }
        if (!GcxValidationService.TryGetDeclaredProcedureSize(bytes, out var declared, out var header))
        {
            return new MapFinding(
                FindingSeverity.Problem, $"{name} has no valid start, so the game cannot run it.");
        }
        var actual = bytes.Length - header;
        if (declared > actual)
        {
            return new MapFinding(
                FindingSeverity.Problem,
                $"{name} says that it has {declared} bytes, but it has {actual}. The game reads on behind its end.");
        }
        return bytes.Skip(header + declared).Any(value => value != 0)
            ? new MapFinding(
                FindingSeverity.Warning,
                $"{name} says that it has {declared} bytes, but it has {actual}. The game leaves out the rest.")
            : null;
    }
}
