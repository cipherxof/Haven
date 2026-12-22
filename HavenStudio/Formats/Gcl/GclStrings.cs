using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace HavenStudio.Formats.Gcl;

/// <summary>
/// String literals: "utf-8" and e"euc-jp" add the terminating zero themselves, b"bytes" holds the exact bytes.
/// </summary>
public static class GclStrings
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding EucJp = CreateEucJp();

    public static string Format(ReadOnlySpan<byte> data)
    {
        if (data.Length > 0 && data[^1] == 0 && !data[..^1].Contains((byte)0))
        {
            var text = data[..^1];
            if (TryDecode(Utf8, text) is { } utf8)
            {
                return $"\"{Escape(utf8)}\"";
            }
            if (TryDecode(EucJp, text) is { } eucJp)
            {
                return $"e\"{Escape(eucJp)}\"";
            }
        }

        var result = new StringBuilder("b\"");
        foreach (var value in data)
        {
            if (value is >= 32 and < 127 and not (byte)'"' and not (byte)'\\')
            {
                result.Append((char)value);
            }
            else
            {
                result.Append("\\x").Append(value.ToString("x2", CultureInfo.InvariantCulture));
            }
        }
        return result.Append('"').ToString();
    }

    /// <summary>Reads a literal including its prefix and quotes.</summary>
    /// <exception cref="FormatException">The literal has an unknown escape or an unsupported character.</exception>
    public static byte[] Parse(ReadOnlySpan<char> literal)
    {
        var encoding = literal[0] switch
        {
            'b' => null,
            'e' => EucJp,
            _ => (Encoding?)Utf8
        };
        var content = literal[(literal.IndexOf('"') + 1)..^1];
        var output = new MemoryStream(content.Length + 1);
        while (!content.IsEmpty)
        {
            var escape = content.IndexOf('\\');
            WriteText(output, encoding, escape < 0 ? content : content[..escape]);
            if (escape < 0)
            {
                break;
            }
            content = content[(escape + 1)..];
            if (content[0] == 'x')
            {
                if (content.Length < 3 || !byte.TryParse(content[1..3], NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out var value))
                {
                    throw new FormatException("\\x needs two hex digits.");
                }
                output.WriteByte(value);
                content = content[3..];
                continue;
            }
            output.WriteByte(content[0] switch
            {
                'n' => (byte)'\n',
                't' => (byte)'\t',
                'r' => (byte)'\r',
                '\\' => (byte)'\\',
                '"' => (byte)'"',
                _ => throw new FormatException($"Unknown escape \\{content[0]}.")
            });
            content = content[1..];
        }
        if (encoding != null)
        {
            output.WriteByte(0);
        }
        return output.ToArray();
    }

    private static void WriteText(MemoryStream output, Encoding? encoding, ReadOnlySpan<char> text)
    {
        if (encoding == null)
        {
            foreach (var character in text)
            {
                output.WriteByte(character <= 0xFF
                    ? (byte)character
                    : throw new FormatException("b\"\" strings hold bytes. Use \\x escapes for other characters."));
            }
            return;
        }
        try
        {
            output.Write(encoding.GetBytes(text.ToString()));
        }
        catch (EncoderFallbackException exception)
        {
            throw new FormatException(
                $"The character '{exception.CharUnknown}' does not exist in {(encoding == EucJp ? "EUC-JP" : "UTF-8")}.");
        }
    }

    /// <summary>Text of the bytes, or null when they would not encode back to the same bytes.</summary>
    private static string? TryDecode(Encoding encoding, ReadOnlySpan<byte> data)
    {
        try
        {
            var text = encoding.GetString(data);
            foreach (var character in text)
            {
                if (character < ' ' && character is not ('\n' or '\t' or '\r'))
                {
                    return null;
                }
            }
            return encoding.GetBytes(text).AsSpan().SequenceEqual(data) ? text : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string Escape(string text) => text
        .Replace("\\", "\\\\")
        .Replace("\"", "\\\"")
        .Replace("\n", "\\n")
        .Replace("\t", "\\t")
        .Replace("\r", "\\r");

    private static Encoding CreateEucJp()
    {
        const int eucJpWithSupplement = 20932;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(
            eucJpWithSupplement,
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
    }
}
