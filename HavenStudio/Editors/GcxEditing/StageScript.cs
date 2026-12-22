using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>A model that is built in the coordinates of the stage, so its command names no place.</summary>
/// <param name="Script">The script with the command that loads the model.</param>
/// <param name="Ways">The conditions of every command that loads it. A way without conditions always loads it.</param>
public sealed record StageModelReference(
    uint Hash,
    string Script,
    IReadOnlyList<IReadOnlyList<ScriptBranch>> Ways)
{
    public bool IsConditional => Ways.All(way => way.Count > 0);
}

/// <summary>What the script of a stage loads and sets up, with the conditions for it.</summary>
public sealed class StageScript
{
    private static readonly uint ModelOption = GclNames.Hash("model");

    /// <summary>
    /// The commands that load models in the coordinates of the stage, and the option with the name. Other commands
    /// name models too, but those of leaves, paper or cables are small parts that the game moves around.
    /// </summary>
    private static readonly Dictionary<uint, uint> StageModelCommands = new()
    {
        [0x7E641F] = ModelOption // NewPutStageModelSet
    };

    private static readonly uint[] PlaceOptions =
    [
        GclNames.Hash("pos"), GclNames.Hash("eft"), GclNames.Hash("prop"),
        GclNames.Hash("prop_pos"), GclNames.Hash("prop_dir"), GclNames.Hash("prop_name")
    ];

    private StageScript(IReadOnlyList<ScriptCommand> commands)
    {
        Commands = commands;
        StageModels = FindStageModels(commands);
    }

    public static StageScript Empty { get; } = new([]);

    public IReadOnlyList<ScriptCommand> Commands { get; }
    public IReadOnlyList<StageModelReference> StageModels { get; }

    public static StageScript Read(Gcx document, GclNames names, CancellationToken cancellationToken = default) =>
        new(ScriptWalker.Walk(document, names, cancellationToken));

    private static IReadOnlyList<StageModelReference> FindStageModels(IReadOnlyList<ScriptCommand> commands)
    {
        var found = new Dictionary<uint, (ScriptCommand First, List<IReadOnlyList<ScriptBranch>> Ways)>();
        foreach (var command in commands)
        {
            if (!StageModelCommands.TryGetValue(command.Kind, out var option) || PlaceOptions.Any(command.Has))
            {
                continue;
            }
            foreach (var hash in command.ReadNames(option))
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
            .Select(pair => new StageModelReference(pair.Key, pair.Value.First.Script, pair.Value.Ways))
            .ToArray();
    }
}
