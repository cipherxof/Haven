using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace HavenStudio.Services.Game;

/// <summary>
/// Sorts models into categories like vehicles or plants. The built-in list names the models of the game. Other
/// models are sorted by patterns for their names.
/// </summary>
public sealed class ModelCatalog
{
    /// <summary>For models that neither the list nor a pattern knows.</summary>
    public const string Other = "Other";

    private const string ResourceName = "HavenStudio.Assets.Models.categories.txt";
    private static readonly Lazy<ModelCatalog> LazyBuiltIn = new(LoadBuiltIn);

    private readonly Dictionary<uint, string> _models = [];
    private readonly List<(string[] Parts, int Length, string Category)> _patterns = [];

    private ModelCatalog(IReadOnlyList<string> categories) => Categories = categories;

    /// <summary>The list that ships with the editor.</summary>
    public static ModelCatalog BuiltIn => LazyBuiltIn.Value;

    /// <summary>In the order of the list. <see cref="Other"/> comes last.</summary>
    public IReadOnlyList<string> Categories { get; }

    public int ModelCount => _models.Count;

    /// <param name="lines">
    /// <c>[Category]</c>, and below it names of models and patterns with <c>*</c> for any text.
    /// </param>
    /// <exception cref="InvalidDataException">A name has no category, or is listed twice.</exception>
    public static ModelCatalog Parse(IEnumerable<string> lines)
    {
        var categories = new List<string>();
        var catalog = new ModelCatalog(categories);
        foreach (var line in lines.Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#'))
        {
            if (line[0] == '[' && line[^1] == ']')
            {
                categories.Add(line[1..^1].Trim());
                continue;
            }
            if (categories.Count == 0)
            {
                throw new InvalidDataException($"{line} is not in a category.");
            }
            if (line.Contains('*'))
            {
                var parts = line.Split('*');
                catalog._patterns.Add((parts, parts.Sum(part => part.Length), categories[^1]));
            }
            else if (!catalog._models.TryAdd(Utils.String.HashFileName(line), categories[^1]))
            {
                throw new InvalidDataException($"{line} is listed twice.");
            }
        }
        // The most specific pattern counts, wherever it is in the list.
        var sorted = catalog._patterns.OrderByDescending(pattern => pattern.Length).ToArray();
        catalog._patterns.Clear();
        catalog._patterns.AddRange(sorted);
        if (!categories.Contains(Other))
        {
            categories.Add(Other);
        }
        return catalog;
    }

    /// <param name="hash">Finds a listed model also when its file is named after its hash.</param>
    public string GetCategory(uint hash, string name)
    {
        if (_models.TryGetValue(hash, out var category))
        {
            return category;
        }
        foreach (var pattern in _patterns)
        {
            if (Matches(name, pattern.Parts))
            {
                return pattern.Category;
            }
        }
        return Other;
    }

    /// <param name="parts">The texts between the stars, which have to follow each other.</param>
    private static bool Matches(string name, string[] parts)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var (first, last) = (parts[0], parts[^1]);
        if (name.Length < first.Length + last.Length ||
            !name.StartsWith(first, comparison) || !name.EndsWith(last, comparison))
        {
            return false;
        }
        var end = name.Length - last.Length;
        var position = first.Length;
        foreach (var part in parts[1..^1])
        {
            var found = name.IndexOf(part, position, end - position, comparison);
            if (found < 0)
            {
                return false;
            }
            position = found + part.Length;
        }
        return true;
    }

    private static ModelCatalog LoadBuiltIn()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName) ??
                           throw new InvalidDataException("The built-in list of models is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd().Split('\n'));
    }
}
