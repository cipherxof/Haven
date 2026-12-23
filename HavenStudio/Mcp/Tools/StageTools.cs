using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors;
using ModelContextProtocol.Server;

namespace HavenStudio.Mcp.Tools;

public sealed class StageTools(MapSession session)
{
    public const string OpenTool = "open_stage";
    /// <summary>The server that agents start reads this parameter to decide who gets the call.</summary>
    public const string WhereParameter = "where";
    public const string InWindow = "window";
    public const string InBackground = "background";
    internal const string SceneIsOff =
        "\"Load scene from GCX\" is off in the preferences of Haven, so objects cannot be shown or edited. Ask the user to turn it on and to open the stage again.";
    private const string WhereDescription =
        "\"window\" opens the stage in the Haven window of the user, \"background\" opens it for you only. At first the default is the window if there is one, and later where you opened the last stage. All other tools work there too.";

    [McpServerTool(Name = "list_stages", Title = "List stages", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the stages in the game folder that is chosen in Haven. The first call can take a minute, while the game is read.")]
    public async Task<StageList> ListStages(
        [Description("Only stages whose name or folder contains this.")] string? text = null,
        [Description("The most stages to return.")] int limit = 100)
    {
        await session.LoadGameAsync();
        if (!session.Library.HasGame)
        {
            throw new ToolException(session.Library.StatusText is { Length: > 0 } status
                ? status
                : "No game folder is chosen in Haven's preferences. Pass the folder of a stage to open_stage instead.");
        }
        var stages = Arguments.Take(session.Library.Stages
            .Where(stage => Arguments.Matches(text, stage.Name, stage.Location))
            .Select(stage => new StageItem(stage.Name, stage.Folder)), limit);
        return new StageList(stages.Total, stages.Items);
    }

    [McpServerTool(Name = OpenTool, Title = "Open a stage", ReadOnly = true, OpenWorld = false)]
    [Description("Opens the folder of a stage, which has a .gcx script and usually a .geom file. Loose files and files in .dar and .qar archives both work. Nothing is written. While Haven is open on the user's screen the stage opens there, and the user sees every edit.")]
    public async Task<StageStatus> OpenStage(
        [Description("The full path of the stage's folder. Many stages of Metal Gear Online 2 have files in o/stage and in o/dl/p/stage: either folder opens both as one stage. Leave it out to go on with the stage that is open in the Haven window.")] string? folder = null,
        [Description("Which game the files are from: \"mgs4\", \"mgo2\" (Metal Gear Online 2 on the PS3) or \"arcade\" (MGAC & MGO2 Native PC). It decides how files are read and from which game folder models come. The default is the game that is chosen in Haven.")] string? game = null,
        [Description("Opens the stage although the open one has unsaved changes, which are lost. Not possible in the Haven window.")] bool discard_changes = false,
        [Description(WhereDescription)] string? where = null,
        CancellationToken cancellationToken = default)
    {
        var selected = game?.Trim().ToLowerInvariant() switch
        {
            null or "" => (GameType?)null,
            "mgs4" => GameType.MetalGearSolid4,
            "mgo2" => GameType.MetalGearOnline2,
            "arcade" or "mga" => GameType.MetalGearArcade,
            _ => throw new ToolException($"\"{game}\" is not a game. Use \"mgs4\", \"mgo2\" or \"arcade\".")
        };
        await session.OpenAsync(folder, selected, discard_changes, cancellationToken);
        return Describe();
    }

    [McpServerTool(Name = "get_stage", Title = "Show the open stage", ReadOnly = true, OpenWorld = false)]
    [Description("Describes the open stage: its files, what it contains, unsaved changes, and what undo and redo would do.")]
    public StageStatus GetStage()
    {
        session.LookAtStage();
        return Describe();
    }

    [McpServerTool(Name = "save_stage", Title = "Save the stage", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Writes all unsaved changes to the files of the stage. In the Haven window that includes what the user changed. Refuses when another program changed the same files in the meantime.")]
    public async Task<SaveResult> SaveStage()
    {
        var stage = await session.BeginEditAsync();
        var files = stage.Map.UnsavedDocuments;
        await stage.SaveAsync();
        return new SaveResult(files, files.Count == 0 ? "There was nothing to save." : null);
    }

    [McpServerTool(Name = "undo", Title = "Undo", Destructive = false, OpenWorld = false)]
    [Description("Takes back the last edits. Every tool call is one step. In the Haven window the last edit can be one of the user, see get_stage. Edits of the script text cannot be undone, and neither can what came before them.")]
    public Task<HistoryResult> Undo([Description("How many edits.")] int steps = 1) => Step(steps, isUndo: true);

    [McpServerTool(Name = "redo", Title = "Redo", Destructive = false, OpenWorld = false)]
    [Description("Repeats edits that were undone.")]
    public Task<HistoryResult> Redo([Description("How many edits.")] int steps = 1) => Step(steps, isUndo: false);

    private async Task<HistoryResult> Step(int steps, bool isUndo)
    {
        var stage = await session.BeginEditAsync();
        var map = stage.Map;
        var done = new List<string>();
        map.DismissNotice();
        while (done.Count < steps && (isUndo ? map.UndoDescription : map.RedoDescription) is { } description)
        {
            if (isUndo)
            {
                map.Undo();
            }
            else
            {
                map.Redo();
            }
            await stage.WaitUntilLoadedAsync();
            if (map.HasManipulationStatus)
            {
                throw new ToolException($"\"{description}\" could not be {(isUndo ? "undone" : "repeated")}: {map.ManipulationStatus}");
            }
            done.Add(description);
        }
        return new HistoryResult(done, map.UndoDescription, map.RedoDescription, map.UnsavedDocuments);
    }

    private StageStatus Describe()
    {
        var stage = session.Stage;
        var hasScript = stage.Script.HasDocument;
        return new StageStatus(
            stage.Name,
            session.IsInWindow ? "in the Haven window of the user" : "in the background, only for you",
            stage.Files.RootPath,
            stage.ScriptPath?.ToString(),
            stage.GeometryPath?.ToString(),
            stage.AreOriginalsKept,
            stage.Script.Placements.Count,
            stage.Map.Outline.Single(group => group.Layer == OutlineLayer.Effects).Count ?? 0,
            hasScript ? DescribeProcedures(stage.Script.ProcedureNames) : null,
            hasScript ? stage.Script.DefaultPlacementProcedureName : null,
            stage.Script.MissingModels.Select(Arguments.Write).ToArray(),
            stage.Map.UnsavedDocuments,
            stage.Map.UndoDescription,
            stage.Map.RedoDescription,
            session.Library.StatusText is { Length: > 0 } status ? status : null,
            stage.Notice ?? (SettingsStore.Current.LoadSceneFromGcx ? null : SceneIsOff));
    }

    /// <summary>Stages have a hundred procedures, and only the number of the last one is worth telling.</summary>
    internal static string DescribeProcedures(IReadOnlyList<string> names) =>
        names.Count <= 3 ? string.Join(", ", names) : $"{names[0]}, {names[1]} to {names[^1]}";
}

public sealed record StageItem(string Name, string Folder);

public sealed record StageList(int Total, IReadOnlyList<StageItem> Stages);

/// <param name="Open">Where the stage is open.</param>
/// <param name="OriginalsKept">Whether Haven keeps a copy of the files from before their first change.</param>
/// <param name="Procedures">The scripts that place_object can add to.</param>
/// <param name="MissingModels">Models that the script uses but that were not found.</param>
/// <param name="Game">What is known about the game folder.</param>
public sealed record StageStatus(
    string Name,
    string Open,
    string Folder,
    string? Script,
    string? Geometry,
    bool OriginalsKept,
    int Objects,
    int Markers,
    string? Procedures,
    string? DefaultProcedure,
    IReadOnlyList<string> MissingModels,
    IReadOnlyList<string> Unsaved,
    string? Undo,
    string? Redo,
    string? Game,
    string? Notice);

public sealed record SaveResult(IReadOnlyList<string> Saved, string? Notice);

public sealed record HistoryResult(
    IReadOnlyList<string> Done, string? Undo, string? Redo, IReadOnlyList<string> Unsaved);
