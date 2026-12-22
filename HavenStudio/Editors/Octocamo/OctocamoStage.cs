using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Octocamo;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio.Editors;

/// <summary>The camo table of the open stage, and what the polygons of its collision look into it with.</summary>
public sealed class OctocamoStage
{
    private readonly Dictionary<GeoBlock, GeoMaterialHeader> _materials = [];

    public OctocamoStage(GeomFile geometry, WorkspacePath tablePath, OctocamoTable table)
    {
        TablePath = tablePath;
        Table = table;
        UsedMaterials = geometry.GroupMaterialData.Values
            .Concat(geometry.BlockMaterialData.Values)
            .Concat(geometry.GeomRefBlockMaterial.Values)
            .SelectMany(header => header.Materials)
            .Where(material => material != 0)
            .ToHashSet();

        foreach (var (group, blocks) in geometry.GeomGroupBlocks)
        {
            foreach (var block in blocks)
            {
                if ((geometry.BlockMaterialData.GetValueOrDefault(block) ??
                     geometry.GroupMaterialData.GetValueOrDefault(group)) is { } header)
                {
                    _materials[block] = header;
                }
            }
        }
        foreach (var blocks in geometry.GeomRefBlocks.Values)
        {
            // A block of a mesh without lists of its own uses those of the block before it.
            GeoMaterialHeader? header = null;
            foreach (var block in blocks)
            {
                header = geometry.BlockMaterialData.GetValueOrDefault(block) ??
                         geometry.GeomRefBlockMaterial.GetValueOrDefault(block) ?? header;
                if (header != null)
                {
                    _materials[block] = header;
                }
            }
        }
    }

    public WorkspacePath TablePath { get; }
    public OctocamoTable Table { get; set; }
    public IReadOnlySet<uint> UsedMaterials { get; }

    /// <summary>
    /// The camo table next to the GEOM. The stages of the game that have one keep it in cache.dar, so that one is
    /// preferred.
    /// </summary>
    public static WorkspacePath? FindTable(IWorkspaceCatalog files, WorkspacePath geometry) =>
        FindBeside(files, geometry, ".octt")
            .OrderByDescending(file => IsArchiveNamed(file.Path, "cache.dar"))
            .FirstOrDefault()?.Path;

    /// <summary>
    /// The registry of the stage. Updates of the game add archives such as cache_013000.dar, whose registries are
    /// longer than the one of the first release.
    /// </summary>
    public static WorkspacePath? FindRegistry(IWorkspaceCatalog files, WorkspacePath geometry) =>
        FindBeside(files, geometry, ".octl").MaxBy(file => file.Length)?.Path;

    /// <summary>The material and colour lists that the polygons of a block choose from.</summary>
    public GeoMaterialHeader? GetLists(GeoBlock block) => _materials.GetValueOrDefault(block);

    /// <summary>The material and colour of a polygon. 0 when it has none.</summary>
    public (uint Material, uint Colour) Resolve(CollisionGeoPrimViewModel polygon)
    {
        if (polygon.Poly == null || polygon.ParentPrim.ParentBlock is not { } block ||
            GetLists(block.Block) is not { } lists)
        {
            return default;
        }
        var (material, colour) = GeoSurface.Unpack(polygon.Poly.Attribute);
        return (material < lists.Materials.Count ? lists.Materials[material] : 0,
            colour < lists.Colors.Count ? lists.Colors[colour] : 0);
    }

    /// <summary>Only what the player touches can be copied.</summary>
    public static bool CanBeSampled(CollisionGeoPrimViewModel polygon) =>
        polygon.Poly != null && (polygon.ParentPrim.Prim.Attribute & GeoCollisionAttributes.Player) != 0;

    /// <summary>
    /// Blocks can share their polygons in the file. Polygons with the same key are one polygon there.
    /// </summary>
    public static (object, int) GetStorageKey(CollisionGeoPrimViewModel polygon)
    {
        var prim = polygon.ParentPrim.Prim;
        // Polygons that were never read from a file have no offset.
        return (prim.Offset > 0 ? prim.Offset : prim, polygon.ParentPrim.Children.IndexOf(polygon));
    }

    public static string GetName(uint hash)
    {
        var name = DictionaryFile.GetHashString(hash);
        return string.IsNullOrWhiteSpace(name) ? $"0x{hash:X6}" : name;
    }

    /// <summary>The files of one kind in the folder of the GEOM, loose or in a cache archive.</summary>
    private static IEnumerable<WorkspaceFile> FindBeside(
        IWorkspaceCatalog files, WorkspacePath geometry, string extension)
    {
        var folder = GetFolder(geometry);
        return files.Snapshot?.WithExtension(extension).Where(file =>
            string.Equals(GetFolder(file.Path), folder, StringComparison.Ordinal) &&
            (!file.Path.IsArchiveEntry || Path.GetFileName(file.Path.PhysicalPath)
                .StartsWith("cache", StringComparison.OrdinalIgnoreCase))) ?? [];

        static string? GetFolder(WorkspacePath path) => Path.GetDirectoryName(StageFolders.ToReleased(path.PhysicalPath));
    }

    private static bool IsArchiveNamed(WorkspacePath path, string name) =>
        path.IsArchiveEntry && Path.GetFileName(path.PhysicalPath).Equals(name, StringComparison.OrdinalIgnoreCase);
}
