using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Services.Scripting;

public enum GclSeverity
{
    /// <summary>The script does not compile.</summary>
    Error,
    Warning,
    Hint
}

/// <summary>A problem in a script. Replacement is text that fixes it.</summary>
public sealed record GclDiagnostic(
    GclSeverity Severity,
    string Message,
    int Line,
    int Column,
    int Length,
    bool IsInResources = false,
    string? Replacement = null);

/// <summary>A proc or main in the text. Ids is empty for main.</summary>
public sealed record GclOutlineItem(IReadOnlyList<int> Ids, string Title, string Summary, int Offset, int EndOffset, int Line)
{
    public bool IsMain => Ids.Count == 0;
}

/// <summary>A resource line. Offset and Line are positions in the resource list.</summary>
public sealed record GclResourceLine(string Kind, string Content, int Offset, int Line);

/// <summary>What the editor knows about one version of a script: errors, outline and references.</summary>
public sealed class GclAnalysis
{
    private const int SummaryLines = 6;
    private const int SummaryLength = 120;

    private readonly Dictionary<int, GclOutlineItem> _procs = [];

    private GclAnalysis(GclSource source, GclNames names)
    {
        Source = source;
        Names = names;
        Outline = ReadOutline(source.Script);
        Resources = ReadResources(source.Resources);
        foreach (var item in Outline)
        {
            foreach (var id in item.Ids)
            {
                _procs.TryAdd(id, item);
            }
        }
    }

    public GclSource Source { get; }
    public GclNames Names { get; }
    public IReadOnlyList<GclOutlineItem> Outline { get; }
    public IReadOnlyList<GclResourceLine> Resources { get; }
    public IReadOnlyList<GclDiagnostic> Diagnostics { get; private set; } = [];
    public IReadOnlyList<GclReference> References { get; private set; } = [];
    /// <summary>The compiled file, or null when the script has errors.</summary>
    public byte[]? Compiled { get; private set; }

    public static GclAnalysis Run(GclSource source, GclNames names, CancellationToken cancellationToken = default)
    {
        var analysis = new GclAnalysis(source, names);
        try
        {
            var compilation = GclCompiler.Compile(source, cancellationToken);
            analysis.References = compilation.References;
            analysis.Compiled = compilation.Container.Build();
            analysis.Diagnostics = analysis.Check(cancellationToken);
        }
        catch (GclException exception)
        {
            analysis.Diagnostics =
            [
                new GclDiagnostic(
                    GclSeverity.Error,
                    exception.Message,
                    Math.Max(1, exception.Line),
                    Math.Max(1, exception.Column),
                    exception.Length,
                    exception.IsInResources)
            ];
        }
        return analysis;
    }

    public GclOutlineItem? FindProc(int id) => _procs.GetValueOrDefault(id);
    public IEnumerable<int> ProcIds => _procs.Keys.Order();

    /// <summary>The proc or main that contains an offset.</summary>
    public GclOutlineItem? FindOutlineItem(int offset) =>
        Outline.LastOrDefault(item => item.Offset <= offset && offset <= item.EndOffset);

    public IEnumerable<GclReference> FindUses(int procId) => References.Where(reference =>
        reference.Kind is GclReferenceKind.Call or GclReferenceKind.ProcValue && reference.Value == procId);

    public string TextOf(GclReference reference) => Source.Script.Substring(reference.Token.Offset, reference.Token.Length);

    private List<GclDiagnostic> Check(CancellationToken cancellationToken)
    {
        var diagnostics = new List<GclDiagnostic>();
        var commandCounts = Count(GclReferenceKind.Command, reference => reference.Value);
        var optionCounts = Count(GclReferenceKind.Option, reference => (reference.Letter, reference.Value));
        foreach (var reference in References)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = Source.Script.AsSpan(reference.Token.Offset, reference.Token.Length);
            switch (reference.Kind)
            {
                case GclReferenceKind.Call or GclReferenceKind.ProcValue:
                    // As a value, 0 and 0xFFFF stand for "no proc".
                    var isNone = reference.Kind == GclReferenceKind.ProcValue && reference.Value is 0 or ushort.MaxValue;
                    if (!isNone && !_procs.ContainsKey((int)reference.Value))
                    {
                        // The games' own scripts contain such references, so they do not stop a script from saving.
                        Add(GclSeverity.Warning, $"There is no proc {reference.Value} in this script.");
                    }
                    break;
                case GclReferenceKind.Resource when reference.Value >= Resources.Count:
                    Add(GclSeverity.Warning,
                        $"There is no resource {reference.Value}. The list has {Resources.Count} entries.");
                    break;
                case GclReferenceKind.Command or GclReferenceKind.Word when GclNames.IsIdentifier(text):
                    CheckName(reference, text);
                    break;
                case GclReferenceKind.Option when text.Length > 2 && GclNames.IsIdentifier(text[1..]) &&
                    IsTyped(text[1..], reference.Value) && optionCounts[(reference.Letter, reference.Value)] == 1:
                    Add(GclSeverity.Hint, $"{text} is used nowhere else in this script. Check the spelling.");
                    break;
            }

            void Add(GclSeverity severity, string message, string? replacement = null) => diagnostics.Add(new GclDiagnostic(
                severity, message, reference.Token.Line, reference.Token.Column, reference.Token.Length,
                Replacement: replacement));

            void CheckName(GclReference name, ReadOnlySpan<char> word)
            {
                var isTyped = IsTyped(word, name.Value);
                if (Names.FindLabelHash(word.ToString()) is { } labelHash && labelHash != name.Value &&
                    labelHash <= 0xFFFFFF)
                {
                    var replacement = Names.FormatHash(labelHash);
                    // Decompiled code can use a word that happens to be a label as well, so that is only a hint.
                    Add(isTyped ? GclSeverity.Warning : GclSeverity.Hint,
                        $"\"{word}\" is hash {name.Value:x6}, but the command with that label is {replacement}.",
                        replacement);
                }
                else if (name.Kind == GclReferenceKind.Command && isTyped && name.Value != GclNames.Hash("if") &&
                    name.Value != GclNames.Hash("switch") && Names.FindLabel(name.Value) == null &&
                    commandCounts[name.Value] == 1)
                {
                    Add(GclSeverity.Warning,
                        $"\"{word}\" is not a known command and is used nowhere else in this script.");
                }
            }
        }
        return diagnostics;

        // The decompiler only prints dictionary words, so any other word was typed by a person.
        bool IsTyped(ReadOnlySpan<char> word, uint hash) => !word.SequenceEqual(Names.FindWord(hash)) &&
            !Names.FindAllWords(hash).Contains(word.ToString());

        Dictionary<TKey, int> Count<TKey>(GclReferenceKind kind, Func<GclReference, TKey> key) where TKey : notnull =>
            References.Where(reference => reference.Kind == kind).CountBy(key).ToDictionary();
    }

    /// <summary>Finds the proc headers by text alone, so the outline also works while there is a syntax error.</summary>
    public static List<GclOutlineItem> ReadOutline(string script)
    {
        var headers = new List<(int[] Ids, string Title, int Offset, int Line, string Summary)>();
        var line = 0;
        var linesToSummary = 0;
        for (var offset = 0; offset < script.Length;)
        {
            line++;
            var end = script.IndexOf('\n', offset);
            end = end < 0 ? script.Length : end;
            var text = script.AsSpan(offset, end - offset).TrimEnd('\r');
            if (text.StartsWith("proc ") || text.StartsWith("main") && (text.Length == 4 || !char.IsLetterOrDigit(text[4])))
            {
                var ids = text.StartsWith("proc ") ? ReadIds(text[5..]) : [];
                var title = text.StartsWith("main") ? "main" : $"proc {string.Join(' ', ids)}";
                headers.Add((ids, title, offset, line, string.Empty));
                linesToSummary = SummaryLines;
            }
            else if (linesToSummary > 0)
            {
                linesToSummary--;
                var content = text.Trim();
                if (content.Length > 0 && content[0] is not ('}' or '#'))
                {
                    content = content.TrimEnd('\\').TrimEnd();
                    var summary = content.Length > SummaryLength ? $"{content[..SummaryLength]}…" : content.ToString();
                    headers[^1] = headers[^1] with { Summary = summary };
                    linesToSummary = 0;
                }
            }
            offset = end + 1;
        }
        return headers.Select((header, index) => new GclOutlineItem(
            header.Ids,
            header.Title,
            header.Summary,
            header.Offset,
            index + 1 < headers.Count ? headers[index + 1].Offset - 1 : script.Length,
            header.Line)).ToList();
    }

    private static int[] ReadIds(ReadOnlySpan<char> text)
    {
        var ids = new List<int>();
        foreach (var range in text.Split(' '))
        {
            var word = text[range];
            var length = word.IndexOfAny(':', '=');
            word = length < 0 ? word : word[..length];
            if (word.IsEmpty)
            {
                continue;
            }
            if (!int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                break;
            }
            ids.Add(id);
        }
        return [.. ids];
    }

    private static List<GclResourceLine> ReadResources(string resources)
    {
        var lines = new List<GclResourceLine>();
        var line = 0;
        for (var offset = 0; offset < resources.Length;)
        {
            line++;
            var end = resources.IndexOf('\n', offset);
            end = end < 0 ? resources.Length : end;
            var text = resources.AsSpan(offset, end - offset).Trim();
            if (!text.IsEmpty && text[0] != '#')
            {
                var parts = text.ToString().Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
                lines.Add(new GclResourceLine(parts.ElementAtOrDefault(1) ?? "", parts.ElementAtOrDefault(2) ?? "", offset, line));
            }
            offset = end + 1;
        }
        return lines;
    }
}
