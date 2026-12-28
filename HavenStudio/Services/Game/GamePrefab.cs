using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Services.Game;

public sealed record GamePrefabSource(GameStage Stage, WorkspacePath Path, long Length);

/// <summary>A model that can be placed in any stage.</summary>
/// <param name="Title">The model's file name, or its known name when the file is named after its hash.</param>
/// <param name="Hash">The number that scripts use for the model.</param>
/// <param name="Sources">The stages that have it. The shared stage comes first.</param>
/// <param name="IsShared">Every stage can use the model without having a copy.</param>
/// <param name="Mesh">The model's collision. Most models have none.</param>
/// <param name="Shape">What the stages of the game have around it. Null for most models, and until it is found.</param>
public sealed record GamePrefab(
    string Title,
    uint Hash,
    IReadOnlyList<GamePrefabSource> Sources,
    bool IsShared = false,
    GameMesh? Mesh = null,
    GameShape? Shape = null)
{
    private const string ModelExtension = ".mdn";

    public static IReadOnlyList<GamePrefab> FindAll(GameIndex index)
    {
        var models = new Dictionary<uint, List<GamePrefabSource>>();
        foreach (var file in index.Files.Where(index.IsUsed))
        {
            var path = Path.Combine(index.Root, file.Path);
            if (file.Entries == null && !IsModel(file.Path) || index.FindStage(path) is not { } stage)
            {
                continue;
            }
            if (file.Entries == null)
            {
                Add(new GamePrefabSource(stage, WorkspacePath.Physical(path), file.Length));
                continue;
            }
            foreach (var entry in file.Entries.Where(entry => IsModel(entry.Name)))
            {
                Add(new GamePrefabSource(stage, WorkspacePath.ArchiveEntry(path, entry.Name), entry.Length));
            }
        }
        var sharedFolders = models.Values
            .SelectMany(sources => sources)
            .Where(source => index.HasSharedModels(source.Stage))
            .Select(source => source.Stage.Folder)
            .ToHashSet(StringComparer.Ordinal);
        var meshes = new GameMeshFinder(index);
        return models
            .Select(pair => Create(pair.Key, pair.Value))
            .OrderBy(prefab => prefab.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        void Add(GamePrefabSource source)
        {
            var hash = Utils.String.HashFileName(Path.GetFileNameWithoutExtension(source.Path.FileName));
            if (!models.TryGetValue(hash, out var sources))
            {
                models[hash] = sources = [];
            }
            sources.Add(source);
        }

        GamePrefab Create(uint hash, IReadOnlyList<GamePrefabSource> copies)
        {
            var title = GetTitle(hash, copies);
            var sources = copies
                .DistinctBy(source => source.Stage.Folder)
                .OrderByDescending(source => index.HasSharedModels(source.Stage))
                .ToArray();
            var isShared = sharedFolders.Count > 0 && sharedFolders.IsSubsetOf(sources.Select(source => source.Stage.Folder));
            return new GamePrefab(title, hash, sources, isShared, meshes.Find(hash, title, sources));
        }
    }

    private static bool IsModel(string name) => name.EndsWith(ModelExtension, StringComparison.OrdinalIgnoreCase);

    private static string GetTitle(uint hash, IReadOnlyList<GamePrefabSource> sources)
    {
        var names = sources.Select(source => Path.GetFileNameWithoutExtension(source.Path.FileName)).ToArray();
        return names.FirstOrDefault(name => !Utils.String.IsHashName(name, out _))
               ?? (DictionaryFile.TryGetLookupName(hash, out var known) ? known : names[0]);
    }
}
