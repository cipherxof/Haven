using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;
using HavenStudio.Services.Scripting;

namespace HavenStudio.Tests.TestSupport;

/// <summary>Compiled scripts from GCL text.</summary>
internal static class ScriptText
{
    /// <param name="script">GCL text without its header.</param>
    /// <param name="resources">What the script uses as $res:0 and so on.</param>
    public static Gcx Compile(string script, string resources = "") =>
        GcxFile.Read(new MemoryStream(MapFixture.Compile(script, resources)));

    public static StageScript Read(string script) => StageScript.Read(Compile(script), GclLanguageStore.Current.Names);

    /// <summary>The commands of a script that only has these statements.</summary>
    public static IReadOnlyList<ScriptCommand> Commands(string statements) => Read($"main {{\n{statements}\n}}").Commands;
}
