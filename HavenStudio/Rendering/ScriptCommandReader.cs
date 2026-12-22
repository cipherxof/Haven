using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HavenStudio.Rendering;

/// <summary>
/// Reads commands and their numbers from the text of a decompiled script. A name can be there as text, as a hash in
/// brackets, or as its first letter with the hash, whatever the lists of names know.
/// </summary>
public sealed class ScriptCommandReader
{
    private readonly Dictionary<uint, List<string>> _options;

    private ScriptCommandReader(Dictionary<uint, List<string>> options)
    {
        _options = options;
    }

    /// <summary>Finds the commands with a name, in the order of the scripts.</summary>
    /// <param name="names">Every name that fits. All commands fit if there is none.</param>
    public static IEnumerable<ScriptCommandReader> Find(IEnumerable<string> scripts, params uint[] names)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        foreach (var words in scripts.Where(script => !string.IsNullOrWhiteSpace(script)).SelectMany(ReadCommands))
        {
            var first = words.FindIndex(IsOption);
            var count = first < 0 ? words.Count : first;
            if (names.Length == 0 || words.Take(count).Any(word => names.Contains(GetHash(word))))
            {
                yield return new ScriptCommandReader(ReadOptions(words.Skip(count)));
            }
        }
    }

    public bool Has(uint option) => _options.ContainsKey(option);

    /// <returns>The numbers of an option, or null if it does not have that many.</returns>
    public float[]? Read(uint option, int count)
    {
        if (!_options.TryGetValue(option, out var words))
        {
            return null;
        }
        var values = words
            .Select(word => float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : (float?)null)
            .OfType<float>()
            .ToArray();
        return values.Length >= count ? values : null;
    }

    /// <summary>What an option has, as it is in the text. <see cref="GetHash"/> makes a name comparable.</summary>
    public IReadOnlyList<string> ReadWords(uint option) => _options.TryGetValue(option, out var words) ? words : [];

    public float ReadNumber(uint option, float otherwise) => Read(option, 1) is { } values ? values[0] : otherwise;

    /// <summary>A command goes on in the next line if its line ends with a backslash.</summary>
    private static IEnumerable<List<string>> ReadCommands(string script)
    {
        var words = new List<string>();
        foreach (var line in script.Split('\n'))
        {
            var text = line.Trim();
            var goesOn = text.EndsWith('\\');
            words.AddRange(text.TrimEnd('\\').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (goesOn)
            {
                continue;
            }
            if (words.Count > 0)
            {
                yield return words;
            }
            words = [];
        }
        if (words.Count > 0)
        {
            yield return words;
        }
    }

    private static Dictionary<uint, List<string>> ReadOptions(IEnumerable<string> words)
    {
        var options = new Dictionary<uint, List<string>>();
        List<string>? values = null;
        foreach (var word in words)
        {
            if (IsOption(word))
            {
                values = [];
                options.TryAdd(GetHash(word[1..]), values);
            }
            else
            {
                values?.Add(word);
            }
        }
        return options;
    }

    private static bool IsOption(string word) => word.Length > 1 && word[0] == '-' && (char.IsLetter(word[1]) || word[1] is '_' or '[');

    public static uint GetHash(string word)
    {
        var open = word.IndexOf('[');
        return open >= 0 && word.EndsWith(']') &&
               uint.TryParse(word.AsSpan(open + 1, word.Length - open - 2), NumberStyles.AllowHexSpecifier, null, out var hash)
            ? hash
            : Utils.String.HashString(word);
    }
}
