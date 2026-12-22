using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace HavenStudio.Formats.Gcl;

/// <summary>A decompiled script: its procs, and the resources they use as $res:N.</summary>
public sealed record GclSource(string Script, string Resources, byte[] Font)
{
    public static readonly GclSource Empty = new(string.Empty, string.Empty, []);
}

/// <summary>
/// Prints a script as GCL text. The text format is the one of the GCL extension for VS Code (MIT, Zoft123), so
/// projects can move between both editors.
/// </summary>
public sealed class GclDecompiler
{
    private const string Indent = "    ";

    private readonly GclNames _names;
    private readonly Dictionary<uint, int> _procsByHash = [];

    private GclDecompiler(GclNames names) => _names = names;

    public static GclSource Decompile(
        GclContainer container,
        GclNames names,
        CancellationToken cancellationToken = default)
    {
        var decompiler = new GclDecompiler(names);
        for (var index = 0; index < container.ProcNames?.Count; index++)
        {
            decompiler._procsByHash[container.ProcNames[index]] = index + 1;
        }
        return new GclSource(
            decompiler.PrintScript(container, cancellationToken),
            decompiler.PrintResources(container),
            container.Font);
    }

    /// <summary>Prints statements that are not part of a file, such as a command from the insert dialog.</summary>
    public static string DecompileStatements(ReadOnlySpan<byte> code, GclDialect dialect, GclNames names, int depth)
    {
        var decompiler = new GclDecompiler(names);
        var nodes = new GclBytecodeReader(code, 0, dialect).ReadSequence(code.Length);
        return string.Join('\n', nodes.Select(node => decompiler.Statement(node, depth)));
    }

    /// <summary>Prints one value, such as the condition of an if.</summary>
    public static string DecompileValue(GclNode node, GclNames names) => new GclDecompiler(names).Value(node, 0);


    private string PrintScript(GclContainer container, CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        output.Append("# GCL script\ngcx ");
        if (container.Dialect != GclDialect.Mgs4)
        {
            output.Append($"format={container.Dialect.Name} ");
            if (container.Magic.Length > 0)
            {
                output.Append($"magic={Encoding.Latin1.GetString(container.Magic)} ");
            }
        }
        output.Append($"timestamp=0x{container.Timestamp:x8} seed=0x{container.Seed:x8}\n");
        if (!container.AlignsResources)
        {
            output.Append("gcx align=0\n");
        }
        AppendBytes("extra_header", container.ExtraHeader);
        AppendBytes("proc_pad", container.ProcPadding);
        AppendBytes("trailer", container.Trailer);

        var ids = container.Table
            .Select((entry, index) => (entry.Slot, Text: FormatId(container, entry, index)))
            .ToLookup(item => item.Slot, item => item.Text);
        for (var slot = 0; slot < container.Slots.Count; slot++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (gap, body) = container.Slots[slot];
            output.Append('\n');
            if (gap.Length > 0)
            {
                output.Append($"pad {Convert.ToHexStringLower(gap)}\n");
            }
            output.Append($"proc {string.Join(' ', ids[slot])} {Annotate(body, body.Body)}{Block(body.Body, 0)}\n");
        }
        var main = container.Main!;
        output.Append($"\nmain {Annotate(main, main.Body)}{Block(main.Body, 0)}\n");
        return output.ToString();

        void AppendBytes(string key, byte[] data)
        {
            if (data.Length > 0)
            {
                output.Append($"gcx {key}={Convert.ToHexStringLower(data)}\n");
            }
        }
    }

    private string FormatId(GclContainer container, GclProcEntry entry, int index)
    {
        var flags = entry.Flags != 0 ? $":{entry.Flags}" : string.Empty;
        var name = container.ProcNames != null ? $"={_names.Format(container.ProcNames[index])}" : string.Empty;
        return $"{index + 1}{flags}{name}";
    }

    private string PrintResources(GclContainer container)
    {
        var output = new StringBuilder(
            "# index, kind (s = string, v = value list), content\n" +
            "# strings: \"utf-8\" e\"euc-jp\" b\"exact bytes\"\n");
        for (var index = 0; index < container.Resources.Count; index++)
        {
            var (isString, data) = container.Resources[index];
            var text = isString
                ? GclStrings.Format(data)
                : PrintValues(data, container.Dialect) ?? $"hex:{Convert.ToHexStringLower(data)}";
            output.Append($"{index} {(isString ? 's' : 'v')} {text}\n");
        }
        return output.ToString();
    }

    /// <summary>Text of a value list, or null when it would not compile back to the same bytes.</summary>
    private string? PrintValues(byte[] data, GclDialect dialect)
    {
        if (data.Length == 0 || data[^1] != 0)
        {
            return null;
        }
        try
        {
            var values = new GclBytecodeReader(data, 0, dialect).ReadSequence(data.Length);
            if (values.FindIndex(value => value.IsEnd) != values.Count - 1)
            {
                return null;
            }
            var text = Values(values[..^1], 0);
            return !text.Contains('\n') &&
                GclCompiler.CompileValues(text, dialect).AsSpan().SequenceEqual(data) ? text : null;
        }
        catch (GclException)
        {
            return null;
        }
    }

    /// <summary>Keeps encoding quirks as %(...) in front of the value they belong to.</summary>
    private static string Annotate(GclNode node, List<GclNode>? body = null)
    {
        List<string>? notes = null;
        if (node.SizeWidth != GclNode.SizeFieldWidth(node.BodyLength - node.Shortfall))
        {
            Add($"w={node.SizeWidth}");
        }
        if (node.Shortfall != 0)
        {
            Add($"short={node.Shortfall}");
        }
        if (node.HasWideArgumentQuirk)
        {
            Add("aw=1");
        }
        if (node.ArgumentShortfall != 0)
        {
            Add($"ashort={node.ArgumentShortfall}");
        }
        if (body != null && (body.Count == 0 || !body[^1].IsEnd))
        {
            Add("noend");
        }
        return notes == null ? string.Empty : $"%({string.Join(',', notes)})";

        void Add(string note) => (notes ??= []).Add(note);
    }

    private string Value(GclNode node, int depth)
    {
        switch (node.Kind)
        {
            case GclKind.End:
                return ";";
            case GclKind.Small:
                return node.Value.ToString();
            case GclKind.Literal:
                return Literal(node);
            case GclKind.String:
                return GclStrings.Format(node.Data);
            case GclKind.Array:
                return $"{_names.Format((uint)node.Value)}[{node.Type}]";
            case GclKind.Argument:
                var isCanonical = node.Value < 15 || node.Data[0] == 0x4F;
                return node.Value == 0 ? "$status"
                    : isCanonical ? $"$arg{node.Value}"
                    : $"$arg{node.Value}:raw{Convert.ToHexStringLower(node.Data)}";
            case GclKind.Local:
                return $"$local{node.Value & 0xF}";
            case GclKind.Variable:
                return Variable(node, depth);
            case GclKind.Operator:
                return $"op:{node.Value:x2}";
            case GclKind.Block:
                return Annotate(node, node.Body) + Block(node.Body, depth);
            case GclKind.Expression:
                return Annotate(node) + Expression(node.Body, depth);
            case GclKind.Call:
                return $"{Annotate(node, node.Body)}{ProcReference(node)}({Values(WithoutEnd(node.Body), depth)})";
            case GclKind.Command:
                return $"!({Statement(node, depth).Trim()})";
            default:
                return $"!({Option(node, depth)})";
        }
    }

    private string Literal(GclNode node)
    {
        switch (node.Type)
        {
            case GclLiteral.Name:
                return _names.Format((uint)node.Value);
            case GclLiteral.Resource:
                return $"$res:{node.Value}";
            case GclLiteral.Proc:
                // Not split into number and select bit, because 0xFFFF and similar values are common here.
                return node.Mark == GclProcMark.Number ? $"p:proc{node.Value}" : $"p:{ProcReference(node)[1..]}";
            case GclLiteral.Vector:
                return $"vec:{BitConverter.ToInt32(node.Data, 0)},{BitConverter.ToInt32(node.Data, 4)}," +
                    $"{BitConverter.ToInt32(node.Data, 8)}";
        }
        var canonical = GclNode.Number(node.Value);
        return canonical.Kind == GclKind.Literal && canonical.Type == node.Type
            ? node.Value.ToString()
            : $"{node.Value}:{GclSyntax.NumberType(node.Type)}";
    }

    private string Values(IEnumerable<GclNode> nodes, int depth) =>
        string.Join(' ', nodes.Select(node => Value(node, depth)));

    private string ProcReference(GclNode node)
    {
        if (node.Mark == GclProcMark.Number)
        {
            var select = (node.Value & GclSyntax.SelectCall) != 0 ? ":select" : string.Empty;
            return $"@proc{node.Value & ~GclSyntax.SelectCall}{select}";
        }
        return _procsByHash.TryGetValue((uint)node.Value, out var id) ? $"@proc{id}" : $"@proc[{node.Value:x6}]";
    }

    private string Variable(GclNode node, int depth)
    {
        var code = (uint)node.Value;
        var tag = code >> 28;
        var prefix = tag switch { 1 => string.Empty, 2 => "arr.", _ => $"tag{tag}." };
        var bit = code >> 16 & 0xF;
        var text = $"${prefix}{GclSyntax.VariableType((int)(code >> 24 & 0xF))}@" +
            $"{GclSyntax.Region((int)(code >> 20 & 0xF))}:{code & 0xFFFF:x}";
        if (bit != 0)
        {
            text += $".b{bit}";
        }
        return node.Body.Count > 0 ? $"{text} {Values(node.Body, depth)}" : text;
    }

    /// <summary>Expressions are stored in stack order. This prints them with infix operators where that is exact.</summary>
    private string Expression(List<GclNode> nodes, int depth)
    {
        if (Infix(nodes, depth) is { } text)
        {
            return text.StartsWith('(') && IsOneGroup(text) ? text : $"({text})";
        }
        return $"%(rpn)({Values(nodes, depth)})";
    }

    private string? Infix(List<GclNode> nodes, int depth)
    {
        if (nodes.Count == 0 || nodes[^1] is not { Kind: GclKind.Operator, Value: GclSyntax.OperatorTag })
        {
            return null;
        }
        var stack = new Stack<(string Text, bool IsZero)>();
        foreach (var node in nodes.Take(nodes.Count - 1))
        {
            if (node.Kind is GclKind.Command or GclKind.Option)
            {
                // These print as !(...), which reads as a negation inside an infix expression.
                return null;
            }
            if (node.Kind != GclKind.Operator)
            {
                var text = Value(node, depth);
                // $(...) is a nested expression. Plain parentheses only group operators.
                stack.Push((node.Kind == GclKind.Expression && text[0] == '(' ? $"${text}" : text,
                    node is { Kind: GclKind.Small, Value: 0 }));
                continue;
            }
            var number = (int)node.Value & 0x1F;
            if (node.Value > GclSyntax.LastOperator || GclSyntax.OperatorText(number) is not { } symbol || stack.Count < 2)
            {
                return null;
            }
            var right = stack.Pop();
            var left = stack.Pop();
            if (!GclSyntax.IsUnary(number))
            {
                stack.Push(($"({left.Text} {symbol} {right.Text})", false));
            }
            else if (left.IsZero)
            {
                // The original compiler gives a unary operator a 0 as its left operand.
                stack.Push(($"({symbol} {right.Text})", false));
            }
            else
            {
                return null;
            }
        }
        return stack.Count == 1 ? stack.Pop().Text : null;
    }

    private static bool IsOneGroup(string text)
    {
        var depth = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '(')
            {
                depth++;
            }
            else if (text[index] == ')' && --depth == 0 && index != text.Length - 1)
            {
                return false;
            }
        }
        return true;
    }

    private string Option(GclNode node, int depth)
    {
        var name = _names.FormatOption(node.Letter, node.HasCode ? (uint)node.Value : null);
        return node.Body.Count > 0
            ? $"{Annotate(node)}{name} {Values(node.Body, depth)}"
            : Annotate(node) + name;
    }

    private string Statement(GclNode node, int depth)
    {
        var padding = Padding(depth);
        switch (node.Kind)
        {
            case GclKind.Command:
                return ControlFlow(node, depth) ?? Command(node, depth);
            case GclKind.Call:
                var arguments = Values(WithoutEnd(node.Body), depth + 1);
                return $"{padding}{Annotate(node, node.Body)}{ProcReference(node)}{(arguments.Length > 0 ? " " : "")}{arguments}";
            case GclKind.Expression:
                return padding + Annotate(node) + Expression(node.Body, depth);
            case GclKind.End:
                return $"{padding};";
            default:
                return $"{padding}. {Value(node, depth)}";
        }
    }

    private string Command(GclNode node, int depth)
    {
        var padding = Padding(depth);
        var output = new StringBuilder(padding);
        // The word switch always starts a switch block, so any other shape needs the hash.
        output.Append(Annotate(node, node.Body)).Append(node.Value == GclSyntax.Switch
            ? _names.FormatHash((uint)node.Value)
            : _names.Format((uint)node.Value));
        foreach (var argument in node.Arguments)
        {
            output.Append(' ').Append(Value(argument, depth + 1));
        }
        foreach (var part in WithoutEnd(node.Body))
        {
            output.Append(" \\\n").Append(padding).Append(Indent).Append(part.Kind == GclKind.Option
                ? Option(part, depth + 1)
                : $"!= {Value(part, depth + 1)}");
        }
        return output.ToString();
    }

    /// <summary>if and switch are commands whose branches are options. Returns null for any other shape.</summary>
    private string? ControlFlow(GclNode node, int depth)
    {
        var isIf = node.Value == GclSyntax.If;
        if (!isIf && node.Value != GclSyntax.Switch || node.HasWideArgumentQuirk || node.ArgumentShortfall != 0)
        {
            return null;
        }
        var options = WithoutEnd(node.Body).ToArray();
        if (options.Any(option => option.Kind != GclKind.Option))
        {
            return null;
        }
        var head = Padding(depth) + Annotate(node, node.Body);
        return isIf ? If(node, options, head, depth) : Switch(node, options, head, depth);
    }

    private string? If(GclNode node, GclNode[] options, string head, int depth)
    {
        if (!IsConditionAndBlock(node.Arguments))
        {
            return null;
        }
        var output = new StringBuilder(head);
        output.Append($"if {Value(node.Arguments[0], depth)} {Value(node.Arguments[1], depth)}");
        for (var index = 0; index < options.Length; index++)
        {
            var option = options[index];
            if (IsBranch(option, 'i', GclSyntax.ElseIfOption) && IsConditionAndBlock(option.Body))
            {
                output.Append($" {Annotate(option)}else if {Value(option.Body[0], depth)} {Value(option.Body[1], depth)}");
            }
            else if (IsBranch(option, 'e', GclSyntax.ElseOption) && index == options.Length - 1 &&
                option.Body is [{ Kind: GclKind.Block }])
            {
                output.Append($" {Annotate(option)}else {Value(option.Body[0], depth)}");
            }
            else
            {
                return null;
            }
        }
        return output.ToString();
    }

    private string? Switch(GclNode node, GclNode[] options, string head, int depth)
    {
        if (node.Arguments.Count != 1)
        {
            return null;
        }
        var output = new StringBuilder(head);
        output.Append($"switch {Value(node.Arguments[0], depth)} {{\n");
        foreach (var option in options)
        {
            output.Append(Padding(depth + 1)).Append(Annotate(option));
            if (IsBranch(option, 'c', GclSyntax.CaseOption) && option.Body is [_, { Kind: GclKind.Block }])
            {
                output.Append($"case {Value(option.Body[0], depth + 1)} {Value(option.Body[1], depth + 1)}\n");
            }
            else if (IsBranch(option, 'd', GclSyntax.DefaultOption) && option.Body is [{ Kind: GclKind.Block }])
            {
                output.Append($"default {Value(option.Body[0], depth + 1)}\n");
            }
            else
            {
                return null;
            }
        }
        return output.Append(Padding(depth)).Append('}').ToString();
    }

    private static bool IsBranch(GclNode option, char letter, uint code) =>
        option.Letter == letter && (!option.HasCode || option.Value == code);

    private static bool IsConditionAndBlock(List<GclNode> nodes) =>
        nodes is [{ Kind: GclKind.Expression }, { Kind: GclKind.Block }];

    private string Block(List<GclNode> nodes, int depth)
    {
        var output = new StringBuilder("{");
        foreach (var node in WithoutEnd(nodes))
        {
            output.Append('\n').Append(Statement(node, depth + 1));
        }
        return output.Length == 1 ? "{}" : output.Append('\n').Append(Padding(depth)).Append('}').ToString();
    }

    private static IEnumerable<GclNode> WithoutEnd(List<GclNode> nodes) =>
        nodes.Count > 0 && nodes[^1].IsEnd ? nodes.Take(nodes.Count - 1) : nodes;

    private static string Padding(int depth) => string.Concat(Enumerable.Repeat(Indent, depth));
}
