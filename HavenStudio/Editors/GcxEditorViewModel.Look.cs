using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Editors;

/// <summary>Changes the commands that set up the look of the stage.</summary>
public sealed partial class GcxEditorViewModel
{
    /// <summary>
    /// Changes the numbers of an option in the first command of a kind, which is the one that counts. Many stages run
    /// the same command again later, so the others of the look that have the same numbers change with it.
    /// </summary>
    /// <param name="lookName">One of <see cref="StageScript.Looks"/>.</param>
    /// <returns>Every changed script, before and after.</returns>
    /// <exception cref="InvalidOperationException">The look does not have the command.</exception>
    /// <exception cref="InvalidDataException">The script cannot hold the new command.</exception>
    public IReadOnlyList<(ScriptState Before, ScriptState After)> UpdateLook(
        string lookName,
        uint kind,
        string option,
        IReadOnlyList<int> numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        if (_documentSession.Document is not { } document)
        {
            throw new InvalidOperationException("No script is open.");
        }

        // Read again, because edits of objects move the commands behind them.
        var commands = StageScript.Read(document, Names).Looks
            .FirstOrDefault(look => look.Name == lookName)?.Commands
            .Where(command => command.Kind == kind)
            .ToArray() ?? [];
        var hash = GclNames.Hash(option);
        if (commands is not [var first, ..] || !first.CanWrite(hash))
        {
            throw new InvalidOperationException("The script does not set this value in a way that can be changed here. Edit it in Scripting.");
        }

        var current = ReadValues(first);
        var changes = commands
            // A look that is never used is completed with the commands of the one that is.
            .Where(command => command.IsCalled == first.IsCalled && command.CanWrite(hash) && ReadValues(command).SequenceEqual(current))
            .DistinctBy(command => command.Node, ReferenceEqualityComparer.Instance)
            .GroupBy(command => command.Script)
            .Select(group =>
            {
                var node = ScriptItems.First(item => item.Name == group.Key);
                return (
                    Source: new ScriptSource(node.Script, node.Name),
                    Bytes: GcxScriptSplicer.ReplaceCommands(
                        node.Script.Bytes,
                        group.ToDictionary(command => command.Node.Offset, command => command.WithNumbers(option, numbers).Node)));
            })
            .ToArray();

        var before = changes.Select(change => CaptureScript(change.Source)).ToArray();
        foreach (var (source, bytes) in changes)
        {
            StoreScript(source, bytes);
        }
        _projectReferences = _projectReferences.With(StageScript.Read(document, Names));
        var after = changes.Select(change => CaptureScript(change.Source)).ToArray();
        NotifyScriptChanged();
        OnPropertyChanged(nameof(StageScript));
        return before.Zip(after).ToArray();

        IEnumerable<long> ReadValues(ScriptCommand command) => command.Read(hash).Select(value => value.Value);
    }
}
