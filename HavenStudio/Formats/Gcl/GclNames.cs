using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HavenStudio.Formats.Gcl;

/// <summary>
/// Names for the 24-bit hashes in a script. A dictionary word is printed bare because it hashes back to the stored
/// value. A label only describes a hash, so it is printed next to it: [d86000/NewPutObject].
/// </summary>
public sealed class GclNames
{
    private const int MaximumWordsPerHash = 6;

    public static readonly GclNames Empty = new([], []);

    private readonly Dictionary<uint, string> _words = [];
    private readonly Dictionary<uint, List<string>> _allWords = [];
    private readonly Dictionary<uint, string> _labels = [];
    private readonly Dictionary<string, uint> _hashesByLabel = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="words">Dictionary words, most trusted first.</param>
    /// <param name="labels">Command labels. A later label for the same hash wins.</param>
    public GclNames(IEnumerable<string> words, IEnumerable<KeyValuePair<uint, string>> labels)
    {
        foreach (var word in words)
        {
            if (!IsIdentifier(word))
            {
                continue;
            }
            var hash = Hash(word);
            // A bare keyword would be read as syntax, but -proc is a fine option name.
            if (!IsKeyword(word))
            {
                _words.TryAdd(hash, word);
            }
            if (!_allWords.TryGetValue(hash, out var all))
            {
                _allWords[hash] = all = [];
            }
            if (!all.Contains(word))
            {
                all.Add(word);
            }
        }
        foreach (var (hash, label) in labels)
        {
            _labels[hash] = label;
        }
        foreach (var (hash, label) in _labels)
        {
            _hashesByLabel[label] = hash;
        }
    }

    public int WordCount => _words.Count;
    public IReadOnlyDictionary<uint, string> Labels => _labels;
    public IEnumerable<KeyValuePair<uint, string>> Words => _words;

    /// <summary>The games' 24-bit string hash. It never returns 0, which scripts use for "nothing".</summary>
    public static uint Hash(ReadOnlySpan<char> text)
    {
        uint hash = 0;
        foreach (var character in text)
        {
            hash = (hash >> 19 | hash << 5) & 0xFFFFFF;
            hash = hash + (byte)character & 0xFFFFFF;
        }
        return hash == 0 ? 1 : hash;
    }

    public static bool IsIdentifier(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || char.IsAsciiDigit(text[0]))
        {
            return false;
        }
        foreach (var character in text)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '_')
            {
                return false;
            }
        }
        return true;
    }

    public static bool IsKeyword(string word) => word is "proc" or "main" or "gcx" or "pad";

    /// <summary>Reads lines like "0xafb954 -> NewPutObject".</summary>
    public static IEnumerable<KeyValuePair<uint, string>> ParseLabels(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var arrow = line.IndexOf("->", StringComparison.Ordinal);
            if (arrow < 0)
            {
                continue;
            }
            var code = line.AsSpan(0, arrow).Trim();
            var label = line[(arrow + 2)..].Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (label != null && code.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(code[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hash))
            {
                yield return new(hash, label);
            }
        }
    }

    public string? FindWord(uint hash) => _words.GetValueOrDefault(hash);
    public string? FindLabel(uint hash) => _labels.GetValueOrDefault(hash);
    public uint? FindLabelHash(string label) => _hashesByLabel.TryGetValue(label, out var hash) ? hash : null;
    public IReadOnlyList<string> FindAllWords(uint hash) =>
        _allWords.TryGetValue(hash, out var words) ? words.Take(MaximumWordsPerHash).ToArray() : [];

    /// <summary>Text of a hash: a dictionary word, or the hash in brackets with its label.</summary>
    public string Format(uint hash) => _words.TryGetValue(hash, out var word) ? word : FormatHash(hash);

    public string FormatHash(uint hash) => _labels.TryGetValue(hash, out var label) ? $"[{hash:x6}/{label}]" : $"[{hash:x6}]";

    /// <summary>
    /// The letter stored with a named option: the first capital of the name (goalA is A), else its first character.
    /// </summary>
    public static char OptionLetter(ReadOnlySpan<char> name)
    {
        foreach (var character in name)
        {
            if (char.IsAsciiLetterUpper(character))
            {
                return character;
            }
        }
        return name[0];
    }

    /// <summary>Text of an option. MGS3 options have no code.</summary>
    public string FormatOption(byte letter, uint? code)
    {
        var isLetter = char.IsAsciiLetter((char)letter);
        var bare = isLetter ? $"-{(char)letter}" : $"-\\x{letter:x2}";
        if (code is not { } hash)
        {
            return bare;
        }
        if (isLetter)
        {
            if (Hash([(char)letter]) == hash)
            {
                return bare;
            }
            if (_allWords.TryGetValue(hash, out var words) &&
                words.Find(word => OptionLetter(word) == (char)letter) is { } name)
            {
                return $"-{name}";
            }
        }
        return $"{bare}[{hash:x6}]";
    }
}
