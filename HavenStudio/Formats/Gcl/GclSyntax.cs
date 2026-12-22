using System.Collections.Generic;

namespace HavenStudio.Formats.Gcl;

/// <summary>Spellings shared by the decompiler and the compiler.</summary>
internal static class GclSyntax
{
    public static readonly uint If = GclNames.Hash("if");
    public static readonly uint Switch = GclNames.Hash("switch");
    public static readonly uint ElseIfOption = GclNames.Hash("i");
    public static readonly uint ElseOption = GclNames.Hash("e");
    public static readonly uint CaseOption = GclNames.Hash("c");
    public static readonly uint DefaultOption = GclNames.Hash("d");

    /// <summary>Set in a call id that runs the variant of a proc for the current selection.</summary>
    public const int SelectCall = 0x8000;
    public const int OperatorTag = 0xA0;
    public const int LastOperator = 0xB6;
    private const int FirstBinary = 4;

    /// <summary>Operator texts by number. 1 to 3 take one operand, the others two.</summary>
    private static readonly string?[] Operators =
    [
        null, "-", "!", "~", "+", "-", "*", "/", "%", "<<", ">>", "==", "!=", "<", "<=", ">", ">=", "|", "&", "^",
        "||", "&&", "="
    ];

    private static readonly Dictionary<int, string> VariableTypes = new()
    {
        [1] = "s16", [2] = "u8", [3] = "u8b", [4] = "bit", [6] = "h32", [8] = "u24", [9] = "s32"
    };

    private static readonly Dictionary<int, string> Regions = new() { [0] = "var", [8] = "link", [1] = "local" };

    public static string? OperatorText(int number) => number < Operators.Length ? Operators[number] : null;
    public static bool IsUnary(int number) => number is > 0 and < FirstBinary;

    public static int UnaryOperator(string text) => text switch { "-" => 1, "!" => 2, "~" => 3, _ => 0 };

    public static int BinaryOperator(string text)
    {
        for (var number = FirstBinary; number < Operators.Length; number++)
        {
            if (Operators[number] == text)
            {
                return number;
            }
        }
        return 0;
    }

    public static string VariableType(int type) => VariableTypes.GetValueOrDefault(type, $"t{type}");
    public static string Region(int region) => Regions.GetValueOrDefault(region, $"r{region}");
    public static int? FindVariableType(string text) => Find(VariableTypes, text, 't');
    public static int? FindRegion(string text) => Find(Regions, text, 'r');

    public static string NumberType(int type) => type switch
    {
        GclLiteral.Short => "s16",
        GclLiteral.Byte => "u8",
        GclLiteral.Char => "char",
        GclLiteral.Bool => "bool",
        GclLiteral.Proc => "u16",
        GclLiteral.Int => "s32",
        _ => "sym"
    };

    /// <summary>u8b, u8c and u32 are older spellings.</summary>
    public static int? FindNumberType(string text) => text switch
    {
        "s16" => GclLiteral.Short,
        "u8" => GclLiteral.Byte,
        "char" or "u8b" => GclLiteral.Char,
        "bool" or "u8c" => GclLiteral.Bool,
        "u16" => GclLiteral.Proc,
        "s32" => GclLiteral.Int,
        "sym" or "u32" => GclLiteral.Symbol,
        _ => null
    };

    private static int? Find(Dictionary<int, string> names, string text, char prefix)
    {
        foreach (var (number, name) in names)
        {
            if (name == text)
            {
                return number;
            }
        }
        return text.Length > 1 && text[0] == prefix && int.TryParse(text[1..], out var value) && value is >= 0 and < 16
            ? value
            : null;
    }
}
