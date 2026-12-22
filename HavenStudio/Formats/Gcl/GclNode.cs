using System.Collections.Generic;

namespace HavenStudio.Formats.Gcl;

public enum GclKind : byte
{
    End,
    Small,
    Literal,
    String,
    Array,
    Variable,
    Argument,
    Local,
    Operator,
    Expression,
    Option,
    Command,
    Call,
    Block
}

/// <summary>What the number in a proc reference means.</summary>
public enum GclProcMark : byte
{
    /// <summary>A proc number, which is how every game but Peace Walker calls procs.</summary>
    Number,
    /// <summary>A Peace Walker proc name hash.</summary>
    Hash,
    /// <summary>A Peace Walker proc number that the compiler still has to turn into a name hash.</summary>
    Unresolved
}

public static class GclLiteral
{
    public const int Short = 1;
    public const int Byte = 2;
    public const int Char = 3;
    public const int Bool = 4;
    public const int Vector = 5;
    public const int Name = 6;
    public const int Proc = 8;
    public const int Int = 9;
    public const int Symbol = 10;
    public const int Resource = 14;

    /// <summary>Payload bytes of a literal type, or 0 for a type the bytecode does not have.</summary>
    public static int Size(int type) => type switch
    {
        Short or Proc or Resource => 2,
        Byte or Char or Bool => 1,
        Vector => 12,
        Name => 3,
        Int or Symbol => 4,
        _ => 0
    };
}

/// <summary>
/// One value or statement of compiled GCL. SizeWidth, Shortfall, ArgumentsWide and ArgumentShortfall record quirks of
/// the original compiler, so a script that was not edited builds back to the same bytes.
/// </summary>
public sealed class GclNode
{
    private int _length = -1;

    public required GclKind Kind { get; init; }
    /// <summary>Number, name hash, variable code, proc reference, operator byte or literal value.</summary>
    public long Value { get; set; }
    /// <summary>Literal type, or the element number of an array value.</summary>
    public int Type { get; init; }
    /// <summary>String bytes, vector bytes or the raw form of an argument.</summary>
    public byte[] Data { get; init; } = [];
    public byte Letter { get; init; }
    /// <summary>False for MGS3 options, which have a letter but no name hash.</summary>
    public bool HasCode { get; init; } = true;
    public GclProcMark Mark { get; set; }
    public List<GclNode> Arguments { get; init; } = Empty;
    public List<GclNode> Body { get; init; } = Empty;
    public int SizeWidth { get; init; }
    public int Shortfall { get; init; }
    public bool ArgumentsWide { get; init; }
    public int ArgumentShortfall { get; init; }
    /// <summary>Where a command starts in the bytes that it was read from. Only commands know it.</summary>
    public int Offset { get; init; }

    private static readonly List<GclNode> Empty = [];

    public bool IsEnd => Kind == GclKind.End;

    public static GclNode End() => new() { Kind = GclKind.End };
    public static GclNode Small(long value) => new() { Kind = GclKind.Small, Value = value };
    public static GclNode Operator(int code) => new() { Kind = GclKind.Operator, Value = code };
    public static GclNode Literal(int type, long value, GclProcMark mark = GclProcMark.Number) =>
        new() { Kind = GclKind.Literal, Type = type, Value = value, Mark = mark };

    /// <summary>A container with other contents.</summary>
    public GclNode With(List<GclNode> arguments, List<GclNode> body) => new()
    {
        Kind = Kind,
        Value = Value,
        Type = Type,
        Data = Data,
        Letter = Letter,
        HasCode = HasCode,
        Mark = Mark,
        Arguments = arguments,
        Body = body,
        SizeWidth = SizeWidth,
        Shortfall = Shortfall,
        ArgumentsWide = ArgumentsWide,
        ArgumentShortfall = ArgumentShortfall
    };

    /// <summary>The shortest form the original compiler uses for a number.</summary>
    public static GclNode Number(long value) => value switch
    {
        >= -1 and <= 62 => Small(value),
        >= 0 and <= 255 => Literal(GclLiteral.Byte, value),
        >= short.MinValue and <= short.MaxValue => Literal(GclLiteral.Short, value),
        >= int.MinValue and <= int.MaxValue => Literal(GclLiteral.Int, value),
        _ => Literal(GclLiteral.Symbol, value & 0xFFFFFFFF)
    };

    /// <summary>Encoded length in bytes. Cached, because nodes do not change size once built.</summary>
    public int Length => _length >= 0 ? _length : _length = Measure();

    /// <summary>Bytes inside a container, without its tag and size field.</summary>
    public int BodyLength => Kind switch
    {
        GclKind.Expression or GclKind.Block => Sum(Body),
        GclKind.Option => (HasCode ? 4 : 1) + Sum(Body),
        GclKind.Call => (Mark == GclProcMark.Number ? 2 : 3) + Sum(Body),
        GclKind.Command => 3 + (ArgumentsWide || ArgumentsLength - ArgumentShortfall > 0x7F ? 2 : 1) +
            ArgumentsLength + Sum(Body),
        _ => throw new GclException($"{Kind} is not a container.")
    };

    public int ArgumentsLength => Sum(Arguments);

    /// <summary>A short argument list that still declares its size in two bytes.</summary>
    public bool HasWideArgumentQuirk => ArgumentsWide && ArgumentsLength - ArgumentShortfall <= 0x7F;

    /// <summary>Bytes the size field needs after the tag.</summary>
    public static int SizeFieldWidth(int size) => size switch
    {
        <= 12 => 0,
        < 0x100 => 1,
        < 0x10000 => 2,
        _ => 3
    };

    private int Measure()
    {
        switch (Kind)
        {
            case GclKind.End or GclKind.Small or GclKind.Local or GclKind.Operator:
                return 1;
            case GclKind.String:
                return 2 + Data.Length;
            case GclKind.Array:
                return 5;
            case GclKind.Literal:
                return 1 + (Type == GclLiteral.Proc && Mark != GclProcMark.Number ? 3 : GclLiteral.Size(Type));
            case GclKind.Variable:
                return 4 + Sum(Body);
            case GclKind.Argument:
                return Data.Length;
            default:
                var body = BodyLength;
                return 1 + int.Max(SizeWidth, SizeFieldWidth(body - Shortfall)) + body;
        }
    }

    private static int Sum(List<GclNode> nodes)
    {
        var total = 0;
        foreach (var node in nodes)
        {
            total += node.Length;
        }
        return total;
    }
}
