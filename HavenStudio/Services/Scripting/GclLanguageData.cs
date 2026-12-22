using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using HavenStudio.Formats.Gcl;

namespace HavenStudio.Services.Scripting;

public sealed record GclSnippet(string Name, string Prefix, string Description, string Body);

/// <summary>
/// Names, colouring rules and snippets from the GCL extension for VS Code. The files keep the extension's own formats,
/// so a newer release can replace them without a new version of this editor.
/// </summary>
public sealed class GclLanguageData
{
    public const string DictionaryFileName = "dictionary.txt";
    public const string CommandsFileName = "commands.txt";
    public const string GrammarFileName = "gcl.tmLanguage.json";
    public const string SnippetsFileName = "snippets.json";
    public const string VersionFileName = "version.txt";
    private const string PinnedResourcePrefix = "HavenStudio.Assets.Gcl.";

    private GclLanguageData(
        Version version,
        IReadOnlyList<string> words,
        IReadOnlyList<KeyValuePair<uint, string>> labels,
        GclGrammar grammar,
        IReadOnlyList<GclSnippet> snippets)
    {
        Version = version;
        Words = words;
        Labels = labels;
        Grammar = grammar;
        Snippets = snippets;
    }

    public Version Version { get; }
    public IReadOnlyList<string> Words { get; }
    public IReadOnlyList<KeyValuePair<uint, string>> Labels { get; }
    public GclGrammar Grammar { get; }
    public IReadOnlyList<GclSnippet> Snippets { get; }

    /// <summary>The release that ships with the editor.</summary>
    public static GclLanguageData LoadPinned() => Load(name =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(PinnedResourcePrefix + name) ??
        throw new InvalidDataException($"The built-in {name} is missing."));

    /// <exception cref="InvalidDataException">A file is missing or cannot be used.</exception>
    public static GclLanguageData LoadFolder(string folder)
    {
        try
        {
            return Load(name => File.OpenRead(Path.Combine(folder, name)));
        }
        catch (FileNotFoundException exception)
        {
            throw new InvalidDataException($"{Path.GetFileName(exception.FileName)} is missing.", exception);
        }
    }

    private static GclLanguageData Load(Func<string, Stream> open)
    {
        try
        {
            var words = ReadLines(DictionaryFileName);
            var labels = GclNames.ParseLabels(ReadLines(CommandsFileName)).ToArray();
            if (words.Count == 0 || labels.Length == 0)
            {
                throw new InvalidDataException("The name lists are empty.");
            }
            using var grammar = open(GrammarFileName);
            using var snippets = open(SnippetsFileName);
            return new GclLanguageData(
                Version.Parse(ReadLines(VersionFileName).Single()),
                words,
                labels,
                GclGrammar.Read(grammar),
                ReadSnippets(snippets));
        }
        catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException or
            InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidDataException($"The language files cannot be read: {exception.Message}", exception);
        }

        List<string> ReadLines(string name)
        {
            using var reader = new StreamReader(open(name));
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                line = line.Trim();
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }
            return lines;
        }
    }

    private static List<GclSnippet> ReadSnippets(Stream stream)
    {
        using var document = JsonDocument.Parse(stream);
        var snippets = new List<GclSnippet>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var body = property.Value.GetProperty("body");
            snippets.Add(new GclSnippet(
                property.Name,
                property.Value.GetProperty("prefix").GetString()!,
                property.Value.TryGetProperty("description", out var description)
                    ? description.GetString()!
                    : property.Name,
                body.ValueKind == JsonValueKind.Array
                    ? string.Join('\n', body.EnumerateArray().Select(line => line.GetString()))
                    : body.GetString()!));
        }
        return snippets;
    }
}
