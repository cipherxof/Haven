using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace HavenStudio.Formats.Gcl;

public enum GclReferenceKind : byte
{
    Command,
    Option,
    /// <summary>A name or hash used as a value.</summary>
    Word,
    /// <summary>@procN</summary>
    Call,
    /// <summary>p:procN</summary>
    ProcValue,
    Resource,
    String
}

/// <summary>Something in the text that refers to a name, a proc or a resource. Command is the command of an option.</summary>
public readonly record struct GclReference(
    GclReferenceKind Kind,
    GclToken Token,
    uint Value,
    byte Letter = 0,
    uint Command = 0);

/// <summary>A proc header. Id is 0 for main. EndOffset is just after the closing brace.</summary>
public readonly record struct GclDefinition(int Id, GclToken Token, int EndOffset);

/// <summary>A compiled script and where its parts are in the text.</summary>
public sealed record GclCompilation(
    GclContainer Container,
    IReadOnlyList<GclReference> References,
    IReadOnlyList<GclDefinition> Definitions);

/// <summary>Compiles GCL text. See <see cref="GclDecompiler"/> for the text format.</summary>
public static class GclCompiler
{
    /// <exception cref="GclException">The text has an error. The exception holds its position.</exception>
    public static GclCompilation Compile(GclSource source, CancellationToken cancellationToken = default)
    {
        var container = new GclContainer { Font = source.Font };
        var references = new List<GclReference>();
        var definitions = new List<GclDefinition>();
        var parser = new GclParser(source.Script, container.Dialect) { References = references };
        var table = new SortedDictionary<int, (int Flags, int Slot, uint? Name, GclToken Token)>();
        byte[] gap = [];

        while (parser.SkipNewLines().Kind != GclTokenKind.End)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var token = parser.Next();
            switch (parser.Text(token))
            {
                case "gcx":
                    ReadSettings(parser, container);
                    break;
                case "pad":
                    var padding = parser.Next();
                    gap = parser.Hex(parser.Text(padding), padding);
                    break;
                case "proc":
                    var ids = ReadIds(parser, container.Dialect);
                    if (ids.Count == 0)
                    {
                        throw parser.Error("proc needs at least one number.", token);
                    }
                    var body = parser.Block(parser.Annotation());
                    foreach (var (id, flags, name, idToken) in ids)
                    {
                        if (!table.TryAdd(id, (flags, container.Slots.Count, name, idToken)))
                        {
                            throw parser.Error($"proc {id} is defined twice.", idToken);
                        }
                        definitions.Add(new GclDefinition(id, idToken, parser.LastEnd));
                    }
                    container.Slots.Add(new GclProcSlot(gap, body));
                    gap = [];
                    break;
                case "main":
                    if (container.Main != null)
                    {
                        throw parser.Error("main is defined twice.", token);
                    }
                    container.Main = parser.Block(parser.Annotation());
                    definitions.Add(new GclDefinition(0, token, parser.LastEnd));
                    break;
                default:
                    throw parser.Error($"Expected gcx, proc or main instead of {parser.Describe(token)}.", token);
            }
        }

        if (container.Main == null)
        {
            throw new GclException("The script has no main { } block.");
        }
        var expected = 1;
        foreach (var (id, entry) in table)
        {
            if (id != expected)
            {
                throw parser.Error($"proc {expected} is missing. Procs are numbered from 1 without gaps.", entry.Token);
            }
            expected++;
        }
        container.Table = table.Values.Select(entry => new GclProcEntry(entry.Flags, entry.Slot)).ToList();

        Dictionary<int, uint>? names = null;
        if (container.Dialect.CallsByHash)
        {
            names = [];
            var idsByName = new Dictionary<uint, int>();
            foreach (var (id, entry) in table)
            {
                names[id] = entry.Name!.Value;
                if (!idsByName.TryAdd(entry.Name.Value, id))
                {
                    throw parser.Error($"proc {id} has the same name as proc {idsByName[entry.Name.Value]}.", entry.Token);
                }
            }
            // The game searches this table by name.
            var ordered = table.Values.OrderBy(entry => entry.Name).ToArray();
            container.Table = ordered.Select(entry => new GclProcEntry(entry.Flags, entry.Slot)).ToList();
            container.ProcNames = ordered.Select(entry => entry.Name!.Value).ToList();
            parser.ResolveProcs(names);
        }
        ReadResources(source.Resources, container, names);
        return new GclCompilation(container, references, definitions);
    }

    /// <summary>Compiles the values of a value resource, including the end marker.</summary>
    public static byte[] CompileValues(string text, GclDialect dialect) => CompileValues(text, dialect, null);

    private static byte[] CompileValues(string text, GclDialect dialect, Dictionary<int, uint>? names)
    {
        var parser = new GclParser(text, dialect);
        var values = new List<GclNode>();
        while (parser.Peek().Kind != GclTokenKind.End)
        {
            values.Add(parser.Value());
        }
        if (names != null)
        {
            parser.ResolveProcs(names);
        }
        values.Add(GclNode.End());
        return GclBytecodeWriter.Write(values);
    }

    private static void ReadSettings(GclParser parser, GclContainer container)
    {
        while (!parser.IsEndOfStatement())
        {
            var token = parser.Next();
            var setting = parser.Text(token);
            var equals = setting.IndexOf('=');
            var value = equals < 0 ? default : setting[(equals + 1)..];
            switch (equals < 0 ? setting : setting[..equals])
            {
                case "timestamp":
                    container.Timestamp = ParseHex32(value, token);
                    break;
                case "seed":
                    container.Seed = ParseHex32(value, token);
                    break;
                case "format":
                    if (container.Slots.Count > 0 || container.Main != null)
                    {
                        throw parser.Error("format must come before the procs.", token);
                    }
                    container.Dialect = GclDialect.Find(value.ToString()) ??
                        throw parser.Error($"Unknown format \"{value}\". Use mgs4, mgs3 or pw.", token);
                    parser.Dialect = container.Dialect;
                    break;
                case "magic":
                    container.Magic = Encoding.Latin1.GetBytes(value.ToString());
                    break;
                case "extra_header":
                    container.ExtraHeader = parser.Hex(value, token);
                    break;
                case "proc_pad":
                    container.ProcPadding = parser.Hex(value, token);
                    break;
                case "trailer":
                    container.Trailer = parser.Hex(value, token);
                    break;
                case "align":
                    container.AlignsResources = value is not "0";
                    break;
                case "mgo2key":
                    // Written by the VS Code extension. The workspace takes care of encryption here.
                    break;
                default:
                    throw parser.Error($"Unknown gcx setting {parser.Describe(token)}.", token);
            }
        }

        uint ParseHex32(ReadOnlySpan<char> value, GclToken token)
        {
            if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                value = value[2..];
            }
            return uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var result)
                ? result
                : throw parser.Error("Expected a hexadecimal number of up to 8 digits.", token);
        }
    }

    /// <summary>Reads proc headers such as 3, 3:1 (flags) and, for Peace Walker, 3:1=[0c746b].</summary>
    private static List<(int Id, int Flags, uint? Name, GclToken Token)> ReadIds(GclParser parser, GclDialect dialect)
    {
        var ids = new List<(int, int, uint?, GclToken)>();
        while (parser.Peek().Kind == GclTokenKind.Word)
        {
            var token = parser.Next();
            var text = parser.Text(token);
            uint? name = null;
            if (text.IndexOf('=') is >= 0 and var equals)
            {
                if (!dialect.CallsByHash)
                {
                    throw parser.Error("Only Peace Walker procs have names.", token);
                }
                name = GclParser.ParseName(text[(equals + 1)..]) ?? throw parser.Error("This is not a valid proc name.", token);
                text = text[..equals];
            }
            else if (dialect.CallsByHash)
            {
                throw parser.Error($"Peace Walker procs need a name, such as {text}=[0c746b].", token);
            }

            var flags = 0;
            if (text.IndexOf(':') is >= 0 and var colon)
            {
                if (!int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out flags) ||
                    flags > byte.MaxValue)
                {
                    throw parser.Error("Proc flags are a number from 0 to 255.", token);
                }
                text = text[..colon];
            }
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
            {
                throw parser.Error("Procs are numbered from 1, such as proc 12 or proc 12:1 with flags.", token);
            }
            ids.Add((id, flags, name, token));
        }
        return ids;
    }

    private static void ReadResources(string text, GclContainer container, Dictionary<int, uint>? names)
    {
        var number = 0;
        foreach (var rawLine in text.AsSpan().EnumerateLines())
        {
            number++;
            var line = rawLine.Trim();
            if (line.IsEmpty || line[0] == '#')
            {
                continue;
            }
            var length = line.Length;
            var column = rawLine.IndexOf(line[0]) + 1;
            var index = NextWord(ref line);
            var kind = NextWord(ref line);
            if (kind is not ("s" or "v"))
            {
                throw Error("Expected an index, s or v, and the content.");
            }
            if (!int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                id != container.Resources.Count)
            {
                throw Error($"Expected resource {container.Resources.Count} here.");
            }
            try
            {
                var isString = kind is "s";
                container.Resources.Add(new GclResource(isString,
                    line.StartsWith("hex:") ? Convert.FromHexString(line[4..])
                    : isString ? ReadString(line.ToString())
                    : CompileValues(line.ToString(), container.Dialect, names)));
            }
            catch (Exception exception) when (exception is GclException or FormatException)
            {
                throw Error(exception.Message);
            }

            GclException Error(string message) => new(message, number, column, length) { IsInResources = true };
        }
    }

    private static byte[] ReadString(string text)
    {
        var tokens = GclTokenizer.Tokenize(text);
        return tokens is [{ Kind: GclTokenKind.String }, _]
            ? GclStrings.Parse(text.AsSpan(0, tokens[0].Length))
            : throw new GclException("Expected one string.");
    }

    private static ReadOnlySpan<char> NextWord(ref ReadOnlySpan<char> line)
    {
        var end = line.IndexOfAny(' ', '\t');
        var word = end < 0 ? line : line[..end];
        line = end < 0 ? default : line[end..].TrimStart();
        return word;
    }
}
