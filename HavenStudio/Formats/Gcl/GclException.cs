using System;

namespace HavenStudio.Formats.Gcl;

/// <summary>A script that cannot be read or compiled. Line is 1-based, or 0 when the position is unknown.</summary>
public sealed class GclException : Exception
{
    public GclException(string message) : base(message)
    {
    }

    public GclException(string message, int line, int column, int length) : base(message)
    {
        Line = line;
        Column = column;
        Length = Math.Max(1, length);
    }

    public int Line { get; }
    public int Column { get; }
    public int Length { get; } = 1;

    /// <summary>True when the position refers to the resource list instead of the script.</summary>
    public bool IsInResources { get; init; }
}
