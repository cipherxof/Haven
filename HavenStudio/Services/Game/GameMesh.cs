using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HavenStudio.Services.Game;

/// <param name="Path">The GEOM that has the mesh.</param>
public sealed record GameMeshSource(GameStage Stage, string Path);

/// <summary>The collision mesh of a model.</summary>
/// <param name="Hash">The number that scripts use for the mesh.</param>
/// <param name="Sources">Where it can be copied from. Stages that also have the model come first.</param>
public sealed record GameMesh(uint Hash, IReadOnlyList<GameMeshSource> Sources)
{
    /// <summary>Names meshes after their models. Several models can use one mesh, so its own model goes first.</summary>
    public static IReadOnlyDictionary<uint, string> GetNames(IReadOnlyList<GamePrefab> prefabs)
    {
        ArgumentNullException.ThrowIfNull(prefabs);
        var names = new Dictionary<uint, string>();
        var used = prefabs.Where(prefab => prefab.Mesh != null).ToArray();
        foreach (var prefab in used.Where(prefab => CollisionMeshName.GetCandidates(prefab.Title).Contains(prefab.Mesh!.Hash)))
        {
            names.TryAdd(prefab.Mesh!.Hash, prefab.Title);
        }
        foreach (var prefab in used)
        {
            names.TryAdd(prefab.Mesh!.Hash, prefab.Title);
        }
        return names;
    }
}

/// <summary>
/// Finds the collision meshes of models. Scripts that place a model name its mesh. For other models the name decides,
/// but only if a stage has both, because hashes of unrelated names can be equal.
/// </summary>
internal sealed class GameMeshFinder
{
    private readonly Dictionary<uint, List<GameMeshSource>> _sources = [];
    private readonly Dictionary<string, HashSet<uint>> _meshesByStage = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, Dictionary<uint, int>> _placed = [];

    public GameMeshFinder(GameIndex index)
    {
        foreach (var file in index.Files.Where(file => file.Meshes?.Count > 0 && index.IsUsed(file)))
        {
            var path = Path.Combine(index.Root, file.Path);
            if (index.FindStage(path) is not { } stage)
            {
                continue;
            }
            if (!_meshesByStage.TryGetValue(stage.Folder, out var meshes))
            {
                _meshesByStage[stage.Folder] = meshes = [];
            }
            foreach (var hash in file.Meshes!.Distinct())
            {
                meshes.Add(hash);
                if (!_sources.TryGetValue(hash, out var sources))
                {
                    _sources[hash] = sources = [];
                }
                sources.Add(new GameMeshSource(stage, path));
            }
        }
        foreach (var file in index.Files.Where(file => file.PlacedMeshes?.Count > 0 && index.IsUsed(file)))
        {
            foreach (var placed in file.PlacedMeshes!.Where(placed => _sources.ContainsKey(placed.Mesh)))
            {
                if (!_placed.TryGetValue(placed.Model, out var counts))
                {
                    _placed[placed.Model] = counts = [];
                }
                counts[placed.Mesh] = counts.GetValueOrDefault(placed.Mesh) + placed.Count;
            }
        }
    }

    public GameMesh? Find(uint model, string name, IReadOnlyList<GamePrefabSource> sources)
    {
        var folders = sources.Select(source => source.Stage.Folder).ToHashSet(StringComparer.Ordinal);
        uint? hash = _placed.TryGetValue(model, out var counts)
            ? counts.OrderByDescending(count => count.Value).ThenBy(count => count.Key).First().Key
            : CollisionMeshName.GetCandidates(name)
                .Where(candidate => folders.Any(folder =>
                    _meshesByStage.TryGetValue(folder, out var meshes) && meshes.Contains(candidate)))
                .Select(candidate => (uint?)candidate)
                .FirstOrDefault();
        return hash is { } found
            ? new GameMesh(found, _sources[found].OrderByDescending(source => folders.Contains(source.Stage.Folder)).ToArray())
            : null;
    }
}
