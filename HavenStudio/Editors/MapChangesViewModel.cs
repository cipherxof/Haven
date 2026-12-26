using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.MapChanges;
using HavenStudio.Editors.MapCheck;

namespace HavenStudio.Editors;

/// <summary>The name of a kind of things in the list of changes.</summary>
public sealed record ChangesHeading(string Text);

/// <summary>The list of what is different between the open stage and its originals, or another copy of it.</summary>
public sealed class MapChangesViewModel : StageListViewModel<MapChangesReport>
{
    private string? _folder;

    public MapChangesViewModel(MainWindowViewModel editors) : base(editors)
    {
    }

    public IReadOnlyList<MapChange> Changes { get; private set; } = [];

    /// <summary>The changes with a heading before each kind.</summary>
    public IReadOnlyList<object> Rows { get; private set; } = [];

    /// <summary>What the stage is compared with. Empty when there is nothing yet.</summary>
    public string Source => _folder != null ? $"Compared with {_folder}"
        : HasOriginals ? "Compared with the files from before the first change in Haven"
        : string.Empty;
    public bool HasSource => Source.Length > 0;

    /// <summary>Haven keeps the originals of the stages in the game folder.</summary>
    public bool HasOriginals => Editors.Workspace is { } stage && Editors.Library.Originals?.Covers(stage.RootPath) == true;
    public bool CanUseOriginals => _folder != null && HasOriginals;

    /// <summary>Whether the user has to choose another copy of the stage first.</summary>
    public bool NeedsFolder => Editors.Workspace != null && _folder == null && !HasOriginals;

    private protected override (string Running, string NoStage, string Failed, string Outdated) Texts => (
        $"Comparing {Editors.StageName}…",
        "Open a stage to see its changes.",
        "The stage could not be compared:",
        "Another stage was opened. Compare it to see its changes.");

    /// <summary>Compares with the originals, or with the folder that was chosen last.</summary>
    public Task CompareAsync()
    {
        if (!NeedsFolder)
        {
            return RunAsync();
        }
        Show("Haven only keeps the originals of stages inside the game folder. Choose another copy of this stage to compare with.");
        return Task.CompletedTask;
    }

    /// <param name="folder">Null for the originals.</param>
    public Task CompareWithAsync(string? folder)
    {
        _folder = folder;
        return CompareAsync();
    }

    public void Show(MapChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Show(change.Target);
    }

    /// <summary>Gives a thing back what it was. It leaves the list then.</summary>
    public void TakeBack(MapChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Editors.MapEditor.TakeBack(change) is { } problem)
        {
            ShowMessage(problem);
            return;
        }
        var others = new MapChangesReport(Changes.Where(other => !ReferenceEquals(other, change)).ToArray(), Skipped);
        Show(Summarize(others), others);
        ShowMessage($"{change.Name} is what it was before. Undo brings the change back.");
    }

    private protected override async Task<MapChangesReport> FindAsync(MapSnapshot map, CancellationToken cancellationToken)
    {
        var now = new EditedStage(Editors, map);
        var before = _folder is { } folder
            ? await OriginalStage.OpenAsync(folder, map.Files, cancellationToken)
            : await OriginalStage.OpenAsync(
                map.Files,
                Editors.Library.Originals ?? throw new InvalidOperationException("The game folder is not known any more."),
                cancellationToken);
        return await Task.Run(() => StageComparer.Compare(now, before, cancellationToken), cancellationToken);
    }

    private protected override IReadOnlyList<SkippedCheck> GetSkipped(MapChangesReport report) => report.Skipped;

    private protected override void SetEntries(MapChangesReport? report)
    {
        Changes = report?.Changes ?? [];
        Rows = Changes
            .GroupBy(change => change.Thing)
            .SelectMany(group => group.Prepend<object>(new ChangesHeading($"{NameOf(group.Key)} ({group.Count():N0})")))
            .ToArray();
    }

    private protected override void OnStageChanged() => _folder = null;

    private protected override string Summarize(MapChangesReport report) => report.Changes.Count switch
    {
        0 => $"Nothing is different in {Editors.StageName}.",
        1 => $"1 change in {Editors.StageName}.",
        var count => $"{count:N0} changes in {Editors.StageName}."
    };

    private static string NameOf(ChangedThing thing) => thing switch
    {
        ChangedThing.Object => "Objects",
        ChangedThing.Effect => "Effects",
        ChangedThing.Light => "Lights",
        ChangedThing.Camera => "Cameras",
        ChangedThing.Navigation => "Navigation",
        ChangedThing.Collision => "Collision",
        ChangedThing.Script => "Script",
        ChangedThing.File => "Files",
        _ => throw new ArgumentOutOfRangeException(nameof(thing))
    };
}
