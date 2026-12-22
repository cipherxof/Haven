using HavenStudio.Formats.Gcx;

namespace HavenStudio;

/// <summary>A script of a GCX file by the name the editors show: main, or proc with its number.</summary>
public sealed record GcxScriptNode(string Name, GcxScript Script);
