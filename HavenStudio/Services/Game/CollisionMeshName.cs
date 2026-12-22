using System;
using System.Collections.Generic;

namespace HavenStudio.Services.Game;

/// <summary>
/// A collision mesh is named after its model, behind a prefix that every mesh has. The text of the prefix is not
/// known, only its hash, which is enough to continue with the name.
/// </summary>
public static class CollisionMeshName
{
    private const uint Prefix = 0x22C5DF;
    private const uint Mask = 0xFFFFFF;
    private const string SkeletonEnding = "_sk";
    /// <summary>What an ending of ten characters adds that some meshes have instead of "_sk".</summary>
    private const uint OtherEnding = 0x11C639;

    /// <summary>The hashes that the mesh of a model can have, most common first. Most models have no mesh.</summary>
    public static IEnumerable<uint> GetCandidates(string model)
    {
        ArgumentNullException.ThrowIfNull(model);
        yield return Utils.String.HashString(model, Prefix);
        if (!model.EndsWith(SkeletonEnding, StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }
        var hash = Utils.String.HashString(model[..^SkeletonEnding.Length], Prefix);
        yield return hash;
        // Ten characters turn the hash by 50 bits, which is 2 more than two full turns. A carry can get lost here.
        var other = (((hash << 2) | (hash >> 22)) + OtherEnding) & Mask;
        yield return other;
        yield return (other + 1) & Mask;
    }
}
