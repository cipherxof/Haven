using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using HavenStudio.Services.Scripting;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Compiled scripts from GCL text.</summary>
internal static class ScriptText
{
    /// <param name="script">GCL text without its header.</param>
    public static Gcx Compile(string script) => GcxFile.Read(new MemoryStream(MapFixture.Compile(script)));

    public static StageScript Read(string script) => StageScript.Read(Compile(script), GclLanguageStore.Current.Names);

    /// <summary>The commands of a script that only has these statements.</summary>
    public static IReadOnlyList<ScriptCommand> Commands(string statements) => Read($"main {{\n{statements}\n}}").Commands;
}
