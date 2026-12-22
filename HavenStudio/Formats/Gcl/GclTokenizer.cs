using System.Collections.Generic;

namespace HavenStudio.Formats.Gcl;

public enum GclTokenKind : byte
{
    Word,
    String,
    Annotation,
    Punctuation,
    NewLine,
    End
}

/// <summary>A token of a script. Line and Column are 1-based.</summary>
public readonly record struct GclToken(GclTokenKind Kind, int Offset, int Length, int Line, int Column);

public static class GclTokenizer
{
    /// <summary>Splits a script into tokens. Comments, blanks and continued lines produce none.</summary>
    public static List<GclToken> Tokenize(string text)
    {
        var tokens = new List<GclToken>(text.Length / 6 + 1);
        var line = 1;
        var lineStart = 0;
        var position = 0;
        while (position < text.Length)
        {
            var start = position;
            var character = text[position];
            if (character is ' ' or '\t')
            {
                position++;
                continue;
            }
            if (NewLineLength(text, position) is > 0 and var newLine)
            {
                Add(GclTokenKind.NewLine, newLine);
                line++;
                lineStart = position;
                continue;
            }
            if (character == '\\' && NewLineLength(text, position + 1) is > 0 and var continued)
            {
                position += 1 + continued;
                line++;
                lineStart = position;
                continue;
            }
            if (character == '#')
            {
                while (position < text.Length && NewLineLength(text, position) == 0)
                {
                    position++;
                }
                continue;
            }

            var quote = character == '"' ? position
                : character is 'e' or 'b' && position + 1 < text.Length && text[position + 1] == '"' ? position + 1
                : -1;
            if (quote >= 0)
            {
                var end = FindStringEnd(text, quote + 1);
                if (end < 0)
                {
                    throw new GclException("This string has no closing quote.", line, start - lineStart + 1, 1);
                }
                Add(GclTokenKind.String, end - start);
                continue;
            }
            if (character == '%' && position + 1 < text.Length && text[position + 1] == '(')
            {
                var end = text.IndexOf(')', position);
                if (end >= 0)
                {
                    Add(GclTokenKind.Annotation, end + 1 - start);
                    continue;
                }
            }
            if (character is '{' or '}' or '(' or ')')
            {
                Add(GclTokenKind.Punctuation, 1);
                continue;
            }

            var length = 0;
            while (start + length < text.Length && IsWordCharacter(text[start + length]))
            {
                length++;
            }
            if (length == 0)
            {
                throw new GclException("Unexpected character.", line, start - lineStart + 1, 1);
            }
            Add(GclTokenKind.Word, length);

            void Add(GclTokenKind kind, int size)
            {
                tokens.Add(new GclToken(kind, start, size, line, start - lineStart + 1));
                position = start + size;
            }
        }
        tokens.Add(new GclToken(GclTokenKind.End, position, 0, line, position - lineStart + 1));
        return tokens;
    }

    private static int FindStringEnd(string text, int position)
    {
        for (; position < text.Length && text[position] != '\n'; position++)
        {
            if (text[position] == '"')
            {
                return position + 1;
            }
            if (text[position] == '\\')
            {
                position++;
            }
        }
        return -1;
    }

    private static int NewLineLength(string text, int position) =>
        position < text.Length && text[position] == '\n' ? 1
        : position + 1 < text.Length && text[position] == '\r' && text[position + 1] == '\n' ? 2
        : 0;

    private static bool IsWordCharacter(char character) =>
        character is not ('{' or '}' or '(' or ')' or '"' or '\uFEFF') && !char.IsWhiteSpace(character);
}
