using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Editors.GcxEditing;

public enum RaceLineKind
{
    /// <summary>The script links the checkpoints, so the second one is never the next goal after the first one.</summary>
    Link,
    /// <summary>The second one can be the next goal after the first one.</summary>
    NextGoal,
    FirstRedGoal,
    FirstBlueGoal
}

/// <param name="From">The number of a checkpoint, as in the script.</param>
public readonly record struct RaceLine(int From, int To, RaceLineKind Kind);

/// <summary>
/// The checkpoints of Race Mission. A team carries its target to one after the other, and the game draws the next one at
/// random. The links of the script keep the way from getting too short: they are left out of the draw. So are the goals
/// and starts that both teams have at that moment, which are not known here.
/// </summary>
public sealed class RaceCourse
{
    internal const uint CheckpointCommand = 0x2B1307;
    private const uint FirstGoalsCommand = 0xE1A01C;
    private const uint LinksCommand = 0xA52C7F;
    /// <summary>The first goals of a script that does not name them. The teams start at the two before.</summary>
    private const int DefaultRedGoal = 2;
    private const int DefaultBlueGoal = 3;

    private static readonly uint Prop = GclNames.Hash("prop");
    private static readonly uint RedGoal = GclNames.Hash("goalA");
    private static readonly uint BlueGoal = GclNames.Hash("goalB");
    private static readonly uint Base = GclNames.Hash("base");
    private static readonly uint Link = GclNames.Hash("link");

    private readonly Dictionary<int, HashSet<int>> _links = [];
    private int _redGoal = DefaultRedGoal;
    private int _blueGoal = DefaultBlueGoal;

    private RaceCourse(IReadOnlyList<uint> checkpoints) => Checkpoints = checkpoints;

    /// <summary>The names of the markers.</summary>
    public IReadOnlyList<uint> Checkpoints { get; }

    /// <param name="commands">The commands that the script runs in Race Mission.</param>
    public static RaceCourse Find(IEnumerable<ScriptCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var called = commands.Where(command => command.IsCalled).ToArray();
        var course = new RaceCourse(called
            .Where(command => command.Kind == CheckpointCommand)
            .SelectMany(command => command.ReadNames(Prop).Take(1))
            .ToArray());
        foreach (var command in called)
        {
            if (command.Kind == FirstGoalsCommand)
            {
                course._redGoal = (int)command.ReadNumber(RedGoal, DefaultRedGoal);
                course._blueGoal = (int)command.ReadNumber(BlueGoal, DefaultBlueGoal);
            }
            else if (command.Kind == LinksCommand)
            {
                course._links[(int)command.ReadNumber(Base, -1)] =
                    (command.ReadNumbers(Link, 1) ?? []).Select(number => (int)number).ToHashSet();
            }
        }
        return course;
    }

    /// <param name="count">How many checkpoints have a marker. The game does not count the others.</param>
    public IReadOnlyList<RaceLine> GetLines(int count)
    {
        var numbers = Enumerable.Range(0, count).ToArray();
        var lines = numbers
            .SelectMany(from => numbers.Where(to => to != from).Select(to => new RaceLine(
                from,
                to,
                _links.GetValueOrDefault(from)?.Contains(to) == true ? RaceLineKind.Link : RaceLineKind.NextGoal)));
        return
        [
            .. lines,
            .. new RaceLine[] { new(0, _redGoal, RaceLineKind.FirstRedGoal), new(1, _blueGoal, RaceLineKind.FirstBlueGoal) }
                .Where(line => numbers.Contains(line.From) && numbers.Contains(line.To))
        ];
    }
}
