using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using HavenStudio.Rendering;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>A model that is built in the coordinates of the stage, so its command names no place.</summary>
/// <param name="Script">The script with the command that loads the model.</param>
/// <param name="IsSolid">False for water, rain, light and the sky.</param>
/// <param name="IsLight">A beam of light, which only makes brighter what is behind it.</param>
/// <param name="IsGrass">Plants that the game puts on the ground in many places.</param>
/// <param name="Ways">The conditions of every command that loads it. A way without conditions always loads it.</param>
public sealed record StageModelReference(
    uint Hash,
    string Script,
    bool IsSky,
    bool IsSolid,
    bool IsLight,
    bool IsGrass,
    IReadOnlyList<IReadOnlyList<ScriptBranch>> Ways)
{
    public bool IsConditional => Ways.All(way => way.Count > 0);
}

/// <summary>One of the looks that a stage can have: its sun, fog, exposure, color filter and sky.</summary>
/// <param name="Commands">Everything that sets the look up. The first command of a kind counts.</param>
public sealed record StageLookOption(string Name, IReadOnlyList<ScriptCommand> Commands);

/// <summary>What the script of a stage loads and sets up, with the conditions for it.</summary>
public sealed class StageScript
{
    public const uint SkyCommand = 0xCE2D24;
    private const uint SolidCommand = 0x7E641F;
    private static readonly uint AddOption = GclNames.Hash("add_blend");
    private const int MostDecisions = 6;
    private const int NoChoice = -1;

    public static uint ModelOption { get; } = GclNames.Hash("model");

    /// <summary>
    /// The commands that load models in the coordinates of the stage, and the option with the name. Other commands
    /// name models too, but those of leaves, paper or cables are small parts that the game moves around.
    /// </summary>
    private static readonly Dictionary<uint, uint> StageModelCommands = new()
    {
        [SolidCommand] = ModelOption, // NewPutStageModelSet
        [SkyCommand] = ModelOption,
        [0xB4478D] = ModelOption, // water that runs over floors and walls
        [0x303BCB] = ModelOption, // splashes of rain
        [0x4A6C41] = ModelOption, // rivers
        [0x4D885B] = ModelOption, // water to walk in
        [0xA25B4A] = ModelOption, // mirrored water
        [0xD1715E] = ModelOption, // waterfalls
        [0x81700D] = GclNames.Hash("model_id") // beams of light and rain
    };

    private static readonly uint[] PlaceOptions =
    [
        GclNames.Hash("pos"), GclNames.Hash("eft"), GclNames.Hash("prop"),
        GclNames.Hash("prop_pos"), GclNames.Hash("prop_dir"), GclNames.Hash("prop_name"), GclNames.Hash("eftdir")
    ];

    private StageScript(IReadOnlyList<ScriptCommand> commands)
    {
        Commands = commands;
        StageModels = FindStageModels(commands);
        Grass = commands
            .Where(GrassCommand.IsGrass)
            .DistinctBy(command => command.Node, ReferenceEqualityComparer.Instance)
            .Select(GrassCommand.Parse)
            .OfType<GrassCommand>()
            .ToArray();
        Looks = FindLooks(commands);
    }

    public static StageScript Empty { get; } = new([]);

    public IReadOnlyList<ScriptCommand> Commands { get; }
    public IReadOnlyList<StageModelReference> StageModels { get; }

    /// <summary>Every command once, also if the script runs it in several ways.</summary>
    public IReadOnlyList<GrassCommand> Grass { get; }

    /// <summary>At least one. The first is the look without any of the special conditions.</summary>
    public IReadOnlyList<StageLookOption> Looks { get; }

    public static StageScript Read(Gcx document, GclNames names, CancellationToken cancellationToken = default) =>
        new(ScriptWalker.Walk(document, names, cancellationToken));

    private static IReadOnlyList<StageModelReference> FindStageModels(IReadOnlyList<ScriptCommand> commands)
    {
        var found = new Dictionary<uint, (ScriptCommand First, List<IReadOnlyList<ScriptBranch>> Ways)>();
        foreach (var command in commands)
        {
            // The other models of grass are for the distance.
            var names = GrassCommand.IsGrass(command) ? command.ReadNames(GrassCommand.ModelOption).Take(1)
                : StageModelCommands.TryGetValue(command.Kind, out var option) && !PlaceOptions.Any(command.Has)
                    ? command.ReadNames(option)
                    : [];
            foreach (var hash in names)
            {
                if (!found.TryGetValue(hash, out var model))
                {
                    found[hash] = model = (command, []);
                }
                if (!model.Ways.Any(way => way.SequenceEqual(command.Branches)))
                {
                    model.Ways.Add(command.Branches);
                }
            }
        }
        return found
            .Select(pair => new StageModelReference(
                pair.Key,
                pair.Value.First.Script,
                pair.Value.First.Kind == SkyCommand,
                pair.Value.First.Kind == SolidCommand,
                pair.Value.First.Has(AddOption),
                GrassCommand.IsGrass(pair.Value.First),
                pair.Value.Ways))
            .ToArray();
    }

    private static IReadOnlyList<StageLookOption> FindLooks(IReadOnlyList<ScriptCommand> commands)
    {
        var parts = commands
            .Where(StageLookParser.IsLookCommand)
            .ToLookup(command => command.IsCalled);
        // A command that also runs without a condition is part of every look.
        var always = parts[true].Where(command => command.Branches.Count == 0).Select(command => command.Node).ToHashSet();
        var called = parts[true].Where(command => command.Branches.Count == 0 || !always.Contains(command.Node)).ToArray();

        var decisions = called
            .SelectMany(command => command.Branches)
            .GroupBy(branch => branch.Decision)
            .Take(MostDecisions)
            .Select(group =>
            {
                var choices = group.Select(branch => branch.Choice).Distinct().Order().ToList();
                // An if without an else also has the way around it.
                return (Decision: group.Key, Choices: choices.Count == 1 ? [.. choices, NoChoice] : choices);
            })
            .ToArray();

        var looks = new List<StageLookOption>();
        var known = new List<ScriptCommand[]>();
        foreach (var choice in Combine(decisions))
        {
            var active = called
                .Where(command => command.Branches.All(branch =>
                    !choice.TryGetValue(branch.Decision, out var chosen) || chosen == branch.Choice))
                .ToArray();
            if (!known.Any(active.SequenceEqual))
            {
                known.Add(active);
                looks.Add(new StageLookOption(Describe(active.Where(command => command.Branches.Count > 0)), active));
            }
        }

        foreach (var unused in parts[false].Where(StageLookParser.IsLookCommand).GroupBy(command => command.Script))
        {
            var own = unused.ToArray();
            looks.Add(new StageLookOption(Describe(own), [.. own, .. looks[0].Commands]));
        }
        return looks;
    }

    /// <summary>All ways through the decisions. The last choice comes first, which is the else of an if.</summary>
    private static IEnumerable<Dictionary<int, int>> Combine(IReadOnlyList<(int Decision, List<int> Choices)> decisions)
    {
        IEnumerable<Dictionary<int, int>> ways = [[]];
        foreach (var (decision, choices) in decisions)
        {
            ways = ways.SelectMany(way => Enumerable.Reverse(choices)
                .Select(choice => new Dictionary<int, int>(way) { [decision] = choice }));
        }
        return ways;
    }

    private static string Describe(IEnumerable<ScriptCommand> commands)
    {
        var parts = commands.ToArray();
        if (parts.Length == 0)
        {
            return "Without conditions";
        }
        var scripts = string.Join(" + ", parts.Select(command => command.Script).Distinct());
        var conditions = string.Join(", ", parts.SelectMany(command => command.Branches).Distinct().Select(branch => branch.Text));
        return conditions.Length > 0 ? $"{conditions}  ({scripts})" : scripts;
    }
}
