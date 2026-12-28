using HavenStudio.Services;

namespace HavenStudio.Tests.Services;

/// <summary>Changes that follow an edit in the same step.</summary>
public sealed class EditHistoryFollowTests
{
    [Fact]
    public void What_follows_an_edit_is_undone_and_redone_with_it()
    {
        var log = new List<string>();
        var history = new EditHistory();
        history.Follow = description =>
        {
            log.Add($"follow {description}");
            return description == "alone" ? null : Entry("shape");
        };

        history.RecordApplied("move", () => log.Add("-move"), () => log.Add("+move"));
        Assert.Equal(1, history.Count);
        history.Undo();
        history.Redo();
        Assert.Equal(["follow move", "-shape", "-move", "+move", "+shape"], log);

        log.Clear();
        using (var group = history.BeginGroup("both"))
        {
            history.RecordApplied("one", () => log.Add("-one"), () => { });
            history.RecordApplied("two", () => log.Add("-two"), () => { });
            group.Complete();
        }
        history.BeginCoalesced("drag", () => log.Add("-drag"));
        history.UpdateCoalesced(() => { });
        history.CommitCoalesced();
        history.RecordApplied("alone", () => log.Add("-alone"), () => { });
        Assert.Equal(["follow both", "follow drag", "follow alone"], log);

        log.Clear();
        history.Undo();
        history.Undo();
        history.Undo();
        Assert.Equal(["-alone", "-shape", "-drag", "-shape", "-two", "-one"], log);

        EditHistory.Entry Entry(string name) => new(name, () => log.Add("-" + name), () => log.Add("+" + name));
    }

    [Fact]
    public void A_step_whose_first_part_cannot_be_undone_stays_whole()
    {
        var shape = 1;
        var history = new EditHistory { Follow = _ => new EditHistory.Entry("shape", () => shape--, () => shape++) };
        history.RecordApplied("move", () => throw new InvalidOperationException(), () => { });

        Assert.Throws<InvalidOperationException>(() => history.Undo());

        Assert.Equal(1, shape);
        Assert.True(history.CanUndo);
    }
}
