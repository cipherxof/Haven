using HavenStudio.Services;

namespace HavenStudio.Tests.Services;

public sealed class EditHistoryTests
{
    [Fact]
    public void Removing_closed_document_history_retains_unrelated_edits()
    {
        var history = new EditHistory();
        var owner = Guid.NewGuid();
        int navigation = 0, map = 0;
        history.Execute("navigation", () => navigation = 1, () => navigation = 0, owner);
        history.Execute("map", () => map = 1, () => map = 0);
        history.RemoveOwner(owner);
        Assert.Equal(1, history.Count);
        history.Undo();
        Assert.Equal(0, map);
        Assert.Equal(1, navigation);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void Execute_supports_undo_and_redo()
    {
        var history = new EditHistory();
        var value = 0;

        history.Execute("set value", () => value = 7, () => value = 0);

        Assert.Equal(7, value);
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);

        Assert.True(history.Undo());
        Assert.Equal(0, value);
        Assert.False(history.CanUndo);
        Assert.True(history.CanRedo);

        Assert.True(history.Redo());
        Assert.Equal(7, value);
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void Coalesced_edit_keeps_one_entry_with_the_last_redo()
    {
        var history = new EditHistory();
        var value = 10;

        history.BeginCoalesced("move object", () => value = 10);
        value = 11;
        history.UpdateCoalesced(() => value = 11);
        value = 25;
        history.UpdateCoalesced(() => value = 25);
        Assert.True(history.CommitCoalesced());

        Assert.Equal(1, history.Count);
        Assert.True(history.Undo());
        Assert.Equal(10, value);
        Assert.True(history.Redo());
        Assert.Equal(25, value);
    }

    [Fact]
    public void New_edit_clears_the_redo_stack()
    {
        var history = new EditHistory();
        var value = 0;
        history.Execute("first", () => value = 1, () => value = 0);
        history.Undo();

        history.Execute("second", () => value = 2, () => value = 0);

        Assert.Equal(2, value);
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void A_completed_group_is_one_step()
    {
        var history = new EditHistory();
        var log = new List<string>();
        using (var group = history.BeginGroup("edit crate"))
        {
            history.RecordApplied("move", () => log.Add("undo move"), () => log.Add("redo move"));
            history.RecordApplied("turn", () => log.Add("undo turn"), () => log.Add("redo turn"));
            Assert.False(history.CanUndo);
            group.Complete();
        }

        Assert.Equal(1, history.Count);
        Assert.Equal("edit crate", history.UndoDescription);
        history.Undo();
        history.Redo();
        Assert.Equal(["undo turn", "undo move", "redo move", "redo turn"], log);
    }

    [Fact]
    public void A_group_that_is_not_completed_is_taken_back()
    {
        var history = new EditHistory();
        var value = 0;
        history.Execute("first", () => value = 1, () => value = 0);
        history.Undo();
        using (history.BeginGroup("edit crate"))
        {
            history.Execute("set value", () => value = 7, () => value = 0);
        }

        Assert.Equal(0, value);
        Assert.False(history.CanUndo);
        Assert.Equal("first", history.RedoDescription);
        history.Execute("next", () => value = 2, () => value = 0);
        Assert.Equal(1, history.Count);
    }

    [Fact]
    public void A_group_stays_whole_when_one_of_its_steps_cannot_be_undone()
    {
        var history = new EditHistory();
        var (first, second) = (1, 1);
        using (var group = history.BeginGroup("edit crate"))
        {
            history.RecordApplied("first", () => throw new InvalidOperationException("no"), () => first = 1);
            history.RecordApplied("second", () => second = 0, () => second = 1);
            group.Complete();
        }

        Assert.Throws<InvalidOperationException>(() => history.Undo());
        Assert.Equal((1, 1), (first, second));
        Assert.True(history.CanUndo);
    }
}
