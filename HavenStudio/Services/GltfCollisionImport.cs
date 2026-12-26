using System;
using System.Collections.Generic;
using System.IO;
using HavenStudio.Formats.Geo;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Services;

/// <summary>What is taken from a glTF file. The settings file keeps these as numbers, so new ones go at the end.</summary>
public enum CollisionImportKind
{
    /// <summary>Where the corners are.</summary>
    Positions,
    /// <summary>Also new and deleted faces.</summary>
    Mesh,
    /// <summary>All collision and the markers.</summary>
    Everything
}

/// <summary>A glTF file that collision was imported from.</summary>
/// <param name="Modified">What the file was like then, to see whether it changed since.</param>
public sealed record CollisionSource(string File, CollisionImportKind Kind, DateTime Modified, long Length)
{
    /// <summary>Describes a file before it is read, so that a change during the import is noticed, too.</summary>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    public static CollisionSource Of(string file, CollisionImportKind kind)
    {
        var info = new FileInfo(file);
        return new CollisionSource(info.FullName, kind, info.LastWriteTimeUtc, info.Length);
    }
}

/// <param name="Text">What was done, for the user.</param>
/// <param name="Notice">What changed besides the GEOM.</param>
internal sealed record GltfCollisionImport(
    IReadOnlyList<WorkspaceChange> Changes, string Text, string? Notice, IReadOnlyList<string> Warnings)
{
    /// <summary>Works out how a glTF file changes the collision of a stage, without writing anything.</summary>
    /// <param name="path">The GEOM file in the stage.</param>
    /// <param name="data">What it contains, with the edits that are not saved yet.</param>
    public static GltfCollisionImport Prepare(
        IWorkspaceCatalog stage, WorkspacePath path, byte[] data, string gltf, CollisionImportKind kind)
    {
        using var stream = new MemoryStream(data, writable: false);
        var geometry = new GeomFile(stream, stage.Endianness);
        switch (kind)
        {
            case CollisionImportKind.Positions:
                var moved = GeomMeshExchange.ImportPositions(geometry, gltf);
                return new GltfCollisionImport(
                    [Save()], $"Updated {moved.UpdatedVertices} GEOM vertices.", null, moved.Warnings);
            case CollisionImportKind.Mesh:
                var reshaped = GeomMeshExchange.ImportTopology(geometry, gltf);
                return new GltfCollisionImport(
                    [Save()],
                    $"Rebuilt {reshaped.UpdatedBlocks} GEOM blocks from {reshaped.Triangles} triangles.",
                    null,
                    reshaped.Warnings);
            default:
                var groups = geometry.GeomGroups.Count;
                var (summary, markers, compiled) = GeomMeshExchange.BuildMap(geometry, gltf, stage.Endianness);
                var volumes = StageVolumes.UpdateForOneGroup(stage, groups);
                return new GltfCollisionImport(
                    [new WorkspaceChange(path, compiled), .. volumes.Changes],
                    $"Replaced all collision with {summary.Triangles} triangles in {summary.Blocks} blocks and placed " +
                    $"{markers} markers. Other markers are where they were.",
                    volumes.Notice,
                    volumes.Warning == null ? summary.Warnings : [volumes.Warning, .. summary.Warnings]);
        }

        WorkspaceChange Save()
        {
            using var compiled = new MemoryStream();
            geometry.Save(compiled, stage.Endianness);
            return new WorkspaceChange(path, compiled.ToArray());
        }
    }
}
