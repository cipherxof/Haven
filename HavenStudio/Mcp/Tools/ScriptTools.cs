using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using AvaloniaEdit.Document;
using HavenStudio.Editors;
using HavenStudio.Services.Scripting;
using ModelContextProtocol.Server;

namespace HavenStudio.Mcp.Tools;

public sealed class ScriptTools(MapSession session)
{
    private const int MostLines = 1000;

    [McpServerTool(Name = "list_procs", Title = "List the procs of the script", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the parts of the stage's script with their lines. The script is shown as GCL, the language that the game's scripts are written in.")]
    public async Task<ProcList> ListProcs(
        [Description("Only procs whose title or first line contains this.")] string? text = null,
        [Description("The most procs to return, up to 500.")] int limit = 100)
    {
        var editor = await OpenScriptAsync();
        var procs = Arguments.Take(GclAnalysis.ReadOutline(editor.Script.Text)
            .Where(proc => Arguments.Matches(text, proc.Title, proc.Summary))
            .Select(proc => new ProcInfo(
                proc.Title, proc.Line, editor.Script.GetLineByOffset(proc.EndOffset).LineNumber, proc.Summary)), limit);
        return new ProcList(procs.Total, procs.Items);
    }

    [McpServerTool(Name = "read_script", Title = "Read the script", ReadOnly = true, OpenWorld = false)]
    [Description("Returns lines of the stage's script. It includes edits that are not saved yet.")]
    public async Task<ScriptText> ReadScript(
        [Description("The first line, counted from 1.")] int line = 1,
        [Description("How many lines, up to 1000.")] int count = 200,
        [Description("Reads the resources of the script instead: its strings and other data.")] bool resources = false)
    {
        var document = GetDocument(await OpenScriptAsync(), resources);
        if (line < 1 || line > document.LineCount)
        {
            throw new ToolException($"There is no line {line}. The text has {document.LineCount} lines.");
        }
        var last = Math.Min(document.LineCount, line + Math.Clamp(count, 1, MostLines) - 1);
        var start = document.GetLineByNumber(line).Offset;
        return new ScriptText(line, last, document.LineCount, document.GetText(start, document.GetLineByNumber(last).EndOffset - start));
    }

    [McpServerTool(Name = "search_script", Title = "Search the script", ReadOnly = true, OpenWorld = false)]
    [Description("Finds lines of the stage's script that contain a text. Upper and lower case are the same.")]
    public async Task<MatchList> SearchScript(
        string text,
        [Description("The most lines to return, up to 500.")] int limit = 50,
        [Description("Searches the resources of the script instead.")] bool resources = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ToolException("The text to search for is empty.");
        }
        var document = GetDocument(await OpenScriptAsync(), resources);
        var outline = resources ? [] : GclAnalysis.ReadOutline(document.Text);
        var matches = Arguments.Take(document.Lines
            .Select(line => (Line: line, Text: document.GetText(line)))
            .Where(line => line.Text.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(line => new ScriptMatch(
                line.Line.LineNumber,
                outline.LastOrDefault(proc => proc.Offset <= line.Line.Offset)?.Title,
                line.Text.Trim())), limit);
        return new MatchList(matches.Total, matches.Items);
    }

    [McpServerTool(Name = "edit_script", Title = "Edit the script", Destructive = true, OpenWorld = false)]
    [Description("Replaces a piece of the script's text and compiles it. If it has errors nothing is changed, and they are returned. Use this for what the other tools cannot do. It clears the undo history and gives all objects new ids.")]
    public async Task<ScriptEdit> EditScript(
        [Description("The text to replace, exactly as read_script returns it. It has to occur exactly once, so include enough around it.")] string old_text,
        [Description("The text to put there.")] string new_text,
        [Description("Edits the resources of the script instead.")] bool resources = false)
    {
        var stage = await session.BeginEditAsync();
        var editor = await OpenScriptAsync();
        if (editor.State != GclTextState.Ready)
        {
            throw new ToolException($"This script can be read but not edited as text. {editor.StateText}");
        }
        var document = GetDocument(editor, resources);
        var text = document.Text;
        if (!text.Contains('\r'))
        {
            old_text = old_text.Replace("\r\n", "\n");
            new_text = new_text.Replace("\r\n", "\n");
        }
        var offset = old_text.Length == 0 ? -1 : text.IndexOf(old_text, StringComparison.Ordinal);
        if (offset < 0)
        {
            throw new ToolException("old_text is not in the script. Read the lines again, spaces and line breaks count.");
        }
        if (text.IndexOf(old_text, offset + 1, StringComparison.Ordinal) >= 0)
        {
            throw new ToolException("old_text occurs more than once. Include more of the lines around it.");
        }

        stage.Map.DismissNotice();
        document.Replace(offset, old_text.Length, new_text);
        if (!await editor.ApplyAsync())
        {
            var errors = editor.Problems.Where(problem => problem.IsError).Take(10)
                .Select(problem => $"{problem.Position}: {problem.Message}")
                .ToArray();
            var error = errors.Length > 0 ? string.Join("\n", errors) : editor.ApplyError;
            await editor.DiscardEditsAsync();
            throw new ToolException($"Nothing was changed, because the script would not compile:\n{error}");
        }
        await stage.WaitUntilLoadedAsync();
        var line = document.GetLineByOffset(Math.Min(offset, document.TextLength)).LineNumber;
        return new ScriptEdit(
            line,
            document.LineCount,
            stage.Script.Placements.Count,
            editor.Problems.Take(20).Select(problem => $"{problem.Position}: {problem.Message}").ToArray(),
            stage.Notice);
    }

    /// <summary>The text of the script with everything that was changed on the map.</summary>
    private async Task<GclEditorViewModel> OpenScriptAsync()
    {
        var script = session.Stage.Script;
        if (!script.HasDocument)
        {
            throw new ToolException("This stage has no script.");
        }
        await script.Text.RefreshAsync();
        return script.Text.State == GclTextState.Unreadable
            ? throw new ToolException(script.Text.StateText)
            : script.Text;
    }

    private static TextDocument GetDocument(GclEditorViewModel editor, bool resources) =>
        resources ? editor.Resources : editor.Script;
}

public sealed record ProcInfo(string Title, int FirstLine, int LastLine, string Summary);

public sealed record ProcList(int Total, IReadOnlyList<ProcInfo> Procs);

public sealed record ScriptText(int FirstLine, int LastLine, int TotalLines, string Text);

public sealed record ScriptMatch(int Line, string? Proc, string Text);

public sealed record MatchList(int Total, IReadOnlyList<ScriptMatch> Matches);

/// <param name="Line">Where the new text starts.</param>
/// <param name="Objects">How many objects the script places now.</param>
/// <param name="Hints">What looks wrong but compiles.</param>
public sealed record ScriptEdit(int Line, int TotalLines, int Objects, IReadOnlyList<string> Hints, string? Notice);
