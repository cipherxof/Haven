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
/// <param name="Sources">The stages that have it.</param>
public sealed record GamePrefab(string Title, uint Hash, IReadOnlyList<GamePrefabSource> Sources)
{
    private const string ModelExtension = ".mdn";

    public static IReadOnlyList<GamePrefab> FindAll(GameIndex index)
    {
        var stages = index.Stages.ToDictionary(stage => stage.Folder, StringComparer.Ordinal);
        var models = new Dictionary<uint, List<GamePrefabSource>>();
        foreach (var file in index.Files)
        {
            var path = Path.Combine(index.Root, file.Path);
            if (file.Entries == null && !IsModel(file.Path) || FindStage(path) is not { } stage)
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
        return models
            .Select(pair => new GamePrefab(
                GetTitle(pair.Key, pair.Value),
                pair.Key,
                pair.Value.DistinctBy(source => source.Stage.Folder).ToArray()))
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

        GameStage? FindStage(string path)
        {
            for (var folder = Path.GetDirectoryName(path); folder?.Length >= index.Root.Length; folder = Path.GetDirectoryName(folder))
            {
                if (stages.TryGetValue(folder, out var stage))
                {
                    return stage;
                }
            }
            return null;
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
