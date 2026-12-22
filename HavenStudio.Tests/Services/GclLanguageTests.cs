using System.IO.Compression;
using System.Text;
using HavenStudio.Formats.Gcl;
using HavenStudio.Services.Scripting;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Services;

public sealed class GclLanguageTests
{
    private static readonly GclLanguageData Pinned = GclLanguageData.LoadPinned();
    private static readonly GclNames Names = new(Pinned.Words, Pinned.Labels);

    [Fact]
    public void The_built_in_language_data_is_complete()
    {
        Assert.Equal(new Version(0, 1, 9), Pinned.Version);
        Assert.True(Names.WordCount > 40_000);
        Assert.True(Names.Labels.Count > 300);
        Assert.Contains(Pinned.Snippets, snippet => snippet.Prefix == "switch");
    }

    [Fact]
    public void The_grammar_colours_the_parts_of_a_line()
    {
        const string line = "    chara $res:5 -model foo \"a\\\"b\" 12:u8 # note \"";
        var spans = Pinned.Grammar.Tokenize(line);

        Assert.Equal("entity.name.function.command.gcl", ScopeOf("chara"));
        Assert.Equal("variable.other.constant.resource.gcl", ScopeOf("$res:5"));
        Assert.Equal("variable.parameter.option.gcl", ScopeOf("-model"));
        Assert.Equal("string.quoted.double.gcl", ScopeOf("\"a\\\"b\""));
        Assert.Equal("constant.character.escape.gcl", ScopeOf("\\\""));
        Assert.Equal("constant.numeric.gcl", ScopeOf("12"));
        Assert.Equal("comment.line.number-sign.gcl", ScopeOf("# note \""));

        string ScopeOf(string text) => Assert.Single(spans, span => line.Substring(span.Start, span.Length) == text).Scope;
    }

    [Fact]
    public void Undefined_procs_and_resources_are_reported()
    {
        var analysis = Analyze("proc 1 {\n    @proc2 1\n    chara p:proc9 p:proc65535 $res:3\n}\nmain {\n    @proc1\n}\n", "0 s \"a\"\n");

        Assert.Equal(
            [(2, GclSeverity.Warning), (3, GclSeverity.Warning), (3, GclSeverity.Warning)],
            analysis.Diagnostics.Select(diagnostic => (diagnostic.Line, diagnostic.Severity)));
        Assert.NotNull(analysis.Compiled);
    }

    [Fact]
    public void A_label_typed_as_a_name_offers_its_hash()
    {
        var label = Names.Labels.First(item => item.Key <= 0xFFFFFF && Names.FindWord(GclNames.Hash(item.Value)) == null);
        var analysis = Analyze($"main {{\n    {label.Value} 1\n}}\n");

        var diagnostic = Assert.Single(analysis.Diagnostics);
        Assert.Equal(GclSeverity.Warning, diagnostic.Severity);
        Assert.Equal($"[{label.Key:x6}/{label.Value}]", diagnostic.Replacement);
        Assert.NotNull(analysis.Compiled);
    }

    [Fact]
    public void Misspelled_commands_and_options_are_reported_once()
    {
        var analysis = Analyze("main {\n    qqzzyx 1 -wwvvxq 2\n    aabbqqz 1\n    aabbqqz 2\n}\n");

        Assert.Equal([GclSeverity.Warning, GclSeverity.Hint], analysis.Diagnostics.Select(diagnostic => diagnostic.Severity));
    }

    [Fact]
    public void The_outline_survives_a_syntax_error()
    {
        var analysis = Analyze("proc 1 3:16 {\n    # note\n    chara 1 \\\n        -x\n}\nproc 2 {\n    ((\n}\nmain {\n}\n");

        Assert.Equal(["proc 1 3", "proc 2", "main"], analysis.Outline.Select(item => item.Title));
        Assert.Equal("chara 1", analysis.Outline[0].Summary);
        Assert.Same(analysis.Outline[0], analysis.FindProc(3));
        Assert.Equal(7, Assert.Single(analysis.Diagnostics).Line);
    }

    [Fact]
    public void Hovering_explains_a_word()
    {
        const string script = "proc 1 {\n    chara 1\n}\nmain {\n    @proc1 $res:0 $arg2 $s16@link:1a -goalA\n}\n";
        var analysis = Analyze(script.Replace(" -goalA", ""), "0 s \"hello\"\n");

        Assert.Contains("chara 1", HoverAt("@proc1")!.Code);
        Assert.Equal("Used 1 time", HoverAt("@proc1")!.Detail);
        Assert.Equal("\"hello\"", HoverAt("$res:0")!.Code);
        Assert.Contains("Argument 2", HoverAt("$arg2")!.Detail);
        Assert.Contains("Saved variable at offset 0x1a", HoverAt("$s16@link:1a")!.Detail);
        Assert.Contains("Option A", HoverAt("-goalA")!.Detail);
        Assert.Contains($"{GclNames.Hash("chara"):x6}", HoverAt("chara")!.Detail);
        Assert.Null(GclLanguageService.GetHover(analysis, script, script.IndexOf('{')));

        GclHover? HoverAt(string word) => GclLanguageService.GetHover(analysis, script, script.IndexOf(word) + 1);
    }

    [Fact]
    public void Definitions_are_found_for_procs_and_resources()
    {
        const string script = "proc 1 {}\nproc 2 {}\nmain {\n    @proc2 $res:1\n}\n";
        const string resources = "# list\n0 s \"a\"\n1 s \"b\"\n";
        var analysis = Analyze(script, resources);

        Assert.Equal(new GclLocation(script.IndexOf("proc 2"), false), GclLanguageService.FindDefinition(analysis, "@proc2"));
        Assert.Equal(new GclLocation(resources.IndexOf("1 s"), true), GclLanguageService.FindDefinition(analysis, "$res:1"));
        Assert.Null(GclLanguageService.FindDefinition(analysis, "@proc7"));
    }

    [Fact]
    public void Suggestions_depend_on_the_position()
    {
        const string script = "proc 1 {}\nproc 2 {}\nmain {\n    chara 1 \\\n        -xa 2\n    foo -yb 1\n    foo -yb 1\n    ($s16@var:8 = 1)\n}\n";
        var analysis = Analyze(script);

        Assert.Equal(["@proc1", "@proc2"], Labels("    @pr"));
        Assert.Equal("-xa", Labels("    chara 5 \\\n        -").First());
        Assert.Equal("-yb", Labels("    foo -").First());
        Assert.Contains("$s16@var:8", Labels("    foo $s"));
        Assert.Contains("switch", Labels("    sw"));
        Assert.Contains("foo", Labels("    f"));
        Assert.Null(Complete("    foo # @pr"));
        Assert.Null(Complete("    foo \"@pr"));
        Assert.Null(Complete("    foo 12"));

        IEnumerable<string> Labels(string line) => Complete(line)!.Items.Select(item => item.Label);

        GclCompletionList? Complete(string line)
        {
            var at = script.IndexOf("    foo", StringComparison.Ordinal);
            var text = script.Insert(at, line + "\n");
            return GclLanguageService.GetCompletions(analysis, Pinned.Snippets, text, at + line.Length, wasRequested: false);
        }
    }

    [Fact]
    public void An_update_is_installed_checked_and_removed_again()
    {
        using var temp = new TempDirectory();
        var folder = temp.GetPath("gcl");
        var store = new GclLanguageStore(folder);
        var changes = 0;
        store.Changed += () => changes++;
        Assert.True(store.IsPinned);

        var result = store.Install(Package("brand_new_word"), new Version(0, 2, 0));

        Assert.True(result.HasCompilerChanges);
        Assert.Equal(new Version(0, 2, 0), store.Data.Version);
        Assert.Equal("brand_new_word", store.Names.FindWord(GclNames.Hash("brand_new_word")));
        var reopened = new GclLanguageStore(folder);
        Assert.Equal(new Version(0, 2, 0), reopened.Data.Version);
        Assert.True(reopened.HasCompilerChanges);

        store.Revert();

        Assert.True(store.IsPinned);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(2, changes);
    }

    [Fact]
    public void A_broken_update_leaves_the_installed_data_alone()
    {
        using var temp = new TempDirectory();
        var store = new GclLanguageStore(temp.GetPath("gcl"));
        store.Install(Package("first_word"), new Version(0, 2, 0));

        Assert.Throws<InvalidDataException>(() => store.Install(Package("second", grammar: "{"), new Version(0, 3, 0)));
        Assert.Throws<InvalidDataException>(() => store.Install(Package("second", skip: "data/commands.txt"), new Version(0, 3, 0)));

        Assert.Equal(new Version(0, 2, 0), new GclLanguageStore(temp.GetPath("gcl")).Data.Version);
        Assert.False(Directory.Exists(temp.GetPath("gcl.new")));
    }

    [Fact]
    public void An_update_older_than_the_built_in_data_is_ignored()
    {
        using var temp = new TempDirectory();
        new GclLanguageStore(temp.GetPath("gcl")).Install(Package("old_word"), new Version(0, 1, 0));

        Assert.True(new GclLanguageStore(temp.GetPath("gcl")).IsPinned);
    }

    [Fact]
    public async Task A_release_description_is_read()
    {
        const string json = """
            {"tag_name":"v0.2.1","assets":[
              {"name":"notes.txt","size":1,"browser_download_url":"https://example.com/notes.txt"},
              {"name":"metal-gear-gcl-0.2.1.vsix","size":7,"browser_download_url":"https://example.com/a.vsix","digest":"sha256:ABC"}]}
            """;
        var release = await GclLanguageStore.ReadReleaseAsync(
            new MemoryStream(Encoding.UTF8.GetBytes(json)), CancellationToken.None);

        Assert.Equal(new GclRelease(new Version(0, 2, 1), new Uri("https://example.com/a.vsix"), 7, "ABC"), release);
    }

    private static GclAnalysis Analyze(string script, string resources = "") =>
        GclAnalysis.Run(new GclSource(script, resources, []), Names);

    private static byte[] Package(string word, string? grammar = null, string? skip = null)
    {
        var files = new Dictionary<string, string>
        {
            ["data/dictionary.txt"] = word,
            ["data/commands.txt"] = "0x10 -> Something",
            ["syntaxes/gcl.tmLanguage.json"] = grammar ?? """{"patterns":[{"match":"#.*$","name":"comment"}]}""",
            ["snippets/gcl.json"] = """{"if":{"prefix":"if","body":"if"}}""",
            ["LICENSE.txt"] = "MIT",
            ["lib/gcx.js"] = "changed",
            ["lib/gcltext.js"] = "changed"
        };
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files.Where(file => file.Key != skip))
            {
                using var writer = new StreamWriter(archive.CreateEntry("extension/" + name).Open());
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }
}
