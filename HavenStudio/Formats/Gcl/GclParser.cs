using System;
using System.Collections.Generic;
using System.Globalization;

namespace HavenStudio.Formats.Gcl;

/// <summary>Turns tokens into nodes, one statement or value at a time.</summary>
internal sealed class GclParser
{
    private const int MaximumDepth = 1000;

    private readonly string _text;
    private readonly List<GclToken> _tokens;
    private readonly List<(GclNode Node, GclToken Token)> _unresolved = [];
    private int _index;
    private int _depth;

    public GclParser(string text, GclDialect dialect)
    {
        _text = text;
        _tokens = GclTokenizer.Tokenize(text);
        Dialect = dialect;
    }

    /// <summary>Encoding details from %(...). See <see cref="GclNode"/>.</summary>
    internal readonly record struct Notes(
        int SizeWidth,
        int Shortfall,
        bool ArgumentsWide,
        int ArgumentShortfall,
        bool HasNoEnd,
        bool IsStackOrder);

    public GclDialect Dialect { get; set; }
    public List<GclReference>? References { get; init; }
    /// <summary>Offset just after the token read last.</summary>
    public int LastEnd => _index == 0 ? 0 : _tokens[_index - 1].Offset + _tokens[_index - 1].Length;

    public ReadOnlySpan<char> Text(GclToken token) => _text.AsSpan(token.Offset, token.Length);
    public GclToken Peek() => _tokens[_index];
    // The end token stays current, so an unexpected end is always reported there.
    public GclToken Next() => _tokens[_index].Kind == GclTokenKind.End ? _tokens[_index] : _tokens[_index++];

    public GclToken SkipNewLines()
    {
        while (_tokens[_index].Kind == GclTokenKind.NewLine)
        {
            _index++;
        }
        return _tokens[_index];
    }

    public GclException Error(string message, GclToken token) => new(message, token.Line, token.Column, token.Length);

    public string Describe(GclToken token) => token.Kind switch
    {
        GclTokenKind.End => "the end of the script",
        GclTokenKind.NewLine => "the end of the line",
        _ => $"\"{Text(token)}\""
    };

    public byte[] Hex(ReadOnlySpan<char> text, GclToken token)
    {
        try
        {
            return Convert.FromHexString(text);
        }
        catch (FormatException)
        {
            throw Error("Expected pairs of hex digits.", token);
        }
    }

    /// <summary>Hash of a name, [hash] or [hash/Label], or null for other text.</summary>
    public static uint? ParseName(ReadOnlySpan<char> text)
    {
        if (GclNames.IsIdentifier(text))
        {
            return GclNames.Hash(text);
        }
        // The first bracket that closes must be the last character: [hash/Label][1] is an element, not a name.
        if (text.Length < 3 || text[0] != '[' || text.IndexOf(']') != text.Length - 1)
        {
            return null;
        }
        text = text[1..^1];
        if (text.IndexOf('/') is >= 0 and var slash)
        {
            text = text[..slash];
        }
        return ParseHex(text) & 0xFFFFFF;
    }

    /// <summary>Gives Peace Walker calls, which are written by number, the name hash of their proc.</summary>
    public void ResolveProcs(Dictionary<int, uint> names)
    {
        foreach (var (node, token) in _unresolved)
        {
            if (!names.TryGetValue((int)node.Value, out var hash))
            {
                throw Error($"There is no proc {node.Value}.", token);
            }
            node.Value = hash;
            node.Mark = GclProcMark.Hash;
        }
        _unresolved.Clear();
    }

    public Notes Annotation()
    {
        if (Peek().Kind != GclTokenKind.Annotation)
        {
            return default;
        }
        var token = Next();
        var notes = new Notes();
        foreach (var range in Text(token)[2..^1].Split(','))
        {
            var item = Text(token)[2..^1][range].Trim();
            if (item.IsEmpty)
            {
                continue;
            }
            var equals = item.IndexOf('=');
            var number = 0;
            if (equals >= 0 && !int.TryParse(item[(equals + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out number))
            {
                throw Error($"\"{item}\" needs a number.", token);
            }
            notes = (equals < 0 ? item : item[..equals]) switch
            {
                "w" when number <= 3 => notes with { SizeWidth = number },
                "short" => notes with { Shortfall = number },
                "aw" => notes with { ArgumentsWide = number != 0 },
                "ashort" => notes with { ArgumentShortfall = number },
                "noend" => notes with { HasNoEnd = true },
                "rpn" => notes with { IsStackOrder = true },
                _ => throw Error($"Unknown annotation \"{item}\".", token)
            };
        }
        return notes;
    }

    public bool IsEndOfStatement() => Peek().Kind is GclTokenKind.NewLine or GclTokenKind.End || Is('}') || Is(')');

    public GclNode Block(Notes notes)
    {
        var open = Expect('{');
        var body = new List<GclNode>();
        while (true)
        {
            SkipNewLines();
            if (Is('}'))
            {
                Next();
                break;
            }
            if (Peek().Kind == GclTokenKind.End)
            {
                throw Error("This { has no closing }.", open);
            }
            body.Add(Statement());
        }
        if (!notes.HasNoEnd)
        {
            body.Add(GclNode.End());
        }
        return new GclNode { Kind = GclKind.Block, SizeWidth = notes.SizeWidth, Shortfall = notes.Shortfall, Body = body };
    }

    public GclNode Value() => Value(Annotation());

    private GclNode Value(Notes notes)
    {
        var token = Peek();
        if (++_depth > MaximumDepth)
        {
            throw Error("Values are nested too deeply.", token);
        }
        var node = token.Kind switch
        {
            GclTokenKind.Punctuation when Is('{') => Block(notes),
            GclTokenKind.Punctuation when Is('(') => Expression(notes),
            GclTokenKind.String => StringValue(Next()),
            GclTokenKind.Word => WordValue(Next(), notes),
            _ => throw Error($"Expected a value instead of {Describe(token)}.", token)
        };
        _depth--;
        return node;
    }

    private GclNode StringValue(GclToken token)
    {
        byte[] data;
        try
        {
            data = GclStrings.Parse(Text(token));
        }
        catch (FormatException exception)
        {
            throw Error(exception.Message, token);
        }
        if (data.Length > GclBytecodeWriter.MaximumStringLength)
        {
            throw Error(
                $"This string takes {data.Length} bytes, but 255 is the limit. Move it to the resources as an s entry.",
                token);
        }
        Note(GclReferenceKind.String, token, (uint)data.Length);
        return new GclNode { Kind = GclKind.String, Data = data };
    }

    private GclNode WordValue(GclToken token, Notes notes)
    {
        var text = Text(token);
        if (text is ";")
        {
            return GclNode.End();
        }
        if (text is "!")
        {
            Expect('(');
            var statement = IsOption() ? Option(0) : Statement();
            Expect(')');
            return statement;
        }
        if (text[0] == '$')
        {
            return DollarValue(text, token);
        }
        if (text.StartsWith("@proc"))
        {
            var (id, mark) = ProcTarget(text, token);
            Expect('(');
            var body = new List<GclNode>();
            while (SkipNewLines().Kind != GclTokenKind.End && !Is(')'))
            {
                body.Add(Value());
            }
            Expect(')');
            return Call(id, mark, body, notes, token);
        }
        if (text.StartsWith("p:"))
        {
            return ProcValue(text[2..], token);
        }
        if (text.StartsWith("op:"))
        {
            return OperatorValue(text, token);
        }
        if (text.StartsWith("vec:"))
        {
            return VectorValue(text[4..], token);
        }
        if (char.IsAsciiDigit(text[0]) || text[0] == '-' && text.Length > 1 && char.IsAsciiDigit(text[1]))
        {
            return NumberValue(text, token);
        }
        if (ParseName(text) is { } hash)
        {
            Note(GclReferenceKind.Word, token, hash);
            return GclNode.Literal(GclLiteral.Name, hash);
        }
        if (text[^1] == ']' && text.LastIndexOf('[') is > 0 and var bracket && ParseName(text[..bracket]) is { } array &&
            byte.TryParse(text[(bracket + 1)..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var element))
        {
            Note(GclReferenceKind.Word, token, array);
            return new GclNode { Kind = GclKind.Array, Value = array, Type = element };
        }
        throw Error($"{Describe(token)} is not a value.", token);
    }

    private GclNode NumberValue(ReadOnlySpan<char> text, GclToken token)
    {
        var colon = text.IndexOf(':');
        var digits = colon < 0 ? text : text[..colon];
        long value;
        if (digits.StartsWith("0x"))
        {
            if (!long.TryParse(digits[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value))
            {
                throw Error($"{Describe(token)} is not a number.", token);
            }
        }
        else if (!long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
        {
            throw Error($"{Describe(token)} is not a number.", token);
        }

        if (colon < 0)
        {
            return value is >= int.MinValue and <= uint.MaxValue
                ? GclNode.Number(value)
                : throw Error("Numbers have at most 32 bits.", token);
        }
        var typeName = text[(colon + 1)..];
        if (typeName is "small")
        {
            return value is >= -1 and <= 62
                ? GclNode.Small(value)
                : throw Error("A small number is from -1 to 62.", token);
        }
        var type = GclSyntax.FindNumberType(typeName.ToString()) ??
            throw Error($"Unknown number type \"{typeName}\".", token);
        var bits = 8 * GclLiteral.Size(type);
        return value >= -(1L << (bits - 1)) && value < 1L << bits
            ? GclNode.Literal(type, value)
            : throw Error($"{value} does not fit in {typeName}.", token);
    }

    private GclNode VectorValue(ReadOnlySpan<char> text, GclToken token)
    {
        var data = new byte[12];
        var count = 0;
        foreach (var range in text.Split(','))
        {
            if (count == 3 || !long.TryParse(text[range], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                    out var component) || component is < int.MinValue or > uint.MaxValue)
            {
                throw Invalid();
            }
            BitConverter.TryWriteBytes(data.AsSpan(4 * count++), unchecked((int)component));
        }
        return count == 3 ? new GclNode { Kind = GclKind.Literal, Type = GclLiteral.Vector, Data = data } : throw Invalid();

        GclException Invalid() => Error("A vector is three whole numbers, such as vec:0,100,-50.", token);
    }

    private GclNode OperatorValue(ReadOnlySpan<char> text, GclToken token) =>
        byte.TryParse(text[3..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) &&
        code is >= 0xA0 and < 0xC0
            ? GclNode.Operator(code)
            : throw Error("Operator codes are from op:a0 to op:bf.", token);

    private GclNode ProcValue(ReadOnlySpan<char> text, GclToken token)
    {
        if (text.StartsWith("proc"))
        {
            text = text[4..];
        }
        if (text.Length > 2 && text[0] == '[' && text[^1] == ']' && ParseHex(text[1..^1]) is <= 0xFFFFFF and var hash)
        {
            return GclNode.Literal(GclLiteral.Proc, hash, GclProcMark.Hash);
        }
        if (!ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            throw Error("Expected a proc number, such as p:proc12.", token);
        }
        Note(GclReferenceKind.ProcValue, token, id);
        return Track(GclNode.Literal(
            GclLiteral.Proc, id, Dialect.CallsByHash ? GclProcMark.Unresolved : GclProcMark.Number), token);
    }

    private GclNode DollarValue(ReadOnlySpan<char> text, GclToken token)
    {
        if (text is "$status")
        {
            return new GclNode { Kind = GclKind.Argument, Data = [0x40] };
        }
        if (text.StartsWith("$res:"))
        {
            if (!ushort.TryParse(text[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var resource))
            {
                throw Error("Expected a resource number, such as $res:12.", token);
            }
            Note(GclReferenceKind.Resource, token, resource);
            return GclNode.Literal(GclLiteral.Resource, resource);
        }
        if (text.IndexOf('@') is > 0 and var at)
        {
            return VariableValue(text, at, token);
        }
        if (text.StartsWith("$local") &&
            byte.TryParse(text[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var local) && local < 16)
        {
            return new GclNode { Kind = GclKind.Local, Value = 0x90 | local };
        }
        if (text.StartsWith("$arg"))
        {
            var number = text[4..];
            byte[]? raw = null;
            if (number.IndexOf(":raw") is >= 0 and var suffix)
            {
                raw = Hex(number[(suffix + 4)..], token);
                number = number[..suffix];
            }
            if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var argument) &&
                argument <= 15 + byte.MaxValue)
            {
                raw ??= argument < 15 ? [(byte)(0x40 | argument)] : [0x4F, (byte)(argument - 15)];
                return new GclNode { Kind = GclKind.Argument, Value = argument, Data = raw };
            }
        }
        throw Error($"{Describe(token)} is not a variable.", token);
    }

    /// <summary>Reads $TYPE@REGION:OFFSET, with arr. in front for arrays and .bN behind for a bit.</summary>
    private GclNode VariableValue(ReadOnlySpan<char> text, int at, GclToken token)
    {
        var tag = 1;
        var type = text[1..at];
        var place = text[(at + 1)..];
        if (type.StartsWith("arr."))
        {
            tag = 2;
            type = type[4..];
        }
        else if (type.StartsWith("tag") && type.IndexOf('.') is >= 0 and var end)
        {
            if (!int.TryParse(type[3..end], NumberStyles.None, CultureInfo.InvariantCulture, out tag) || tag is not (1 or 2))
            {
                throw Error("Variables have tag 1 or 2.", token);
            }
            type = type[(end + 1)..];
        }

        var bit = 0;
        if (place.LastIndexOf(".b") is >= 0 and var bitStart)
        {
            if (!int.TryParse(place[(bitStart + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out bit) || bit > 15)
            {
                throw Error("Variable bits are from 0 to 15.", token);
            }
            place = place[..bitStart];
        }
        var colon = place.IndexOf(':');
        if (colon < 0 || GclSyntax.FindVariableType(type.ToString()) is not { } typeCode ||
            GclSyntax.FindRegion(place[..colon].ToString()) is not { } region ||
            !ushort.TryParse(place[(colon + 1)..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var offset))
        {
            throw Error("Variables look like $s16@var:1a or $bit@link:20.b3.", token);
        }
        return new GclNode
        {
            Kind = GclKind.Variable,
            Value = (long)tag << 28 | (long)typeCode << 24 | (long)region << 20 | (long)bit << 16 | offset,
            Body = tag == 2 ? [Value(), Value()] : []
        };
    }

    private GclNode Expression(Notes notes)
    {
        List<GclNode> nodes;
        if (notes.IsStackOrder)
        {
            Expect('(');
            nodes = [];
            while (!Is(')'))
            {
                nodes.Add(Value());
            }
            Next();
        }
        else
        {
            nodes = Group();
            nodes.Add(GclNode.Operator(GclSyntax.OperatorTag));
        }
        return new GclNode
        {
            Kind = GclKind.Expression,
            SizeWidth = notes.SizeWidth,
            Shortfall = notes.Shortfall,
            Body = nodes
        };
    }

    private List<GclNode> Group()
    {
        var open = Expect('(');
        if (++_depth > MaximumDepth)
        {
            throw Error("Values are nested too deeply.", open);
        }
        var token = Peek();
        List<GclNode> nodes;
        if (token.Kind == GclTokenKind.Word && GclSyntax.UnaryOperator(Text(token).ToString()) is > 0 and var unary)
        {
            Next();
            nodes = [GclNode.Small(0), .. Operand(), GclNode.Operator(GclSyntax.OperatorTag | unary)];
        }
        else
        {
            nodes = Operand();
            token = Peek();
            if (token.Kind == GclTokenKind.Word && GclSyntax.BinaryOperator(Text(token).ToString()) is > 0 and var binary)
            {
                Next();
                nodes.AddRange(Operand());
                nodes.Add(GclNode.Operator(GclSyntax.OperatorTag | binary));
            }
        }
        if (!Is(')'))
        {
            throw Error(
                $"Expected ) instead of {Describe(Peek())}. Each operator needs its own parentheses: ((a + b) + c).",
                Peek());
        }
        Next();
        _depth--;
        return nodes;
    }

    private List<GclNode> Operand()
    {
        if (Is('('))
        {
            return Group();
        }
        if (Peek().Kind == GclTokenKind.Word && Text(Peek()) is "$")
        {
            Next();
            return [Expression(Annotation())];
        }
        return [Value()];
    }

    private GclNode Statement()
    {
        var notes = Annotation();
        var token = Peek();
        if (Is('('))
        {
            return Value(notes);
        }
        if (token.Kind != GclTokenKind.Word)
        {
            throw Error($"Expected a statement instead of {Describe(token)}.", token);
        }
        Next();
        var text = Text(token);
        if (text is ";")
        {
            return GclNode.End();
        }
        if (text is ".")
        {
            return Value();
        }
        if (text.StartsWith("@"))
        {
            var (id, mark) = ProcTarget(text, token);
            var arguments = new List<GclNode>();
            while (!IsEndOfStatement())
            {
                arguments.Add(Value());
            }
            return Call(id, mark, arguments, notes, token);
        }
        return Command(token, notes);
    }

    private GclNode Command(GclToken token, Notes notes)
    {
        var text = Text(token);
        var code = ParseName(text) ?? throw Error($"{Describe(token)} is not a command.", token);
        Note(GclReferenceKind.Command, token, code);
        var arguments = new List<GclNode>();
        var body = new List<GclNode>();
        if (text is "switch")
        {
            arguments.Add(Value());
            Cases(body);
        }
        else
        {
            var isIf = text is "if";
            while (!IsEndOfStatement() && !IsOption() && !IsBareValue() && !(isIf && IsElse()))
            {
                arguments.Add(Value());
            }
            while (isIf && IsElse())
            {
                var branch = Annotation();
                Next();
                if (Peek().Kind == GclTokenKind.Word && Text(Peek()) is "if")
                {
                    Next();
                    body.Add(Branch('i', GclSyntax.ElseIfOption, [Value(), Value()], branch));
                }
                else
                {
                    body.Add(Branch('e', GclSyntax.ElseOption, [Value()], branch));
                }
            }
            while (!IsEndOfStatement())
            {
                if (IsBareValue())
                {
                    Next();
                    body.Add(Value());
                }
                else
                {
                    body.Add(Option(code));
                }
            }
        }
        if (!notes.HasNoEnd)
        {
            body.Add(GclNode.End());
        }
        var node = new GclNode
        {
            Kind = GclKind.Command,
            Value = code,
            SizeWidth = notes.SizeWidth,
            Shortfall = notes.Shortfall,
            ArgumentsWide = notes.ArgumentsWide,
            ArgumentShortfall = notes.ArgumentShortfall,
            Arguments = arguments,
            Body = body
        };
        return node.ArgumentsLength <= 0x7FFF ? node : throw Error("This command has too many arguments.", token);
    }

    private void Cases(List<GclNode> body)
    {
        var open = Expect('{');
        while (true)
        {
            SkipNewLines();
            if (Is('}'))
            {
                Next();
                return;
            }
            if (Peek().Kind == GclTokenKind.End)
            {
                throw Error("This { has no closing }.", open);
            }
            var notes = Annotation();
            var token = Next();
            body.Add(Text(token) switch
            {
                "case" => Branch('c', GclSyntax.CaseOption, [Value(), Value()], notes),
                "default" => Branch('d', GclSyntax.DefaultOption, [Value()], notes),
                _ => throw Error($"Expected case or default instead of {Describe(token)}.", token)
            });
        }
    }

    private GclNode Branch(char letter, uint code, List<GclNode> body, Notes notes) => new()
    {
        Kind = GclKind.Option,
        Letter = (byte)letter,
        HasCode = Dialect.HasOptionCodes,
        Value = Dialect.HasOptionCodes ? code : 0,
        SizeWidth = notes.SizeWidth,
        Shortfall = notes.Shortfall,
        Body = body
    };

    /// <summary>Reads -name, -X[hash] or -\xNN[hash]. MGS3 options are only -X or -\xNN.</summary>
    private GclNode Option(uint command)
    {
        var notes = Annotation();
        var token = Next();
        var text = Text(token);
        var name = text.Length > 1 && text[0] == '-' ? text[1..] : throw Invalid();
        uint? code = null;
        if (name[^1] == ']' && name.IndexOf('[') is > 0 and var bracket)
        {
            code = ParseHex(name[(bracket + 1)..^1]) & 0xFFFFFF ?? throw Invalid();
            name = name[..bracket];
        }

        byte letter;
        if (name.Length == 4 && name.StartsWith("\\x"))
        {
            letter = (byte)(ParseHex(name[2..]) ?? throw Invalid());
        }
        else if (char.IsAsciiLetter(name[0]) && GclNames.IsIdentifier(name) && (code == null || name.Length == 1))
        {
            letter = (byte)GclNames.OptionLetter(name);
            code ??= GclNames.Hash(name);
        }
        else
        {
            throw Invalid();
        }
        if (!Dialect.HasOptionCodes)
        {
            if (text.Contains('[') || name[0] != '\\' && name.Length > 1)
            {
                throw Error("MGS3 options are one letter, such as -W.", token);
            }
            code = null;
        }
        else if (code == null)
        {
            throw Invalid();
        }
        Note(GclReferenceKind.Option, token, code ?? 0, letter, command);

        var body = new List<GclNode>();
        while (!IsEndOfStatement() && !IsOption() && !IsBareValue())
        {
            body.Add(Value());
        }
        return Branch((char)letter, code ?? 0, body, notes);

        GclException Invalid() => Error($"Expected an option such as -name instead of {Describe(token)}.", token);
    }

    private GclNode Call(int id, GclProcMark mark, List<GclNode> body, Notes notes, GclToken token)
    {
        if (!notes.HasNoEnd)
        {
            body.Add(GclNode.End());
        }
        return Track(new GclNode
        {
            Kind = GclKind.Call,
            Value = id,
            Mark = mark,
            SizeWidth = notes.SizeWidth,
            Shortfall = notes.Shortfall,
            Body = body
        }, token);
    }

    private (int Id, GclProcMark Mark) ProcTarget(ReadOnlySpan<char> text, GclToken token)
    {
        text = text.StartsWith("@proc") ? text[5..] : throw Invalid();
        if (text.Length > 2 && text[0] == '[' && text[^1] == ']' && Dialect.CallsByHash)
        {
            return ParseHex(text[1..^1]) is <= 0xFFFFFF and var hash ? ((int)hash, GclProcMark.Hash) : throw Invalid();
        }
        var isSelect = text.EndsWith(":select");
        if (isSelect)
        {
            text = text[..^7];
        }
        if (!ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            isSelect && id >= GclSyntax.SelectCall)
        {
            throw Invalid();
        }
        if (Dialect.CallsByHash)
        {
            if (isSelect)
            {
                throw Error("Peace Walker has no :select calls.", token);
            }
            Note(GclReferenceKind.Call, token, id);
            return (id, GclProcMark.Unresolved);
        }
        Note(GclReferenceKind.Call, token, (uint)(id & ~GclSyntax.SelectCall));
        return (isSelect ? id | GclSyntax.SelectCall : id, GclProcMark.Number);

        GclException Invalid() => Error($"Expected a call such as @proc12 instead of {Describe(token)}.", token);
    }

    private GclNode Track(GclNode node, GclToken token)
    {
        if (node.Mark == GclProcMark.Unresolved)
        {
            _unresolved.Add((node, token));
        }
        return node;
    }

    private void Note(GclReferenceKind kind, GclToken token, uint value, byte letter = 0, uint command = 0) =>
        References?.Add(new GclReference(kind, token, value, letter, command));

    private bool Is(char punctuation) =>
        Peek() is { Kind: GclTokenKind.Punctuation } token && _text[token.Offset] == punctuation;

    /// <summary>"!=" between options marks a value that belongs to no option.</summary>
    private bool IsBareValue() => Peek().Kind == GclTokenKind.Word && Text(Peek()) is "!=";

    private bool IsElse()
    {
        var token = Peek().Kind == GclTokenKind.Annotation ? _tokens[_index + 1] : Peek();
        return token.Kind == GclTokenKind.Word && Text(token) is "else";
    }

    private bool IsOption()
    {
        var token = Peek().Kind == GclTokenKind.Annotation ? _tokens[_index + 1] : Peek();
        return token.Kind == GclTokenKind.Word && Text(token) is ['-', var first, ..] &&
            (char.IsAsciiLetter(first) || first == '\\');
    }

    private GclToken Expect(char punctuation) => Is(punctuation)
        ? Next()
        : throw Error($"Expected {punctuation} instead of {Describe(Peek())}.", Peek());

    private static uint? ParseHex(ReadOnlySpan<char> text) =>
        uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : null;
}
