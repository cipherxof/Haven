using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Editors;

/// <summary>New numbers for an option of a command.</summary>
/// <param name="Command">The kind of the command.</param>
public sealed record LookChange(uint Command, string Option, IReadOnlyList<int> Numbers);

/// <summary>Changes the commands that set up the look of the stage.</summary>
public sealed partial class GcxEditorViewModel
{
    /// <summary>
    /// Changes the numbers of options in the first command of a kind, which is the one that counts. Many stages run
    /// the same command again later, so the others of the look that have the same numbers change with it.
    /// </summary>
    /// <param name="lookName">One of <see cref="StageScript.Looks"/>.</param>
    /// <returns>Every changed script, before and after.</returns>
    /// <exception cref="InvalidOperationException">The look does not have one of the commands.</exception>
    /// <exception cref="InvalidDataException">The script cannot hold the new commands.</exception>
    public IReadOnlyList<(ScriptState Before, ScriptState After)> UpdateLook(
        string lookName,
        IReadOnlyList<LookChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (_documentSession.Document is not { } document)
        {
            throw new InvalidOperationException("No script is open.");
        }

        // Read again, because edits of objects move the commands behind them.
        var commands = StageScript.Read(document, Names).Looks.FirstOrDefault(look => look.Name == lookName)?.Commands ?? [];
        var edited = new Dictionary<GclNode, ScriptCommand>(ReferenceEqualityComparer.Instance);
        foreach (var change in changes)
        {
            var hash = GclNames.Hash(change.Option);
            var first = commands.FirstOrDefault(command => command.Kind == change.Command);
            if (first == null || !first.CanWrite(hash))
            {
                throw new InvalidOperationException("The script does not set this value in a way that can be changed here. Edit it in Scripting.");
            }
            var current = ReadValues(first, hash);
            foreach (var command in commands.Where(command =>
                         command.Kind == change.Command &&
                         // A look that is never used is completed with the commands of the one that is.
                         command.IsCalled == first.IsCalled &&
                         command.CanWrite(hash) &&
                         ReadValues(command, hash).SequenceEqual(current)))
            {
                edited[command.Node] = edited.GetValueOrDefault(command.Node, command).WithNumbers(change.Option, change.Numbers);
            }
        }

        var scripts = edited
            .GroupBy(pair => pair.Value.Script)
            .Select(group =>
            {
                var node = ScriptItems.First(item => item.Name == group.Key);
                return (
                    Source: new ScriptSource(node.Script, node.Name),
                    Bytes: GcxScriptSplicer.ReplaceCommands(
                        node.Script.Bytes, group.ToDictionary(pair => pair.Key.Offset, pair => pair.Value.Node)));
            })
            .ToArray();

        var before = scripts.Select(script => CaptureScript(script.Source)).ToArray();
        foreach (var (source, bytes) in scripts)
        {
            StoreScript(source, bytes);
        }
        _projectReferences = _projectReferences.With(StageScript.Read(document, Names));
        var after = scripts.Select(script => CaptureScript(script.Source)).ToArray();
        NotifyScriptChanged();
        OnPropertyChanged(nameof(StageScript));
        return before.Zip(after).ToArray();

        static IEnumerable<long> ReadValues(ScriptCommand command, uint option) =>
            command.Read(option).Select(value => value.Value);
    }
}
