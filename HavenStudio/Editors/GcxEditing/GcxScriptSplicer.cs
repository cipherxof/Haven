using System;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>
/// Replaces values and commands inside a compiled script. Most parts of a script are blocks that start with their size
/// and can hold other blocks, so a change in length also changes every block around it.
/// </summary>
internal static class GcxScriptSplicer
{
    /// <param name="offset">Where the first replaced value or command starts.</param>
    /// <param name="length">The length of all replaced values together.</param>
    /// <param name="replacement">Whole values or commands. Nothing deletes what was there.</param>
    /// <exception cref="InvalidDataException">The range is not made of whole values, or a block gets too large.</exception>
    public static byte[] Replace(byte[] script, int offset, int length, ReadOnlySpan<byte> replacement)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (offset < 0 || length <= 0 || offset > script.Length - length)
        {
            throw new InvalidDataException("GCX replacement span is outside the script.");
        }
        try
        {
            var bytes = GclBytecodeWriter.Write(ReplaceIn(Read(script), 0, offset, offset + length, Read(replacement)));
            return GcxScriptEditor.UpdateProcSize(bytes) ??
                throw new InvalidDataException("GCX placement belongs to a script without a procedure-size header.");
        }
        catch (GclException exception)
        {
            throw new InvalidDataException(exception.Message, exception);
        }
    }

    /// <param name="commands">The new commands, by the offset of those that they replace.</param>
    /// <exception cref="InvalidDataException">There is no command at an offset, or a block gets too large.</exception>
    public static byte[] ReplaceCommands(byte[] script, IReadOnlyDictionary<int, GclNode> commands)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(commands);
        var replaced = 0;
        try
        {
            var bytes = GclBytecodeWriter.Write(ReplaceAll(Read(script)));
            if (replaced != commands.Count)
            {
                throw new InvalidDataException("A command to replace is not in the GCX script.");
            }
            return GcxScriptEditor.UpdateProcSize(bytes) ??
                throw new InvalidDataException("The GCX script has no procedure-size header.");
        }
        catch (GclException exception)
        {
            throw new InvalidDataException(exception.Message, exception);
        }

        List<GclNode> ReplaceAll(List<GclNode> nodes) => nodes.ConvertAll(node =>
        {
            if (node.Kind == GclKind.Command && commands.TryGetValue(node.Offset, out var command))
            {
                replaced++;
                return command;
            }
            return node.Arguments.Count + node.Body.Count == 0
                ? node
                : node.With(ReplaceAll(node.Arguments), ReplaceAll(node.Body));
        });
    }

    private static List<GclNode> Read(ReadOnlySpan<byte> bytes) =>
        new GclBytecodeReader(bytes, 0, GclDialect.Mgs4).ReadSequence(bytes.Length);

    /// <param name="position">Where the first of the nodes starts in the script.</param>
    private static List<GclNode> ReplaceIn(
        List<GclNode> nodes,
        int position,
        int start,
        int end,
        List<GclNode> replacement)
    {
        var first = 0;
        while (first < nodes.Count && position + nodes[first].Length <= start)
        {
            position += nodes[first++].Length;
        }
        if (first == nodes.Count)
        {
            throw NotWhole(start);
        }
        if (position < start)
        {
            return [.. nodes[..first], ReplaceIn(nodes[first], position, start, end, replacement), .. nodes[(first + 1)..]];
        }

        var last = first;
        while (last < nodes.Count && position < end)
        {
            position += nodes[last++].Length;
        }
        return position == end ? [.. nodes[..first], .. replacement, .. nodes[last..]] : throw NotWhole(start);
    }

    private static GclNode ReplaceIn(GclNode node, int position, int start, int end, List<GclNode> replacement)
    {
        if (node.Kind is not (GclKind.Expression or GclKind.Option or GclKind.Command or GclKind.Call or GclKind.Block))
        {
            throw NotWhole(start);
        }
        // The contents of a block are at its end.
        var body = position + node.Length;
        foreach (var value in node.Body)
        {
            body -= value.Length;
        }
        return start >= body
            ? node.With(node.Arguments, ReplaceIn(node.Body, body, start, end, replacement))
            : node.With(
                ReplaceIn(node.Arguments, body - node.ArgumentsLength, start, end, replacement),
                node.Body);
    }

    private static InvalidDataException NotWhole(int offset) =>
        new($"The bytes at 0x{offset:X} are not a whole value or command of the GCX script.");
}
