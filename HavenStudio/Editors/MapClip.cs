using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Extensions;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using HavenStudio.Services.Workspace;
using OpenTK.Mathematics;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>What was copied on the map. It stays usable when another stage is opened.</summary>
public sealed class MapClip
{
    public required string StageFolder { get; init; }
    public required IReadOnlyList<CopiedObject> Objects { get; init; }
    public required IReadOnlyList<CopiedEffect> Effects { get; init; }
    public required IReadOnlyList<CopiedLightGroup> LightGroups { get; init; }

    /// <summary>The point that a paste puts where the pointer is. Null when nothing in here has a place.</summary>
    public required Vector3? Anchor { get; init; }

    public int Count => Objects.Count + Effects.Count + LightGroups.Sum(group => group.Lights.Count);

    /// <summary>The script that the commands of the objects belong to.</summary>
    public required Gcx? Document { get; init; }

    /// <summary>The GEOM with the collision meshes of the objects.</summary>
    public required GeomFile? Geometry { get; init; }

    /// <summary>The files of the stage, with the models of the objects.</summary>
    public required IWorkspaceCatalog? Files { get; init; }

    /// <summary>The things that were copied, to find them again while their stage is open.</summary>
    public required IReadOnlyList<object> Originals { get; init; }

    /// <summary>Takes collision meshes out of the GEOM. Those that cannot be used in another one are left out.</summary>
    /// <param name="endianness">The byte order of the GEOM that gets them.</param>
    public IReadOnlyDictionary<uint, GeoReferenceMesh> ReadMeshes(IReadOnlyCollection<uint> hashes, Endianness endianness)
    {
        var meshes = new Dictionary<uint, GeoReferenceMesh>();
        if (hashes.Count == 0 || Geometry is not { } geometry || geometry.Reader.Endianness != endianness)
        {
            return meshes;
        }
        using var stream = new MemoryStream();
        geometry.Save(stream, endianness);
        foreach (var hash in hashes)
        {
            stream.Position = 0;
            try
            {
                if (GeomFile.ReadReferenceMesh(stream, endianness, hash) is { } mesh)
                {
                    meshes[hash] = mesh;
                }
            }
            catch (InvalidDataException exception)
            {
                Log.Warning(exception, "[Map] Collision mesh 0x{Hash:X6} cannot be copied.", hash);
            }
        }
        return meshes;
    }
}

/// <param name="Command">The bytes of its command. Null when it cannot stand alone, for example in a loop.</param>
/// <param name="Script">The script that has the command.</param>
/// <param name="HasOnlyPlace">Whether the command says nothing more than what the other values here say.</param>
/// <param name="Shape">What the static collision has for the object, in the space of the object.</param>
public sealed record CopiedObject(
    uint ModelHash,
    string Title,
    Vector3 Position,
    Vector3? Rotation,
    uint? CollisionHash,
    byte[]? Command,
    string? Script,
    bool HasOnlyPlace,
    GeoShape? Shape = null);

/// <param name="ParentName">The group of effects that it was in.</param>
/// <param name="Endianness">The byte order of the data.</param>
public sealed record CopiedEffect(CopiedEffectRecord Root, uint? ParentName, Endianness Endianness);

/// <param name="Data">The bytes as they are in the file. Null for an effect that was never saved.</param>
public sealed record CopiedEffectRecord(
    int Name,
    int Index,
    Vector4 Position,
    Vector3 Rotation,
    byte[]? Data,
    IReadOnlyList<CopiedEffectRecord> Children);

/// <summary>The copied lights of one group.</summary>
public sealed record CopiedLightGroup(
    uint Type,
    uint Pad,
    Vector4 BoundsMin,
    Vector4 BoundsMax,
    LitVariant Variant,
    bool IsBigEndian,
    IReadOnlyList<LitLight> Lights);
