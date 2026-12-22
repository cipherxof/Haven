using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;
using HavenStudio.Tests.TestSupport;
using HavenStudio.Views;

namespace HavenStudio.Tests.Editors;

public sealed class GclEditorTests
{
    private const string Header = "gcx timestamp=0x49d307e4 seed=0x00001234\n";

    [Fact]
    public void Text_edits_reach_the_file_through_the_document() => Run(async (editor, session, path) =>
    {
        Assert.Equal(GclTextState.Ready, editor.State);
        Assert.Contains("chara 1", editor.Script.Text);
        Assert.False(editor.HasPendingEdits);
        Assert.StartsWith("Compiles", editor.StatusText);

        editor.Script.Replace(editor.Script.Text.IndexOf("chara 1"), 7, "chara 2");
        editor.Resources.Replace(editor.Resources.Text.IndexOf("hello"), 5, "a longer text");
        Assert.True(editor.HasPendingEdits);
        Assert.False(session.IsDirty);

        Assert.True(await editor.ApplyAsync());
        Assert.False(editor.HasPendingEdits);
        Assert.True(session.IsDirty);
        await session.SaveAsync();

        var saved = GclDecompiler.Decompile(GclContainer.Read(File.ReadAllBytes(path)), GclNames.Empty);
        Assert.Contains($"[{GclNames.Hash("chara"):x6}] 2", saved.Script);
        Assert.Contains("a longer text", saved.Resources);
    });

    [Fact]
    public void Text_with_errors_is_kept_and_not_applied() => Run(async (editor, session, _) =>
    {
        editor.Script.Insert(editor.Script.Text.IndexOf("chara 1"), "((");

        Assert.False(await editor.ApplyAsync());

        Assert.False(session.IsDirty);
        Assert.True(editor.HasPendingEdits);
        Assert.Contains("line 5", editor.ApplyError);
        Assert.True(Assert.Single(editor.Problems).IsError);
        Assert.NotEmpty(editor.References!.References);
    });

    [Fact]
    public void Changes_from_the_map_are_shown_without_moving_the_text_around() => Run(async (editor, session, _) =>
    {
        var changes = new List<(int Offset, int Length)>();
        editor.Script.Changed += (_, change) => changes.Add((change.Offset, change.RemovalLength));

        ChangeOnMap(session);
        await editor.RefreshAsync();

        Assert.Contains("chara 9", editor.Script.Text);
        Assert.Equal([(editor.Script.Text.IndexOf("chara 9") + 6, 1)], changes);
        Assert.False(editor.HasPendingEdits);
    });

    [Fact]
    public void A_conflict_waits_for_a_choice() => Run(async (editor, session, _) =>
    {
        editor.Script.Replace(editor.Script.Text.IndexOf("chara 1"), 7, "chara 2");
        ChangeOnMap(session);

        await editor.RefreshAsync();
        Assert.Equal(GclTextState.Conflict, editor.State);
        Assert.False(await editor.ApplyAsync());

        editor.KeepEdits();
        Assert.Equal(GclTextState.Ready, editor.State);
        Assert.True(await editor.ApplyAsync());
        Assert.Contains("chara 2", TextOf(session));

        editor.Script.Replace(editor.Script.Text.IndexOf("chara 2"), 7, "chara 3");
        ChangeOnMap(session);
        await editor.DiscardEditsAsync();
        Assert.Contains("chara 9", editor.Script.Text);
        Assert.False(editor.HasPendingEdits);
    });

    [Fact]
    public void Procs_and_commands_are_added_as_text() => Run(async (editor, _, _) =>
    {
        var at = editor.AddProc();
        Assert.StartsWith("\n}\n", editor.Script.Text[at.Offset..]);
        Assert.Contains("proc 3 {\n    \n}\n\nmain {", editor.Script.Text);

        var command = GclCompiler.Compile(new GclSource(Header + "main {\n    chara 7 -xa 1\n}\n", "", [])).Container;
        var code = GclBytecodeWriter.Write(command.Main!.Body[0]);
        editor.InsertCommand(code, editor.Script.Text.IndexOf("main {"));

        Assert.Contains("main {\n    chara 7 \\\n        -", editor.Script.Text);
        Assert.True(await editor.ApplyAsync());
    });

    [Fact]
    public void Uses_of_a_proc_replace_the_problem_list_until_closed() => Run((editor, _, _) =>
    {
        editor.ShowUses(editor.Script.Text.IndexOf("proc 2"));

        Assert.Equal("Uses of proc 2 (2)", editor.ResultsTitle);
        Assert.Equal(["proc 1, line 6", "main, line 13"], editor.Results.Select(item => item.Position));

        editor.CloseUses();
        Assert.False(editor.HasResults);
        return Task.CompletedTask;
    });

    [Fact]
    public void Snippet_fields_become_plain_text()
    {
        Assert.Equal(("if (condition) {\n\t\n}", 4, 9), GclTextEditor.ExpandSnippet("if (${1:condition}) {\n\t$0\n}"));
        Assert.Equal(("a  b", 2, 0), GclTextEditor.ExpandSnippet("a $0 b"));
        Assert.Equal(("cost $", 6, 0), GclTextEditor.ExpandSnippet("cost $"));
    }

    private static void ChangeOnMap(GcxDocumentSession session)
    {
        var source = GclDecompiler.Decompile(GclContainer.Read(session.ToBytes()!), GclLanguageStore.Current.Names);
        var line = source.Script.Split('\n').First(text => text.Contains("chara "));
        session.Replace(GclCompiler.Compile(source with { Script = source.Script.Replace(line, "    chara 9") }).Container.Build());
    }

    private static string TextOf(GcxDocumentSession session) =>
        GclDecompiler.Decompile(GclContainer.Read(session.ToBytes()!), GclLanguageStore.Current.Names).Script;

    private static void Run(Func<GclEditorViewModel, GcxDocumentSession, string, Task> test) => SingleThreadPump.Run(async () =>
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("scenerio.gcx");
        File.WriteAllBytes(path, GclCompiler.Compile(new GclSource(
            Header + "proc 1 {\n    chara 1\n    @proc2\n}\nproc 2 {\n}\nmain {\n    @proc1 $res:0\n    @proc2\n}\n",
            "0 s \"hello\"\n",
            [])).Container.Build());
        var session = new GcxDocumentSession();
        Assert.True(await session.LoadAsync(WorkspacePath.Physical(path)));
        using var editor = new GclEditorViewModel(session, GclLanguageStore.Current, session.Replace);
        await editor.RefreshAsync();
        await test(editor, session, path);
    });
}
