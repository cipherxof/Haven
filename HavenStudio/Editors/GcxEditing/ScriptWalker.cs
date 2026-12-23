using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using Serilog;

namespace HavenStudio.Editors.GcxEditing;

/// <summary>One side of an if or a switch. Two of the same command differ in <paramref name="Choice"/>.</summary>
/// <param name="Script">The script with the command.</param>
/// <param name="Decision">Which if or switch of that script it is, or -1 for a proc that nothing calls.</param>
/// <param name="Text">The condition, for the user.</param>
public sealed record ScriptBranch(string Script, int Decision, int Choice, string Text)
{
    public const int NotCalled = -1;

    public bool IsCalled => Decision != NotCalled;
}

/// <summary>A command with the values that it gets when the script runs.</summary>
/// <param name="Script">The script with the command.</param>
/// <param name="Branches">All conditions on the way to the command, the outermost first.</param>
public sealed record ScriptCommand(
    GclNode Node,
    IReadOnlyList<GclNode> Values,
    string Script,
    IReadOnlyList<ScriptBranch> Branches)
{
    /// <summary>What the command does, for example NewSky. It is the first value after "chara" or "command".</summary>
    public uint Kind => Node.Arguments.Count > 0 ? ScriptWalker.GetHash(Resolve(Node.Arguments[0])) : 0;

    /// <summary>False for a command of a proc that nothing calls.</summary>
    public bool IsCalled => Branches is not [{ IsCalled: false }, ..];

    public bool Has(uint option) => FindOption(option) != null;

    /// <summary>Whether <see cref="WithNumbers"/> can change an option. The caller of a proc can set its values too.</summary>
    public bool CanWrite(uint option) => FindOption(option)?.Body.TrueForAll(ScriptWalker.IsNumber) ?? true;

    /// <summary>The command with other numbers in an option. Values behind them stay. A missing option is added.</summary>
    public ScriptCommand WithNumbers(string option, IReadOnlyList<int> numbers)
    {
        var hash = GclNames.Hash(option);
        var parts = Node.Body.ToList();
        var index = parts.FindIndex(part => part is { Kind: GclKind.Option, HasCode: true } && part.Value == hash);
        if (index >= 0)
        {
            var old = parts[index].Body;
            // A number that stays the same keeps the form in which it was written.
            parts[index] = parts[index].With(parts[index].Arguments,
            [
                .. numbers.Select((number, place) =>
                    place < old.Count && old[place].Value == number ? old[place] : GclNode.Number(number)),
                .. old.Skip(numbers.Count)
            ]);
        }
        else
        {
            var end = parts.FindIndex(part => part.IsEnd);
            parts.Insert(end < 0 ? parts.Count : end, new GclNode
            {
                Kind = GclKind.Option,
                Letter = (byte)GclNames.OptionLetter(option),
                Value = hash,
                Body = numbers.Select(number => GclNode.Number(number)).ToList()
            });
        }
        return this with { Node = Node.With(Node.Arguments, parts) };
    }

    public IReadOnlyList<GclNode> Read(uint option) =>
        FindOption(option) is { } found ? found.Body.Where(value => !value.IsEnd).Select(Resolve).ToArray() : [];

    /// <returns>The numbers of an option, or null if it does not have that many.</returns>
    public float[]? ReadNumbers(uint option, int count)
    {
        var numbers = Read(option).Where(ScriptWalker.IsNumber).Select(value => (float)value.Value).ToArray();
        return numbers.Length >= count && numbers.Length > 0 ? numbers : null;
    }

    public float ReadNumber(uint option, float otherwise) => ReadNumbers(option, 1) is { } numbers ? numbers[0] : otherwise;

    /// <returns>The names of an option. Values that are only known while the script runs are left out.</returns>
    public IEnumerable<uint> ReadNames(uint option) => Read(option).Select(ScriptWalker.GetHash).Where(hash => hash != 0);

    private GclNode? FindOption(uint option) =>
        Node.Body.Find(part => part is { Kind: GclKind.Option, HasCode: true } && part.Value == option);

    private GclNode Resolve(GclNode node) => ScriptWalker.Resolve(node, Values);
}

/// <summary>
/// Follows a script from its start through calls, loops and conditions. The conditions are not decided, because they
/// depend on the game that is played. Only a switch over a fixed value has just one way. When it is known what some
/// commands answer, the conditions that depend on nothing else are decided as well.
/// </summary>
public sealed partial class ScriptWalker
{
    private const int MostCalls = 20000;
    private const int MostNestedResults = 16;
    private const string MainName = "main";

    private static readonly ILogger Log = Serilog.Log.ForContext<ScriptWalker>();
    private static readonly uint Foreach = Name("foreach");
    private static readonly uint NewForeach = Name("NewForeach");
    private const uint OtherForeach = 0x542B2D;
    private static readonly uint Data = Name("data");
    private static readonly uint ArgumentCount = Name("argc");
    private static readonly uint Execute = Name("exec");
    private static readonly uint Return = Name("return");

    private readonly List<List<GclNode>?> _procs = [];
    private readonly Dictionary<GclNode, int> _decisions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(int Proc, string Values), List<IReadOnlyList<ScriptBranch>>> _visited = [];
    private readonly HashSet<int> _called = [];
    private readonly List<ScriptCommand> _commands = [];
    private readonly GclNames _names;
    private readonly IReadOnlyDictionary<uint, long>? _answers;
    private readonly CancellationToken _cancellationToken;
    private int _calls;

    private ScriptWalker(GclNames names, IReadOnlyDictionary<uint, long>? answers, CancellationToken cancellationToken)
    {
        _names = names;
        _answers = answers;
        _cancellationToken = cancellationToken;
    }

    /// <param name="answers">What commands answer in the game to follow, by what they do.</param>
    /// <returns>The commands in the order in which they run. One can be there several times.</returns>
    public static IReadOnlyList<ScriptCommand> Walk(
        Gcx document,
        GclNames names,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<uint, long>? answers = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(names);
        var walker = new ScriptWalker(names, answers, cancellationToken);
        walker.WalkDocument(document);
        return walker._commands;
    }

    private void WalkDocument(Gcx document)
    {
        var main = Read(document.MainScript, MainName);
        for (var index = 0; index < document.ScriptDefinitions.Count; index++)
        {
            _procs.Add(Read(document.ScriptDefinitions[index].Script, ProcName(index + 1)));
        }

        WalkStatements(main ?? [], new Frame(MainName, [], []));
        for (var proc = 1; proc <= _procs.Count; proc++)
        {
            if (!_called.Contains(proc))
            {
                var name = ProcName(proc);
                Call(proc, [], [new ScriptBranch(name, ScriptBranch.NotCalled, 0, "never called")]);
            }
        }
    }

    private static List<GclNode>? Read(GcxScript? script, string name)
    {
        if (script?.Bytes is not { Length: > 0 } bytes)
        {
            return null;
        }
        try
        {
            return new GclBytecodeReader(bytes, 0, GclDialect.Mgs4).ReadSequence(bytes.Length);
        }
        catch (GclException exception)
        {
            Log.Warning(exception, "Could not follow script {Script}", name);
            return null;
        }
    }

    private void Call(int proc, IReadOnlyList<GclNode> values, IReadOnlyList<ScriptBranch> branches)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (proc < 1 || proc > _procs.Count || _procs[proc - 1] is not { } body)
        {
            return;
        }
        _called.Add(proc);

        // The same call under more conditions adds nothing. This also ends procs that call themselves.
        var key = (proc, Describe(values));
        if (!_visited.TryGetValue(key, out var ways))
        {
            _visited[key] = ways = [];
        }
        if (ways.Any(way => way.All(branches.Contains)) || ++_calls > MostCalls)
        {
            return;
        }
        ways.Add(branches);
        WalkStatements(body, new Frame(ProcName(proc), values, branches));
    }

    private void WalkStatements(IEnumerable<GclNode> nodes, Frame frame)
    {
        foreach (var node in nodes)
        {
            switch (node.Kind)
            {
                case GclKind.Block:
                    WalkStatements(node.Body, frame);
                    break;
                case GclKind.Call:
                    var values = node.Body.Where(value => !value.IsEnd).Select(value => Resolve(value, frame.Values)).ToArray();
                    Call((int)node.Value & ~GclSyntax.SelectCall, values, frame.Branches);
                    // A proc that is handed over runs where the called one uses it, which can be under a condition.
                    WalkValues(
                        _answers == null ? node.Body : node.Body.Where(value => !IsProc(Resolve(value, frame.Values))),
                        frame);
                    break;
                case GclKind.Command when node.Value == GclSyntax.If && node.Arguments is [_, { Kind: GclKind.Block }]:
                    WalkIf(node, frame);
                    break;
                case GclKind.Command when node.Value == GclSyntax.Switch && node.Arguments.Count == 1:
                    WalkSwitch(node, frame);
                    break;
                case GclKind.Command:
                    WalkCommand(node, frame);
                    break;
                case GclKind.Expression:
                    WalkValues(node.Body, frame);
                    break;
            }
        }
    }

    private void WalkIf(GclNode node, Frame frame)
    {
        var condition = Describe(node.Arguments[0]);
        var others = node.Body.Where(option => option.Kind == GclKind.Option).ToArray();
        WalkValues([node.Arguments[0]], frame);
        if (IsDecided(node.Arguments[0], node.Arguments[1], 0, $"if {condition}"))
        {
            return;
        }
        for (var index = 0; index < others.Length; index++)
        {
            if (others[index].Body is [{ Kind: GclKind.Expression } next, { Kind: GclKind.Block } block])
            {
                if (IsDecided(next, block, index + 1, $"else if {Describe(next)}"))
                {
                    return;
                }
            }
            else if (others[index].Body is [{ Kind: GclKind.Block } rest])
            {
                var text = others.Length == 1 ? $"unless {condition}" : "otherwise";
                WalkStatements(rest.Body, Branch(node, frame, index + 1, text));
            }
        }

        // Follows a side unless its condition is known to be false. When it is known to be true, no other side runs.
        bool IsDecided(GclNode test, GclNode block, int choice, string text)
        {
            var result = Evaluate(test, frame.Values);
            if (result != 0)
            {
                WalkStatements(block.Body, Branch(node, frame, choice, text));
            }
            return result is not (null or 0);
        }
    }

    private void WalkSwitch(GclNode node, Frame frame)
    {
        // The value is mostly in brackets.
        var value = Resolve(
            node.Arguments[0] is { Kind: GclKind.Expression, Body: [var only, { Kind: GclKind.Operator }] }
                ? only
                : node.Arguments[0],
            frame.Values);
        var cases = node.Body.Where(option => option.Kind == GclKind.Option).ToArray();
        if ((IsNumber(value) ? value.Value : Evaluate(value, frame.Values)) is { } known)
        {
            WalkStatements(FindCase(cases, known)?.Body ?? [], frame);
            return;
        }

        var text = Describe(value);
        for (var index = 0; index < cases.Length; index++)
        {
            var (label, block) = cases[index].Body switch
            {
                [var number, { Kind: GclKind.Block } body] => ($"if {text} is {Describe(number)}", body),
                [{ Kind: GclKind.Block } body] => ($"if {text} is anything else", body),
                _ => (string.Empty, null)
            };
            if (block != null)
            {
                WalkStatements(block.Body, Branch(node, frame, index, label));
            }
        }
    }

    private static GclNode? FindCase(GclNode[] cases, long value)
    {
        var match = Array.Find(cases, option => option.Body is [var number, { Kind: GclKind.Block }] &&
                IsNumber(number) && number.Value == value) ??
            Array.Find(cases, option => option.Body is [{ Kind: GclKind.Block }]);
        return match?.Body.Find(part => part.Kind == GclKind.Block);
    }

    private void WalkCommand(GclNode node, Frame frame)
    {
        var command = new ScriptCommand(node, frame.Values, frame.Script, frame.Branches);
        if (command.Kind is var kind && (kind == Foreach || kind == NewForeach || kind == OtherForeach) &&
            command.Has(Data))
        {
            WalkRows(command, frame);
            return;
        }

        _commands.Add(command);
        if (_answers != null)
        {
            WalkValues(node.Arguments.Where(value => value.Kind == GclKind.Argument), frame);
        }
        foreach (var part in node.Body)
        {
            // What an event runs gets other values than the proc around it.
            var isExecuted = part.Body.Exists(value => value.Kind == GclKind.Block);
            WalkValues(part.Body, isExecuted ? frame with { Values = [] } : frame);
        }
    }

    /// <summary>A loop runs its block for every row of data, with the row in place of the arguments.</summary>
    private void WalkRows(ScriptCommand loop, Frame frame)
    {
        var values = loop.Read(Data);
        var width = loop.Read(ArgumentCount) is [var count, ..] && IsNumber(count) ? (int)count.Value : 0;
        var blocks = loop.Read(Execute).Where(value => value.Kind == GclKind.Block).ToArray();
        for (var row = 0; width > 0 && row + width <= values.Count; row += width)
        {
            WalkStatements(blocks, frame with { Values = values.Skip(row).Take(width).ToArray() });
        }
    }

    /// <summary>Blocks and procs can be values of a command that runs them later.</summary>
    private void WalkValues(IEnumerable<GclNode> values, Frame frame)
    {
        foreach (var item in values)
        {
            var value = _answers != null && Resolve(item, frame.Values) is var resolved && IsProc(resolved) ? resolved : item;
            switch (value.Kind)
            {
                case GclKind.Block or GclKind.Call or GclKind.Command:
                    WalkStatements([value], frame);
                    break;
                case GclKind.Literal when IsProc(value):
                    Call((int)value.Value & ~GclSyntax.SelectCall, [], frame.Branches);
                    break;
                case GclKind.Expression or GclKind.Option:
                    WalkValues(value.Body, frame);
                    break;
            }
        }
    }

    /// <returns>Null for a value that depends on more than the answers.</returns>
    private long? Evaluate(GclNode node, IReadOnlyList<GclNode> values, int depth = 0)
    {
        if (_answers == null || depth > MostNestedResults)
        {
            return null;
        }
        node = Unwrap(Resolve(node, values));
        return node.Kind switch
        {
            GclKind.Expression => EvaluateExpression(node.Body, values, depth),
            GclKind.Command => _answers.TryGetValue(new ScriptCommand(node, values, string.Empty, []).Kind, out var answer)
                ? answer
                : null,
            GclKind.Call => FindResult(
                (int)node.Value & ~GclSyntax.SelectCall,
                node.Body.Where(value => !value.IsEnd).Select(value => Resolve(value, values)).ToArray(),
                depth + 1),
            _ => IsNumber(node) ? node.Value : null
        };
    }

    private long? EvaluateExpression(List<GclNode> nodes, IReadOnlyList<GclNode> values, int depth)
    {
        var stack = new Stack<long?>();
        foreach (var node in nodes)
        {
            if (node is { Kind: GclKind.Operator, Value: GclSyntax.OperatorTag })
            {
                break;
            }
            if (node.Kind != GclKind.Operator)
            {
                stack.Push(Evaluate(node, values, depth + 1));
                continue;
            }
            if (stack.Count < 2)
            {
                return null;
            }
            // An operator with one operand has a 0 before it.
            var right = stack.Pop();
            var left = stack.Pop();
            stack.Push(GclSyntax.OperatorText((int)node.Value & 0x1F) switch
            {
                "&&" => left == 0 || right == 0 ? 0 : left == null || right == null ? null : 1,
                "||" => left is not (null or 0) || right is not (null or 0) ? 1 : left == null || right == null ? null : 0,
                "!" => right == null ? null : ToNumber(right == 0),
                _ when left == null || right == null => null,
                "==" => ToNumber(left == right),
                "!=" => ToNumber(left != right),
                "<" => ToNumber(left < right),
                "<=" => ToNumber(left <= right),
                ">" => ToNumber(left > right),
                ">=" => ToNumber(left >= right),
                _ => null
            });
        }
        return stack.Count == 1 ? stack.Pop() : null;

        static long ToNumber(bool value) => value ? 1 : 0;
    }

    /// <summary>What a proc returns.</summary>
    private long? FindResult(int proc, IReadOnlyList<GclNode> values, int depth)
    {
        return proc >= 1 && proc <= _procs.Count && _procs[proc - 1] is { } body && Follow(body, out var result) ? result : null;

        // Whether the statements end in a return. What is not known when the way to it is not clear.
        bool Follow(IEnumerable<GclNode> nodes, out long? found)
        {
            found = null;
            foreach (var node in nodes)
            {
                switch (node.Kind)
                {
                    case GclKind.Block when Follow(node.Body, out found):
                        return true;
                    case GclKind.Command when node.Value == Return:
                        found = node.Arguments is [var value, ..] ? Evaluate(value, values, depth) : null;
                        return true;
                    case GclKind.Command when node.Value == GclSyntax.Switch:
                        return true;
                    case GclKind.Command when node.Value == GclSyntax.If && node.Arguments is [_, { Kind: GclKind.Block }]:
                        if (!FindSide(node, values, depth, out var side))
                        {
                            return true;
                        }
                        if (Follow(side, out found))
                        {
                            return true;
                        }
                        break;
                }
            }
            return false;
        }
    }

    private bool FindSide(GclNode node, IReadOnlyList<GclNode> values, int depth, out IReadOnlyList<GclNode> side)
    {
        side = [];
        IEnumerable<IReadOnlyList<GclNode>> sides =
            [node.Arguments, .. node.Body.Where(option => option.Kind == GclKind.Option).Select(option => option.Body)];
        foreach (var candidate in sides)
        {
            var result = candidate.Count > 1 ? Evaluate(candidate[0], values, depth) : 1;
            if (result == null)
            {
                return false;
            }
            if (result != 0)
            {
                side = candidate[^1].Body;
                return true;
            }
        }
        return true;
    }

    private Frame Branch(GclNode node, Frame frame, int choice, string text)
    {
        if (!_decisions.TryGetValue(node, out var decision))
        {
            _decisions[node] = decision = _decisions.Count;
        }
        return frame with { Branches = [.. frame.Branches, new ScriptBranch(frame.Script, decision, choice, text)] };
    }

    internal static GclNode Resolve(GclNode node, IReadOnlyList<GclNode> values) =>
        node.Kind == GclKind.Argument && node.Value >= 1 && node.Value <= values.Count
            ? values[(int)node.Value - 1]
            : node;

    /// <summary>What a command or a proc answers is in brackets.</summary>
    private static GclNode Unwrap(GclNode node)
    {
        while (node is { Kind: GclKind.Block, Body: [_] or [_, { IsEnd: true }] } or
               { Kind: GclKind.Expression, Body: [_, { Kind: GclKind.Operator }] })
        {
            node = node.Body[0];
        }
        return node;
    }

    private static bool IsProc(GclNode node) =>
        node is { Kind: GclKind.Literal, Type: GclLiteral.Proc, Mark: GclProcMark.Number };

    /// <returns>0 for a value that is not known before the script runs.</returns>
    internal static uint GetHash(GclNode node) => node.Kind switch
    {
        GclKind.Literal when node.Type == GclLiteral.Name => (uint)node.Value,
        GclKind.Array => (uint)node.Value,
        GclKind.String => GclNames.Hash(Encoding.ASCII.GetString(node.Data).TrimEnd('\0')),
        _ => 0
    };

    internal static bool IsNumber(GclNode node) =>
        node.Kind == GclKind.Small || node is { Kind: GclKind.Literal, Type: not (GclLiteral.Vector or GclLiteral.Name) };

    /// <summary>A condition in one line, without the brackets that only the text of a script needs.</summary>
    private string Describe(GclNode node)
    {
        var text = Spaces().Replace(GclDecompiler.DecompileValue(node, _names), " ");
        text = Command().Replace(text, "$1");
        return node.Kind == GclKind.Expression && text.Length > 2 && text[0] == '(' && text[^1] == ')' ? text[1..^1] : text;
    }

    private string Describe(IEnumerable<GclNode> values) =>
        string.Join(' ', values.Select(value => GclDecompiler.DecompileValue(value, GclNames.Empty)));

    private static string ProcName(int number) => $"proc{number}";

    private static uint Name(string name) => GclNames.Hash(name);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\{ (?:command |@)?([^{}]*?) \}")]
    private static partial Regex Command();

    private sealed record Frame(string Script, IReadOnlyList<GclNode> Values, IReadOnlyList<ScriptBranch> Branches);
}
