using HavenStudio.Editors.Gear;
using HavenStudio.Formats.Gear;
using HavenStudio.Tests.Services;
using HavenStudio.Tests.TestSupport;

namespace HavenStudio.Tests.Editors;

public sealed class GearEditorTests
{
    [Fact]
    public async Task The_list_has_the_gear_of_the_game_and_of_the_file()
    {
        using var temp = new TempDirectory();
        using var editor = await OpenAsync(temp);

        Assert.Equal(["0x1D Cap", "0x21 Beret", "0x92 beret (emblem)", "0x0B Jacket"], editor.Pieces.Select(piece => $"{piece.Id} {piece.Name}"));
        editor.Filter = "0x9";
        Assert.Equal(["0x92"], editor.Pieces.Select(piece => piece.Id));
        editor.Filter = "bere";
        Assert.Equal(["0x21", "0x92"], editor.Pieces.Select(piece => piece.Id));
        editor.Filter = "";
        editor.ShowsOnlyNew = true;
        Assert.Equal(["0x92"], editor.Pieces.Select(piece => piece.Id));
        editor.ShowsOnlyNew = false;

        editor.Selected = editor.Pieces[0];
        Assert.Equal(["0x00 Sand", "0x10 First Camo", "0x11 Second Camo"], editor.Colors.Select(color => $"{color.Id} {color.Name}"));
        Assert.True(editor.CanWearCamos);
        Assert.False(editor.HasPieceForm);
        editor.Selected = editor.Pieces[2];
        Assert.Equal(["0x00 Sand", "0x01 Own Red"], editor.Colors.Select(color => $"{color.Id} {color.Name}"));
        Assert.True(editor.HasPieceForm);
    }

    [Fact]
    public async Task A_new_piece_gets_a_free_number_and_can_be_undone()
    {
        using var temp = new TempDirectory();
        using var editor = await OpenAsync(temp);
        editor.Selected = editor.Pieces.Single(piece => piece.Number == 0x21);

        editor.StartPiece();
        var form = editor.PieceForm!;
        Assert.False(form.IsValid);
        Assert.Equal((0x80, 0x21), (form.Number!.Value, form.Like!.Value));
        Assert.DoesNotContain(form.Numbers, number => number.Value == 0x92);
        Assert.True(form.Male.CanFit);
        form.Male.IsUsed = true;
        form.Male.Model = "my_beret";
        form.Male.Page = "9";
        form.Male.Fits = true;
        form.Note = "my beret";
        // Looking for something else keeps what was typed.
        editor.Filter = "cap";
        editor.Filter = "";
        Assert.Same(form, editor.PieceForm);
        editor.ApplyPiece();

        Assert.Equal(("0x80", "my beret", true), (editor.Selected!.Id, editor.Selected.Name, editor.IsModified));
        Assert.False(editor.HasErrors);
        editor.Undo();
        Assert.False(editor.IsModified);
        Assert.DoesNotContain(editor.Pieces, piece => piece.Number == 0x80);
        editor.Redo();
        await SaveAsync(editor);
        var saved = GearToml.Read(File.ReadAllText(editor.FilePath!));
        Assert.Equal("my_beret", saved.NewPieces[^1].Row.Male!.Model.Name);
        Assert.Equal((0xB09BA0u, "my_beret"), (saved.FitRules[^1].Row.Like.Hash, saved.FitRules[^1].Row.Model.Name));
    }

    [Fact]
    public async Task Removing_a_piece_takes_all_that_belongs_to_it()
    {
        using var temp = new TempDirectory();
        using var editor = await OpenAsync(temp);
        editor.Selected = editor.Pieces.Single(piece => piece.Number == 0x92);
        // Its colors belong to the number.
        Assert.Equal([0x92], editor.PieceForm!.Numbers.Select(number => number.Value));

        editor.RemovePiece();

        await SaveAsync(editor);
        var saved = GearToml.Read(File.ReadAllText(editor.FilePath!));
        Assert.Empty(saved.NewPieces);
        Assert.Empty(saved.FitRules);
        Assert.Empty(saved.ColorGroups);
        Assert.Equal(2, saved.Camos.Count);
    }

    [Fact]
    public async Task Another_note_leaves_the_fit_rules_of_a_piece_alone()
    {
        using var temp = new TempDirectory();
        var source = GearFixtures.Source.Replace("{ like = 0xB09BA0, model = 0xB00001 }", "{ like = 0xCA0001, model = 0xB00001 }");
        using var editor = await OpenAsync(temp, source);
        editor.Selected = editor.Pieces.Single(piece => piece.Number == 0x92);

        editor.PieceForm!.Note = "emblem";
        editor.ApplyPiece();

        await SaveAsync(editor);
        Assert.Equal(source.Replace("}, # beret (emblem)", "}, # emblem"), File.ReadAllText(editor.FilePath!));
    }

    [Fact]
    public async Task Colors_are_added_changed_and_removed()
    {
        using var temp = new TempDirectory();
        using var editor = await OpenAsync(temp);
        editor.Selected = editor.Pieces.Single(piece => piece.Number == 0x92);

        await editor.StartColorAsync();
        var form = editor.ColorForm!;
        Assert.Equal(("0x02", true, false), (form.Number, form.Male.IsTint, form.Female.IsPossible));
        Assert.False(form.IsValid);
        form.Name = "Own Blue";
        form.Male.Hue = 550;
        editor.ApplyColor();
        Assert.Equal((2, "Own Blue"), (editor.SelectedColor!.Number, editor.SelectedColor.Name));
        editor.ColorForm!.Name = "Sky";
        editor.ApplyColor();
        Assert.Equal("Sky", editor.SelectedColor!.Name);
        editor.RemoveColor();

        Assert.False(editor.IsModified);
        Assert.Equal(2, editor.Colors.Count);
    }

    [Fact]
    public async Task Saving_builds_the_file_and_raises_its_revision_only_when_it_changed()
    {
        using var temp = new TempDirectory();
        var binary = temp.GetPath("gear/gear.bin");
        var code = temp.GetPath("src/SaveMGO/Game/Gear/GearFileDefault.inl");
        using var editor = await OpenAsync(temp);

        await SaveAsync(editor);
        Assert.Equal(1u, GearBin.Read(File.ReadAllBytes(binary)).Revision);
        Assert.Equal(GearFixtures.Source, File.ReadAllText(editor.FilePath!));
        Assert.Equal(GearBin.ToSourceCode(File.ReadAllBytes(binary)), File.ReadAllText(code));
        await SaveAsync(editor);
        Assert.Equal(1u, GearBin.Read(File.ReadAllBytes(binary)).Revision);

        (editor.NewCamoName, editor.NewCamoTexture) = ("Third Camo", "0x696903");
        editor.AddCamo();
        await SaveAsync(editor);
        Assert.Equal(2u, GearBin.Read(File.ReadAllBytes(binary)).Revision);
        Assert.False(editor.IsModified);
    }

    [Fact]
    public async Task Saving_asks_before_saved_outfits_change_and_before_other_edits_are_lost()
    {
        using var temp = new TempDirectory();
        using var editor = await OpenAsync(temp);
        await SaveAsync(editor);
        var before = File.ReadAllText(editor.FilePath!);

        editor.RemoveLastCamo();
        Assert.False(await editor.SaveAsync((_, text, _) => Answer(text.Contains("Second Camo"), accept: false)));
        Assert.Equal(before, File.ReadAllText(editor.FilePath!));
        Assert.True(await editor.SaveAsync((_, _, _) => Task.FromResult(true)));

        File.AppendAllText(editor.FilePath!, "\n# from another program\n");
        (editor.NewSkinName, editor.NewSkinTexture) = ("tiger", "0x123456");
        editor.AddSkin();
        Assert.False(await editor.SaveAsync((title, _, _) => Answer(title.Contains("Another program"), accept: false)));
        Assert.Contains("# from another program", File.ReadAllText(editor.FilePath!));

        static Task<bool> Answer(bool isExpected, bool accept)
        {
            Assert.True(isExpected);
            return Task.FromResult(accept);
        }
    }

    [Fact]
    public async Task A_file_with_errors_is_not_saved()
    {
        using var temp = new TempDirectory();
        using var editor = await OpenAsync(temp, GearFixtures.Source.Replace("like = 0x21", "like = 0x99"));

        Assert.True(editor.HasErrors);
        Assert.False(await editor.SaveAsync((_, _, _) => Task.FromResult(true)));
        Assert.False(File.Exists(temp.GetPath("gear/gear.bin")));
        Assert.Contains("Nothing was saved", editor.Message);
    }

    [Fact]
    public async Task With_a_game_pieces_show_their_memory_and_the_models_to_choose_from()
    {
        using var temp = new TempDirectory();
        var library = await GearLibraryTests.OpenAsync(temp);
        using var editor = await OpenAsync(temp, GearFixtures.Source.Replace("slot = 2", "slot = 1"));
        await editor.UseAsync(library);

        Assert.Equal(string.Empty, editor.GameProblem);
        Assert.True(editor.Pieces.Single(piece => piece.Number == 0x1D).HasMemory);
        editor.Selected = editor.Pieces.Single(piece => piece.Number == 0x21);
        editor.StartPiece();
        var model = editor.PieceForm!.Male.Models.Single();
        Assert.Equal((1, GameFixtures.Hash("cap")), (model.Page, model.Model));
        editor.PieceForm.Male.Choice = model;
        Assert.True(editor.PieceForm.IsValid);
        // The large picture shows the piece before it is added.
        Assert.Equal(GameFixtures.Hash("cap"), editor.Preview!.Piece.Model);
        Assert.Contains(editor.Memory, bar => bar.Name == "Model" && bar.Bar.Text.EndsWith("/ 32 KB", StringComparison.Ordinal));
    }

    private static async Task<GearEditorViewModel> OpenAsync(TempDirectory temp, string source = GearFixtures.Source)
    {
        var path = temp.GetPath("gear/gear.toml");
        File.WriteAllText(path, source);
        temp.GetPath("src/SaveMGO/Game/Gear/x");
        var editor = new GearEditorViewModel(GearFixtures.Stock);
        await editor.OpenAsync(path);
        return editor;
    }

    private static async Task SaveAsync(GearEditorViewModel editor) =>
        Assert.True(await editor.SaveAsync((_, _, _) => Task.FromResult(true)), editor.Message);
}
