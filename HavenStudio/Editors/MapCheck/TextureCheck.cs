using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HavenStudio.Formats.Mdn;
using HavenStudio.Formats.Txn;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.MapCheck;

/// <summary>
/// Whether the models that the script uses have their textures. Other models of a stage can lack some: the maps of the
/// game have a few weapons like that.
/// </summary>
public sealed class TextureCheck : IMapCheck
{
    public string Name => "Textures";

    public MapCheckResult Run(MapSnapshot map, CancellationToken cancellationToken)
    {
        if (!map.IsOnline)
        {
            return MapCheckResult.NotRun("It is only known for Metal Gear Online 2 where the game looks for textures.");
        }
        if (map.Shared == null)
        {
            return MapCheckResult.NotRun("Choose the game folder in Preferences to find the textures that all stages share.");
        }
        var known = FindTextures(map.Files, map.Listing, cancellationToken);
        if (map.Shared is { Snapshot: { } sharedListing } shared)
        {
            known.UnionWith(FindTextures(shared, sharedListing, cancellationToken));
        }

        var findings = new List<MapFinding>();
        foreach (var hash in map.Objects.SelectMany(placed => placed.Models).Concat(map.StageModels).Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = map.OpenModel(hash);
            if (stream == null)
            {
                continue;
            }
            var textures = MdnFile.Read(stream).Textures.Select(texture => unchecked((uint)texture.NameHash)).Distinct().ToArray();
            var missing = textures.Count(texture => !known.Contains(texture));
            if (missing > 0)
            {
                findings.Add(new MapFinding(
                    FindingSeverity.Warning,
                    $"The stage lacks {missing} of the {textures.Length} textures of {map.NameModel(hash)}, so parts of the model look wrong.",
                    map.FindModel(hash)));
            }
        }
        return new MapCheckResult(findings);
    }

    private static HashSet<uint> FindTextures(
        IWorkspaceCatalog files, WorkspaceSnapshot listing, CancellationToken cancellationToken)
    {
        var textures = new HashSet<uint>();
        foreach (var file in listing.WithExtension(".txn"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = files.OpenRead(file.Path);
            textures.UnionWith(new TxnFile(stream, files.Endianness).ImageInfo.Select(image => image.TexId));
        }
        return textures;
    }
}
