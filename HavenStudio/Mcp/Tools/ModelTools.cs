using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Services.Game;
using HavenStudio.Utils;
using ModelContextProtocol.Server;

namespace HavenStudio.Mcp.Tools;

public sealed class ModelTools(MapSession session)
{
    [McpServerTool(Name = "list_models", Title = "List models", ReadOnly = true, OpenWorld = false)]
    [Description("Lists models that can be placed. Those of the stage and the shared ones work at once. The others of the game need import_model first.")]
    public ModelList ListModels(
        [Description("Only models whose name, hash or category contains this, for example \"crate\", \"plant\" or \"vehicle\".")] string? text = null,
        [Description("Also lists the models of other stages of the game.")] bool whole_game = false,
        [Description("The most models to return, up to 500.")] int limit = 50)
    {
        var stage = session.Stage;
        var prefabs = session.Library.Prefabs.ToDictionary(prefab => prefab.Hash);
        var found = GetAvailable(stage)
            .Select(model => (model.Hash, model.Name, Source: model.IsShared ? "shared" : "stage"))
            .Concat(whole_game ? prefabs.Values.Select(prefab => (prefab.Hash, Name: prefab.Title, Source: "game")) : [])
            .DistinctBy(model => model.Hash)
            .Select(model =>
            {
                var prefab = prefabs.GetValueOrDefault(model.Hash);
                return new ModelInfo(
                    model.Name,
                    Arguments.Write(model.Hash),
                    ModelCatalog.BuiltIn.GetCategory(model.Hash, model.Name),
                    model.Source,
                    model.Source == "game" ? GetStages(prefab!).Take(5).ToArray() : null,
                    prefab?.Mesh != null || HasOwnMesh(stage, model.Name) ? true : null);
            })
            .Where(model => Arguments.Matches(text, model.Name, model.Hash, model.Category))
            .OrderBy(model => model.Name, StringComparer.OrdinalIgnoreCase);
        var models = Arguments.Take(found, limit);
        return new ModelList(
            models.Total,
            models.Items,
            whole_game && !session.Library.HasGame
                ? "The game is not known, so only the models of this stage are listed. The user can choose the game folder in Haven's preferences."
                : null);
    }

    [McpServerTool(Name = "import_model", Title = "Copy a model to the stage", Destructive = false, OpenWorld = false)]
    [Description("Copies a model with its textures from another stage of the game to the open one. The files are written by save_stage. Place the model with place_object afterwards.")]
    public async Task<ImportResult> ImportModel(
        [Description("The model's name or hash.")] string model,
        [Description("The name of the stage to copy it from. The default is any stage that has it.")] string? from_stage = null)
    {
        var stage = await session.BeginEditAsync();
        var hash = Arguments.ReadHash(model);
        if (GetAvailable(stage).FirstOrDefault(other => other.Hash == hash) is { } available)
        {
            return new ImportResult(available.Name, null, [], [], $"{available.Name} can already be placed in this stage.");
        }
        var prefab = session.Library.Prefabs.FirstOrDefault(prefab => prefab.Hash == hash)
            ?? throw new ToolException($"The game has no model {model}. Use list_models with whole_game to find one.");
        var source = prefab.Sources.FirstOrDefault(source =>
                from_stage == null || source.Stage.Name.Equals(from_stage.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolException($"{prefab.Title} is not in {from_stage}. It is in {string.Join(", ", GetStages(prefab).Take(12))}.");

        var library = session.Library;
        var files = stage.Files;
        var origin = await library.OpenAsync(source.Stage, files.Endianness);
        var shared = await library.OpenSharedAsync(files.Endianness);
        var import = await Task.Run(() => ModelImporter.Prepare(origin, source.Path, files, shared));
        await stage.ChangeFilesAsync($"import {prefab.Title}", import.Changes);
        return new ImportResult(prefab.Title, source.Stage.Name, import.FileNames, import.Warnings, null);
    }

    /// <summary>Finds a model that the stage can use as it is.</summary>
    internal static FoundModel Find(MapSession session, string model)
    {
        var hash = Arguments.ReadHash(model);
        if (GetAvailable(session.Stage).FirstOrDefault(candidate => candidate.Hash == hash) is { } found)
        {
            return found;
        }
        throw new ToolException(session.Library.Prefabs.Any(prefab => prefab.Hash == hash)
            ? $"{model} is not in this stage, but another stage of the game has it. Use import_model to copy it."
            : $"There is no model {model}. Use list_models to find one.");
    }

    internal static string FindName(OpenStage stage, uint hash) =>
        GetAvailable(stage).FirstOrDefault(model => model.Hash == hash)?.Name ??
        (DictionaryFile.TryGetLookupName(hash, out var name) ? name : Arguments.Write(hash));

    private static IEnumerable<FoundModel> GetAvailable(OpenStage stage) =>
        stage.Script.GetProjectModelPaths()
            .Select(model => new FoundModel(model.Key, GetTitle(model.Key, Path.GetFileNameWithoutExtension(model.Value.FileName)), false))
            .Concat(stage.Script.SharedModels.Select(model => new FoundModel(model.Key, model.Value, true)));

    /// <summary>Files can be named after their hash although the name is known.</summary>
    private static string GetTitle(uint hash, string fileName) =>
        Utils.String.IsHashName(fileName, out _) && DictionaryFile.TryGetLookupName(hash, out var name) ? name : fileName;

    private static IEnumerable<string> GetStages(GamePrefab prefab) =>
        prefab.Sources.Select(source => source.Stage.Name).Distinct();

    private static bool HasOwnMesh(OpenStage stage, string name) =>
        CollisionMeshName.GetCandidates(name).Any(mesh => stage.Map.HasCollisionMesh(mesh) == true);
}

/// <param name="IsShared">Every stage can use the model without having a copy.</param>
internal sealed record FoundModel(uint Hash, string Name, bool IsShared);

/// <param name="Source">"stage", "shared" or "game".</param>
/// <param name="Stages">Some of the stages that import_model can copy it from.</param>
/// <param name="Collision">Whether the model has a collision mesh. Without one players walk through it.</param>
public sealed record ModelInfo(
    string Name, string Hash, string Category, string Source, IReadOnlyList<string>? Stages, bool? Collision);

public sealed record ModelList(int Total, IReadOnlyList<ModelInfo> Models, string? Notice);

/// <param name="Files">The files that were changed.</param>
/// <param name="Warnings">What is missing in the stage.</param>
public sealed record ImportResult(
    string Model, string? From, IReadOnlyList<string> Files, IReadOnlyList<string> Warnings, string? Notice);
