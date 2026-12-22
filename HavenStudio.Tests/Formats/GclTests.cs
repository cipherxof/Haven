using System.Text;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Gcx;

namespace HavenStudio.Tests.Formats;

public sealed class GclTests
{
    private const string Mgs3Header = "gcx format=mgs3 timestamp=0x4371bedb seed=0x00000000";
    private const string Mgs4Header = "gcx timestamp=0x49d307e4 seed=0x00000000";
    private const string PeaceWalkerHeader = "gcx format=pw timestamp=0x4e62456f seed=0x00000000";

    private static readonly GclNames Names = new(
        ["foo", "model", "goalA", "proc", "if", "switch", "chara"],
        [new(0xD86000, "NewThing")]);

    [Theory]
    [InlineData(Mgs3Header, "mgs3")]
    [InlineData(Mgs4Header, "mgs4")]
    [InlineData("gcx format=mgs3 magic=LCGB timestamp=0x49d307e4 seed=0x00000000", "mgs3")]
    [InlineData("gcx timestamp=0x49d307e4 seed=0x1234abcd", "mgs4")]
    public void A_script_round_trips_and_its_dialect_is_detected(string header, string dialect)
    {
        var (container, _) = RoundTrip(SampleScript(header), "0 s \"text\"\n1 v 5 foo $res:0\n");

        Assert.Equal(dialect, container.Dialect.Name);
        Assert.Equal(2, container.Resources.Count);
    }

    [Fact]
    public void The_other_dialect_is_tried_when_the_date_is_misleading()
    {
        var bytes = Compile(SampleScript("gcx format=mgs3 timestamp=0x49d307e4 seed=0x00000000")).Build();

        Assert.Equal(GclDialect.Mgs3, GclContainer.Read(bytes).Dialect);
    }

    [Fact]
    public void Mgs3_options_are_a_letter_and_mgs4_options_also_have_a_name()
    {
        var (_, mgs3) = RoundTrip(SampleScript(Mgs3Header));
        var (_, mgs4) = RoundTrip(Script("chara 1 -goalA 5 -model foo -z[00abcd] 1"));

        Assert.Contains("-W 4204", mgs3);
        Assert.Contains("-F (! ($s32@link:8 & 1024))", mgs3);
        Assert.Contains("-goalA 5", mgs4);
        Assert.Contains("-z[00abcd] 1", mgs4);
        Assert.Contains("one letter", Assert.Throws<GclException>(() =>
            Compile($"{Mgs3Header}\nmain {{\n    chara -name 1\n}}\n")).Message);
    }

    [Theory]
    [InlineData("chara 0 62 63 255 256 -1 -2 -32768 -32769 2147483647 4294967295")]
    [InlineData("chara 5:u8 5:s16 5:s32 5:sym 5:char 5:bool 5:u16")]
    [InlineData("chara foo [d86000/NewThing] [123456] foo[3] [123456][4] [d86000/NewThing][5] [d86000/NewThing][6]")]
    [InlineData("chara \"plain\" \"tab\\t quote\\\" slash\\\\\" e\"\u65e5\u672c\" b\"\\x01\\xff\" b\"\"")]
    [InlineData("chara $status $arg1 $arg14 $arg15 $arg270 $local3 $res:7 p:proc1 p:proc65535 vec:0,100,-50")]
    [InlineData("chara $s16@var:1a $bit@link:20.b3 $t5@r7:ffff $arr.u8@local:4 $arg1 (1 + 2)")]
    [InlineData("chara { foo 1 } {} (1 == 2) @proc1(1 2) !(foo 3) !(-model 4)")]
    [InlineData("chara -model foo != 5 -goalA")]
    [InlineData("chara != 5")]
    [InlineData("(($arg1 + 2) * $((3 - 4)))")]
    [InlineData("($s32@var:0 = $(($arg1 && (~ $arg2))))")]
    [InlineData("($s32@var:0 = !(foo 1))")]
    [InlineData("%(rpn)(1 2 op:a4)")]
    [InlineData("chara %(rpn)(1 !(foo 3) op:ab op:a0)")]
    [InlineData("(1 + %(rpn)(1 2 op:a4))")]
    [InlineData("%(w=2)chara 1 %(w=3,noend){ foo }")]
    [InlineData("%(aw=1)chara 1")]
    [InlineData("%(noend)@proc1 5")]
    [InlineData("@proc1:select 5")]
    [InlineData("if (1 == 1) { foo } else if (2 == 2) { foo } else { foo }")]
    [InlineData("if 1 2 -x 4")]
    [InlineData("[a65db5] 1 {}")]
    [InlineData(". 5")]
    [InlineData(";")]
    public void Values_and_statements_round_trip(string statement)
    {
        RoundTrip(Script(statement));
    }

    [Fact]
    public void A_block_declared_too_short_is_kept()
    {
        RoundTrip(Script("%(short=1)chara 1 -model 5"));
        RoundTrip(Script("%(ashort=1,noend)chara 1 300"));
    }

    [Fact]
    public void Padding_and_unusual_resource_layouts_are_kept()
    {
        var container = Compile(
            $"{Mgs4Header}\ngcx extra_header=01020304\ngcx proc_pad=00\ngcx trailer=beef\n" +
            "pad ffff\nproc 1 3:16 { foo }\nproc 2 {}\nmain {}\n");
        container.RawResources = ([0x80000002, 0], "ab\0"u8.ToArray());

        var bytes = container.Build();
        var back = GclContainer.Read(bytes);

        Assert.Equal(bytes, back.Build());
        Assert.Equal("\0"u8.ToArray(), back.Resources[0].Data);
        Assert.Equal([0xFF, 0xFF], back.Slots[0].Gap);
        Assert.Equal([1, 2, 3, 4], back.ExtraHeader);
        Assert.Equal([0xBE, 0xEF], back.Trailer);
        Assert.Equal([new GclProcEntry(0, 0), new GclProcEntry(0, 1), new GclProcEntry(16, 0)], back.Table);
    }

    [Theory]
    [InlineData("a", 2)]
    [InlineData("ab", 1)]
    [InlineData("abc", 0)]
    [InlineData("abcd", 3)]
    public void Resource_data_is_padded_like_the_games_do(string text, int padding)
    {
        var bytes = Compile($"{Mgs4Header}\nmain {{}}\n", $"0 s \"{text}\"\n").Build();
        var back = GclContainer.Read(bytes);

        Assert.Equal(text.Length + 1, back.Resources[0].Data.Length);
        Assert.Equal("FON"[..padding], Encoding.ASCII.GetString(bytes, 32 + text.Length + 1, padding));
        Assert.Equal(bytes, back.Build());
        // The raw model used by the map editor has to accept every compiled script unchanged.
        Assert.Equal(bytes, ThroughRawModel(bytes));
    }

    [Fact]
    public void Unpadded_resource_data_stays_unpadded()
    {
        var container = Compile($"{Mgs4Header}\ngcx align=0\nmain {{}}\n", "0 s \"a\"\n");
        var bytes = container.Build();
        var text = GclDecompiler.Decompile(GclContainer.Read(bytes), Names);

        Assert.Contains("gcx align=0", text.Script);
        Assert.Equal(bytes, GclCompiler.Compile(text).Container.Build());
    }

    [Fact]
    public void The_raw_model_keeps_japanese_resource_strings()
    {
        var bytes = Compile("main {}\n", "0 s e\"\u65e5\u672c\"\n1 s \"after\"\n").Build();

        Assert.Equal(bytes, ThroughRawModel(bytes));
    }

    [Fact]
    public void A_unary_operator_gets_a_zero_as_its_left_operand()
    {
        var main = Compile(Script("($s32@var:0 = (! $s32@var:4))")).Main!;

        Assert.Equal(
            [GclKind.Variable, GclKind.Small, GclKind.Variable, GclKind.Operator, GclKind.Operator, GclKind.Operator],
            main.Body[0].Body.Select(node => node.Kind));
    }

    [Fact]
    public void Number_bytes_match_the_games_encoding()
    {
        var main = Compile(Script("[123456] 5 200 -300 \"a\" -x foo")).Main!;
        var hash = GclNames.Hash("foo");

        Assert.Equal(
            [
                0x8D, 26, 0x6D, 23, 0x56, 0x34, 0x12, 10,
                0xC6, 2, 200, 1, 0xD4, 0xFE, 7, 2, (byte)'a', 0,
                0x58, (byte)'x', (byte)'x', 0, 0, 6, (byte)hash, (byte)(hash >> 8), (byte)(hash >> 16),
                0, 0
            ],
            WithSizes(GclBytecodeWriter.Write(main)));

        // The two size bytes are checked by reading, so the list above shows only the layout.
        static byte[] WithSizes(byte[] bytes)
        {
            Assert.Equal(bytes.Length - 2, bytes[1]);
            Assert.Equal(bytes.Length - 5, bytes[3]);
            bytes[1] = 26;
            bytes[3] = 23;
            return bytes;
        }
    }

    [Fact]
    public void Peace_walker_procs_are_called_and_sorted_by_name()
    {
        var container = Compile(
            $"{PeaceWalkerHeader}\nproc 1=[c00000] {{\n    @proc2 1\n}}\nproc 2:1=[0a0000] {{\n" +
            "    foo -model p:proc1\n}\nmain {\n    @proc1\n    @proc[0a0000]\n}\n");
        Assert.Equal([0x0A0000u, 0xC00000u], container.ProcNames!);

        var bytes = container.Build();
        var back = GclContainer.Read(bytes);
        var text = GclDecompiler.Decompile(back, Names);

        Assert.Equal(GclDialect.PeaceWalker, back.Dialect);
        Assert.Contains("proc 1:1=[0a0000] {", text.Script);
        Assert.Contains("p:proc2", text.Script);
        Assert.Equal(bytes, GclCompiler.Compile(text).Container.Build());
    }

    [Theory]
    [InlineData("main {\n    foo (1 + 2\n}\n", 2, 15)]
    [InlineData("main {\n    foo 1\n", 1, 6)]
    [InlineData("main {\n    foo \"open\n}\n", 2, 9)]
    [InlineData("main {\n    foo 300:u8\n}\n", 2, 9)]
    [InlineData("proc 1 {}\nproc 3 {}\nmain {}\n", 2, 6)]
    [InlineData("proc 1 {}\nproc 1 {}\nmain {}\n", 2, 6)]
    [InlineData("main {}\nmain {}\n", 2, 1)]
    [InlineData("main {}\ngcx format=mgs3\n", 2, 5)]
    [InlineData("main {\n    foo \"\\q\"\n}\n", 2, 9)]
    [InlineData("other", 1, 1)]
    public void Errors_have_a_position(string script, int line, int column)
    {
        var error = Assert.Throws<GclException>(() => Compile(script));

        Assert.Equal((line, column), (error.Line, error.Column));
    }

    [Fact]
    public void A_string_that_is_too_long_is_reported_where_it_is()
    {
        Compile(Script($"foo \"{new string('x', 254)}\""));

        Assert.Equal(4, Assert.Throws<GclException>(() =>
            Compile(Script($"foo \"{new string('x', 255)}\""))).Line);
    }

    [Fact]
    public void Resource_errors_name_the_resource_line()
    {
        var error = Assert.Throws<GclException>(() => Compile("main {}\n", "# comment\n0 s \"a\"\n2 s \"b\"\n"));

        Assert.True(error.IsInResources);
        Assert.Equal(3, error.Line);
    }

    [Fact]
    public void Damaged_files_are_rejected_without_other_exceptions()
    {
        var bytes = Compile(SampleScript(Mgs4Header), "0 s \"text\"\n").Build();
        var random = new Random(5);
        for (var round = 0; round < 3000; round++)
        {
            var damaged = bytes.ToArray();
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            damaged = damaged[..random.Next(1, damaged.Length + 1)];
            try
            {
                var container = GclContainer.Read(damaged);
                GclDecompiler.Decompile(container, Names);
            }
            catch (GclException)
            {
            }
        }
    }

    [Fact]
    public void References_and_definitions_are_collected_for_the_editor()
    {
        var script = "proc 1 2 {\n    foo $res:0\n}\nmain {\n    @proc2 foo \"x\"\n}\n";
        var result = GclCompiler.Compile(new GclSource(script, "0 s \"a\"\n", []));

        Assert.Equal([1, 2, 0], result.Definitions.Select(definition => definition.Id));
        Assert.All(result.Definitions, definition => Assert.Equal('}', script[definition.EndOffset - 1]));
        Assert.Equal(
            [
                GclReferenceKind.Command, GclReferenceKind.Resource, GclReferenceKind.Call, GclReferenceKind.Word,
                GclReferenceKind.String
            ],
            result.References.Select(reference => reference.Kind));
    }

    [Fact]
    public void Labels_are_read_from_a_command_list()
    {
        var labels = GclNames.ParseLabels(["0xafb954 -> NewPutObject", "", "nothing", "0x10 -> A second word"]).ToArray();

        Assert.Equal([new(0xAFB954, "NewPutObject"), new(0x10, "A")], labels);
    }

    [Fact]
    public void The_name_hash_matches_the_rest_of_the_editor()
    {
        foreach (var text in new[] { "n004a", "scenerio", "NewPutObject", "a_much_longer_name_01" })
        {
            Assert.Equal(unchecked((uint)HavenStudio.Utils.String.HashString(text)), GclNames.Hash(text));
        }
    }

    private static byte[] ThroughRawModel(byte[] bytes)
    {
        using var output = new MemoryStream();
        GcxFile.Write(output, GcxFile.Read(new MemoryStream(bytes)));
        return output.ToArray();
    }

    private static string Script(string statement) =>
        $"{Mgs4Header}\nproc 1 {{}}\nmain {{ \\\n    {statement}\n}}\n";

    private static string SampleScript(string header) =>
        $$"""
        {{header}}
        proc 1 {
            if ($arg1 <= 20) {
        {{string.Join('\n', Enumerable.Range(0, 40).Select(index => $"        ($s32@var:{0x100 + 4 * index:x} = {1000 + index})"))}}
            } else if ($arg1 <= 30) {
                chara [123456] -W 4204 -F (! ($s32@link:8 & 1024))
            } else {
                ($s32@var:200 = (- $arg1))
            }
        }
        main {
            @proc1 5
            switch ($s32@var:10) {
                case 1 {
                    chara [abcdef] -g "s066a" -d 0 0 220 200
                }
                default {
                    ($s32@var:20 = (~ 3))
                }
            }
        }
        """;

    private static GclContainer Compile(string script, string resources = "") =>
        GclCompiler.Compile(new GclSource(script, resources, [])).Container;

    private static (GclContainer Container, string Script) RoundTrip(string script, string resources = "")
    {
        var bytes = Compile(script, resources).Build();
        var container = GclContainer.Read(bytes);
        Assert.Equal(bytes, container.Build());
        var source = GclDecompiler.Decompile(container, Names);
        Assert.Equal(bytes, GclCompiler.Compile(source).Container.Build());
        return (container, source.Script);
    }
}
