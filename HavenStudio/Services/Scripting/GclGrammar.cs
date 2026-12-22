using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HavenStudio.Services.Scripting;

public readonly record struct GclScopeSpan(int Start, int Length, string Scope);

/// <summary>
/// Colours one line at a time with the extension's TextMate grammar. Supports the parts that GCL needs: includes,
/// match rules with captures, and begin/end rules, which end at the end of the line because GCL strings do.
/// </summary>
public sealed class GclGrammar
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    private readonly List<Rule> _rules = [];

    private sealed record Rule(
        Regex Begin,
        Regex? End,
        string? Name,
        Dictionary<int, string> BeginCaptures,
        Dictionary<int, string> EndCaptures,
        List<Rule> Inner);

    private GclGrammar()
    {
    }

    public static GclGrammar Read(Stream stream)
    {
        using var document = JsonDocument.Parse(stream);
        var grammar = new GclGrammar();
        var repository = document.RootElement.TryGetProperty("repository", out var value) ? value : default;
        AddRules(document.RootElement, repository, grammar._rules, depth: 0);
        return grammar._rules.Count > 0 ? grammar : throw new InvalidDataException("The grammar has no rules.");
    }

    /// <summary>Scopes of a line in drawing order. A later span may lie inside an earlier one.</summary>
    public List<GclScopeSpan> Tokenize(string line)
    {
        var spans = new List<GclScopeSpan>();
        try
        {
            Tokenize(_rules, line, 0, line.Length, spans);
        }
        catch (RegexMatchTimeoutException)
        {
            // An extreme line stays uncoloured from here on.
        }
        return spans;
    }

    private static void Tokenize(List<Rule> rules, string line, int start, int end, List<GclScopeSpan> spans)
    {
        var matches = new Match?[rules.Count];
        while (start < end)
        {
            var best = -1;
            for (var index = 0; index < rules.Count; index++)
            {
                var match = matches[index];
                if (match == null || match.Success && match.Index < start)
                {
                    matches[index] = match = rules[index].Begin.Match(line, start);
                }
                if (match.Success && match.Index < end && match.Length > 0 &&
                    (best < 0 || match.Index < matches[best]!.Index))
                {
                    best = index;
                }
            }
            if (best < 0)
            {
                return;
            }

            var rule = rules[best];
            var begin = matches[best]!;
            start = begin.Index + begin.Length;
            if (rule.End == null)
            {
                AddName(rule, begin.Index, start);
                AddCaptures(begin, rule.BeginCaptures);
                continue;
            }

            var close = FindEnd(rule, line, start);
            var innerEnd = close?.Index ?? end;
            var spanEnd = close == null ? end : close.Index + close.Length;
            AddName(rule, begin.Index, spanEnd);
            AddCaptures(begin, rule.BeginCaptures);
            Tokenize(rule.Inner, line, start, innerEnd, spans);
            if (close != null)
            {
                AddCaptures(close, rule.EndCaptures);
            }
            start = spanEnd;
        }

        void AddName(Rule rule, int from, int to)
        {
            if (rule.Name != null && to > from)
            {
                spans.Add(new GclScopeSpan(from, to - from, rule.Name));
            }
        }

        void AddCaptures(Match match, Dictionary<int, string> captures)
        {
            foreach (var (number, name) in captures)
            {
                var group = match.Groups[number];
                if (group is { Success: true, Length: > 0 })
                {
                    spans.Add(new GclScopeSpan(group.Index, group.Length, name));
                }
            }
        }
    }

    /// <summary>The first end match that is not inside an inner match, such as an escaped quote.</summary>
    private static Match? FindEnd(Rule rule, string line, int start)
    {
        while (true)
        {
            var close = rule.End!.Match(line, start);
            if (!close.Success)
            {
                return null;
            }
            var skipTo = -1;
            foreach (var inner in rule.Inner)
            {
                var match = inner.Begin.Match(line, start);
                if (match is { Success: true, Length: > 0 } && match.Index <= close.Index)
                {
                    skipTo = Math.Max(skipTo, match.Index + match.Length);
                }
            }
            if (skipTo < 0)
            {
                return close;
            }
            start = skipTo;
        }
    }

    private static void AddRules(JsonElement element, JsonElement repository, List<Rule> rules, int depth)
    {
        if (depth > 16)
        {
            throw new InvalidDataException("The grammar includes itself.");
        }
        if (!element.TryGetProperty("patterns", out var patterns))
        {
            return;
        }
        foreach (var pattern in patterns.EnumerateArray())
        {
            AddRule(pattern, repository, rules, depth + 1);
        }
    }

    private static void AddRule(JsonElement pattern, JsonElement repository, List<Rule> rules, int depth)
    {
        if (pattern.TryGetProperty("include", out var include))
        {
            AddRule(repository.GetProperty(include.GetString()!.TrimStart('#')), repository, rules, depth + 1);
            return;
        }
        var name = pattern.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
        if (pattern.TryGetProperty("match", out var match))
        {
            rules.Add(new Rule(Compile(match), null, name, ReadCaptures(pattern, "captures"), [], []));
        }
        else if (pattern.TryGetProperty("begin", out var begin))
        {
            var inner = new List<Rule>();
            AddRules(pattern, repository, inner, depth);
            rules.Add(new Rule(
                Compile(begin),
                Compile(pattern.GetProperty("end")),
                name,
                ReadCaptures(pattern, "beginCaptures"),
                ReadCaptures(pattern, "endCaptures"),
                inner));
        }
        else
        {
            AddRules(pattern, repository, rules, depth);
        }
    }

    private static Dictionary<int, string> ReadCaptures(JsonElement pattern, string property)
    {
        var captures = new Dictionary<int, string>();
        if (pattern.TryGetProperty(property, out var values))
        {
            foreach (var capture in values.EnumerateObject())
            {
                if (capture.Value.TryGetProperty("name", out var name))
                {
                    captures[int.Parse(capture.Name)] = name.GetString()!;
                }
            }
        }
        return captures;
    }

    private static Regex Compile(JsonElement pattern) =>
        new(pattern.GetString()!, RegexOptions.CultureInvariant, MatchTimeout);
}
