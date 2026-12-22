using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Services.Scripting;

public enum GclCompletionKind
{
    Keyword,
    Snippet,
    Proc,
    Command,
    Option,
    Variable,
    Resource,
    Name
}

/// <summary>A suggestion. FilterText is what typed text is compared with.</summary>
public sealed record GclCompletion(
    GclCompletionKind Kind,
    string Label,
    string Detail,
    string InsertText,
    string FilterText);

/// <summary>Suggestions that replace the text from Offset to the caret, best first.</summary>
public sealed record GclCompletionList(int Offset, IReadOnlyList<GclCompletion> Items);

/// <summary>Explanation of the word at a position. Code is shown as script text.</summary>
public sealed record GclHover(int Offset, int Length, string Title, string Detail, string Code = "");

/// <summary>A place to go to, in the script or in its resource list.</summary>
public readonly record struct GclLocation(int Offset, bool IsInResources);

/// <summary>Answers for the text editor: what to suggest, what a word means and where it is defined.</summary>
public static class GclLanguageService
{
    private const int MaximumResources = 400;
    private const int MaximumCommands = 400;
    private const int MaximumNames = 200;
    private const int MaximumVariables = 300;
    private const int PreviewLines = 14;
    private const int PreviewLength = 600;
    private static readonly string[] Keywords = ["if", "else", "switch", "case", "default"];

    /// <summary>The word at an offset, or null between words and in comments.</summary>
    public static (int Offset, string Text)? FindWord(string text, int offset)
    {
        if (offset < 0 || offset > text.Length)
        {
            return null;
        }
        var start = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        var end = text.IndexOf('\n', offset);
        var line = text[start..(end < 0 ? text.Length : end)];
        List<GclToken> tokens;
        try
        {
            tokens = GclTokenizer.Tokenize(line);
        }
        catch (GclException)
        {
            return null;
        }
        foreach (var token in tokens)
        {
            if (token.Kind is GclTokenKind.Word or GclTokenKind.String or GclTokenKind.Annotation &&
                start + token.Offset <= offset && offset <= start + token.Offset + token.Length)
            {
                return (start + token.Offset, line.Substring(token.Offset, token.Length));
            }
        }
        return null;
    }

    public static int? ReadProcId(ReadOnlySpan<char> word)
    {
        if (word.StartsWith("@proc"))
        {
            word = word[5..];
        }
        else if (word.StartsWith("p:"))
        {
            word = word[2..];
            word = word.StartsWith("proc") ? word[4..] : word;
        }
        else
        {
            return null;
        }
        word = word.EndsWith(":select") ? word[..^7] : word;
        return int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    public static GclLocation? FindDefinition(GclAnalysis analysis, string word)
    {
        if (ReadProcId(word) is { } id)
        {
            return analysis.FindProc(id) is { } proc ? new GclLocation(proc.Offset, false) : null;
        }
        return ReadResource(word) is { } resource && resource < analysis.Resources.Count
            ? new GclLocation(analysis.Resources[resource].Offset, true)
            : null;
    }

    public static GclHover? GetHover(GclAnalysis analysis, string text, int offset)
    {
        if (FindWord(text, offset) is not var (start, word))
        {
            return null;
        }
        var names = analysis.Names;
        if (ReadProcId(word) is { } id)
        {
            if (analysis.FindProc(id) is not { } proc)
            {
                return Hover($"proc {id}", "Not defined in this script.");
            }
            var uses = analysis.FindUses(id).Count();
            return Hover(proc.Title, Times("Used", uses), Preview(analysis, proc));
        }
        if (ReadResource(word) is { } resource)
        {
            return resource < analysis.Resources.Count
                ? Hover(
                    $"Resource {resource}",
                    analysis.Resources[resource].Kind == "s" ? "String" : "List of values",
                    Shorten(analysis.Resources[resource].Content))
                : Hover($"Resource {resource}", "Not in the resource list.");
        }
        if (word.StartsWith("%("))
        {
            return Hover("Encoding note", "Keeps a detail of the original file, so the script builds back to the same bytes.");
        }
        if (word == "$status")
        {
            return Hover(word, "Result of the last command or expression.");
        }
        if (word.StartsWith("$arg"))
        {
            return Hover(word, $"Argument {word[4..]} of this proc.");
        }
        if (word.StartsWith("$local"))
        {
            return Hover(word, "Variable of this proc.");
        }
        if (word[0] == '$' && word.IndexOf('@') is > 0 and var at)
        {
            var place = word[(at + 1)..].Split(':', 2);
            var region = place[0] switch
            {
                "var" => "Variable",
                "link" => "Saved variable",
                "local" => "Stage variable",
                _ => $"Variable in region {place[0]}"
            };
            return Hover(word, $"{region} at offset 0x{place.ElementAtOrDefault(1)}, stored as {word[1..at]}.");
        }
        if (word.Length > 1 && word[0] == '-' && !char.IsAsciiDigit(word[1]))
        {
            return OptionHover();
        }
        if (GclParser.ParseName(word) is { } hash)
        {
            return NameHover(hash);
        }
        if (long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) &&
            number is >= 0 and <= 0xFFFFFF)
        {
            return Hover(word, $"0x{number:x}");
        }
        return null;

        GclHover Hover(string title, string detail, string code = "") => new(start, word.Length, title, detail, code);

        GclHover OptionHover()
        {
            var name = word.AsSpan(1);
            var bracket = name.IndexOf('[');
            if (bracket >= 0)
            {
                return GclParser.ParseName(name[bracket..]) is { } code
                    ? Hover(word, $"Option {name[..bracket]} with name hash {code:x6}.")
                    : Hover(word, "Option");
            }
            return Hover(word, GclNames.IsIdentifier(name)
                ? $"Option {GclNames.OptionLetter(name)} with name hash {GclNames.Hash(name):x6}."
                : "Option");
        }

        GclHover NameHover(uint value)
        {
            var details = new List<string> { $"Hash {value:x6}" };
            if (names.FindLabel(value) is { } label)
            {
                details.Add($"Command {label}");
            }
            if (names.FindAllWords(value) is { Count: > 0 } words && (words.Count > 1 || words[0] != word))
            {
                details.Add($"Known as {string.Join(", ", words)}");
            }
            var uses = analysis.References.Count(reference =>
                reference.Kind is GclReferenceKind.Command or GclReferenceKind.Word && reference.Value == value);
            if (uses > 0)
            {
                details.Add(Times("Used", uses));
            }
            return Hover(word, string.Join('\n', details));
        }
    }

    /// <param name="analysis">The latest analysis without a syntax error, if there is one.</param>
    /// <param name="wasRequested">True when the user asked for suggestions instead of typing.</param>
    public static GclCompletionList? GetCompletions(
        GclAnalysis analysis,
        IReadOnlyList<GclSnippet> snippets,
        string text,
        int caret,
        bool wasRequested)
    {
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var line = text.AsSpan(lineStart, caret - lineStart);
        if (line.Contains('#') || line.Count('"') % 2 != 0)
        {
            return null;
        }
        var wordStart = line.LastIndexOfAny(" \t(){}") + 1;
        var word = line[wordStart..].ToString();
        var offset = lineStart + wordStart;

        if (word.StartsWith('@') || word.StartsWith("p:"))
        {
            var prefix = word[0] == '@' ? "@proc" : "p:proc";
            return List(analysis.ProcIds.Select(id => new GclCompletion(
                GclCompletionKind.Proc, prefix + id, analysis.FindProc(id)!.Summary, prefix + id, prefix + id)));
        }
        if (word.StartsWith("$res:"))
        {
            return List(analysis.Resources
                .Select((resource, index) => new GclCompletion(
                    GclCompletionKind.Resource, $"$res:{index}", Shorten(resource.Content), $"$res:{index}", $"$res:{index}"))
                .Where(item => item.FilterText.StartsWith(word, StringComparison.Ordinal))
                .Take(MaximumResources));
        }
        if (word.StartsWith('$'))
        {
            return List(Variables());
        }
        var isStatementStart = line[..wordStart].Trim().IsEmpty && !IsContinuation(text, lineStart);
        if (word.StartsWith('-') && !isStatementStart)
        {
            return List(Options());
        }
        if (word.Length == 0 && !wasRequested || word.Length > 0 && !char.IsAsciiLetter(word[0]) && word[0] is not ('_' or '['))
        {
            return null;
        }
        return List(isStatementStart ? Statements() : NamesInScript());

        GclCompletionList? List(IEnumerable<GclCompletion> items)
        {
            var list = items.ToArray();
            return list.Length > 0 ? new GclCompletionList(offset, list) : null;
        }

        IEnumerable<GclCompletion> Variables()
        {
            yield return Variable("$status", "Result of the last command or expression");
            for (var index = 1; index <= 8; index++)
            {
                yield return Variable($"$arg{index}", $"Argument {index} of this proc");
            }
            for (var index = 0; index <= 7; index++)
            {
                yield return Variable($"$local{index}", "Variable of this proc");
            }
            yield return Variable("$res:", "Resource");
            foreach (var name in FindVariables(text).Take(MaximumVariables))
            {
                yield return Variable(name, "Used in this script");
            }
        }

        IEnumerable<GclCompletion> Options()
        {
            var command = FindCommand(text, lineStart, wordStart);
            return analysis.References
                .Where(reference => reference.Kind == GclReferenceKind.Option)
                .GroupBy(analysis.TextOf)
                .Select(group => (
                    Name: group.Key,
                    Count: group.Count(),
                    IsOfCommand: group.Any(reference => reference.Command == command)))
                .OrderByDescending(option => option.IsOfCommand)
                .ThenByDescending(option => option.Count)
                .Select(option => new GclCompletion(
                    GclCompletionKind.Option,
                    option.Name,
                    option.IsOfCommand ? "Used with this command" : "Used with other commands",
                    option.Name,
                    option.Name));
        }

        IEnumerable<GclCompletion> Statements()
        {
            foreach (var snippet in snippets)
            {
                yield return new GclCompletion(
                    GclCompletionKind.Snippet, snippet.Prefix, snippet.Description, snippet.Body, snippet.Prefix);
            }
            foreach (var keyword in Keywords.Where(keyword => snippets.All(snippet => snippet.Prefix != keyword)))
            {
                yield return new GclCompletion(GclCompletionKind.Keyword, keyword, "Keyword", keyword, keyword);
            }
            var used = new HashSet<string>();
            foreach (var group in Used(GclReferenceKind.Command).Take(MaximumCommands))
            {
                used.Add(group.Key);
                yield return new GclCompletion(
                    GclCompletionKind.Command, group.Key, Times("Used", group.Count()), group.Key, LabelOf(group.Key));
            }
            foreach (var (hash, label) in analysis.Names.Labels.Where(item => item.Key <= 0xFFFFFF).OrderBy(item => item.Value))
            {
                var name = analysis.Names.FormatHash(hash);
                if (!used.Contains(name))
                {
                    yield return new GclCompletion(GclCompletionKind.Command, label, name, name, label);
                }
            }
        }

        IEnumerable<GclCompletion> NamesInScript()
        {
            foreach (var group in Used(GclReferenceKind.Word).Take(MaximumCommands))
            {
                yield return new GclCompletion(
                    GclCompletionKind.Name, group.Key, Times("Used", group.Count()), group.Key, LabelOf(group.Key));
            }
            if (word.Length < 3)
            {
                yield break;
            }
            foreach (var name in analysis.Names.Words
                .Select(item => item.Value)
                .Where(name => name.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(MaximumNames))
            {
                yield return new GclCompletion(GclCompletionKind.Name, name, "Known name", name, name);
            }
        }

        IEnumerable<IGrouping<string, GclReference>> Used(GclReferenceKind kind) => analysis.References
            .Where(reference => reference.Kind == kind)
            .GroupBy(analysis.TextOf)
            .OrderByDescending(group => group.Count());

        static GclCompletion Variable(string name, string detail) =>
            new(GclCompletionKind.Variable, name, detail, name, name);

        // [d86000/NewPutObject] is found by typing its label.
        static string LabelOf(string name) => name.IndexOf('/') is >= 0 and var slash ? name[(slash + 1)..].TrimEnd(']') : name;
    }

    /// <summary>The command of the statement at a position, following lines that end with a backslash.</summary>
    private static uint? FindCommand(string text, int lineStart, int wordStart)
    {
        var statement = text.AsSpan(lineStart, wordStart);
        while (IsContinuation(text, lineStart))
        {
            var previous = lineStart < 2 ? 0 : text.LastIndexOf('\n', lineStart - 2) + 1;
            statement = text.AsSpan(previous, lineStart - previous);
            lineStart = previous;
        }
        statement = statement.Trim();
        if (statement.StartsWith("%(") && statement.IndexOf(')') is > 0 and var close)
        {
            statement = statement[(close + 1)..];
        }
        var end = statement.IndexOfAny(" \t\\");
        return GclParser.ParseName(end < 0 ? statement : statement[..end]);
    }

    private static bool IsContinuation(string text, int lineStart) =>
        lineStart > 0 && text.AsSpan(0, lineStart).TrimEnd("\r\n").EndsWith("\\") && text[lineStart - 1] == '\n';

    private static IEnumerable<string> FindVariables(string text)
    {
        var seen = new HashSet<string>();
        for (var at = text.IndexOf('@'); at >= 0; at = text.IndexOf('@', at + 1))
        {
            var start = at;
            while (start > 0 && (char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] is '.'))
            {
                start--;
            }
            if (start == at || start == 0 || text[start - 1] != '$')
            {
                continue;
            }
            var end = at + 1;
            while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '.' or ':'))
            {
                end++;
            }
            var name = text[(start - 1)..end];
            if (seen.Add(name))
            {
                yield return name;
            }
        }
    }

    private static int? ReadResource(string word) => word.StartsWith("$res:", StringComparison.Ordinal) &&
        int.TryParse(word.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : null;

    private static string Preview(GclAnalysis analysis, GclOutlineItem item)
    {
        var lines = analysis.Source.Script[item.Offset..item.EndOffset].TrimEnd().Split('\n', PreviewLines + 1);
        return string.Join('\n', lines.Take(PreviewLines)) + (lines.Length > PreviewLines ? "\n    …" : "");
    }

    private static string Shorten(string text) => text.Length > PreviewLength ? text[..PreviewLength] + " …" : text;

    private static string Times(string verb, int count) => $"{verb} {count} time{(count == 1 ? "" : "s")}";
}
