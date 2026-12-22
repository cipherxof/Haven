using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Mcp;

/// <summary>A stage in the editors of Haven.</summary>
public sealed class OpenStage : IDisposable
{
    public OpenStage(MainWindowViewModel editors, StageIds ids)
    {
        Editors = editors;
        Files = editors.Workspace!;
        Ids = ids;
        Script.PlacementsReplaced += Objects.Clear;
    }

    public MainWindowViewModel Editors { get; }
    public IWorkspaceCatalog Files { get; }
    public string Name => Path.GetFileName(Files.RootPath);

    /// <summary>False when the user of the window opened another stage since.</summary>
    public bool IsOpen => ReferenceEquals(Editors.Workspace, Files);

    public SceneHost Scene => Editors.SceneHost;
    public GcxEditorViewModel Script => Editors.GcxEditor;
    public CollisionEditorViewModel Collision => Editors.CollisionEditor;
    public MapEditorViewModel Map => Editors.MapEditor;
    public WorkspacePath? ScriptPath => Script.GcxWorkspacePath;
    public WorkspacePath? GeometryPath => Collision.GeomWorkspacePath;

    public StageIds Ids { get; }
    public IdMap<PlacedModelReference> Objects => Ids.Objects;
    public IdMap<GeoEffect> Markers => Ids.Markers;

    /// <summary>Whether Haven copies the files of the stage before their first change.</summary>
    public bool AreOriginalsKept =>
        Editors.Library.Originals?.Covers(Files.RootPath) == true;

    /// <summary>The files of the stage that Haven has an original of.</summary>
    public IReadOnlySet<string> GetFilesWithOriginal() => Files.Folders
        .SelectMany(folder => Editors.Library.Originals?.GetChangedFiles(folder) ?? [])
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>The files that are open in an editor and have edits there.</summary>
    public IReadOnlyList<WorkspacePath> GetEditedDocuments()
    {
        var navigation = Map.NavigationEditor;
        WorkspacePath?[] edited =
        [
            Script.IsDirty ? ScriptPath : null,
            Collision.IsDirty ? GeometryPath : null,
            .. Map.LightDocuments.Where(light => light.IsDirty).Select(light => light.Path),
            navigation.ZonDocument is { IsDirty: true } zon ? zon.Path : null,
            navigation.Nv2Document is { IsDirty: true } nv2 ? nv2.Path : null
        ];
        return edited.OfType<WorkspacePath>().ToArray();
    }

    /// <summary>The contents of a file with all edits, also those that only an editor has.</summary>
    public byte[] Read(WorkspacePath path)
    {
        if (path == ScriptPath && Script.IsDirty)
        {
            return Script.CopyDocument();
        }
        if (path == GeometryPath && Collision.IsDirty)
        {
            return Collision.CopyDocument();
        }
        if (Map.LightDocuments.FirstOrDefault(light => light.Path == path) is { IsDirty: true } lights)
        {
            return lights.Document.ToArray();
        }
        return path == Map.NavigationEditor.ZonDocument?.Path ? Map.NavigationEditor.ZonDocument.Snapshot()
            : path == Map.NavigationEditor.Nv2Document?.Path ? Map.NavigationEditor.Nv2Document.Snapshot()
            : Files.ReadAllBytes(path);
    }

    /// <summary>Waits for the models that an edit loads in the background.</summary>
    public async Task WaitUntilLoadedAsync()
    {
        while (Script.IsBusy)
        {
            await Task.Delay(5);
        }
    }

    /// <summary>Runs an edit as one undo step. An edit that fails halfway is taken back.</summary>
    public async Task EditAsync(string description, Func<Task> edit)
    {
        // The agent asked for this while the other stage was open.
        if (!IsOpen)
        {
            throw new ToolException($"The user opened another stage instead of {Name}. Nothing was changed.");
        }
        Map.DismissNotice();
        try
        {
            using var group = Map.GroupEdits(description);
            await edit();
            group.Complete();
        }
        catch
        {
            // It would tell the user of the window about something that was taken back.
            Map.DismissNotice();
            throw;
        }
        finally
        {
            await WaitUntilLoadedAsync();
        }
    }

    /// <summary>What Haven shows over the map now.</summary>
    public string? Notice => Map.HasNotice ? Map.Notice : null;

    /// <summary>The object as the map shows it. Null when its model could not be loaded.</summary>
    public PlacementEntity? FindEntity(PlacedModelReference placement) =>
        Map.Outline.Single(group => group.Layer == OutlineLayer.Placements).Children
            .OfType<PlacementEntity>()
            .FirstOrDefault(entity => ReferenceEquals(entity.Placement, placement));

    /// <summary>
    /// Changes files of the stage. Editors that have one of them open read it again, which clears the undo history and
    /// all numbers. Otherwise the change can be undone.
    /// </summary>
    /// <param name="discardEdits">Loses edits that the editors have of the files.</param>
    /// <returns>Whether the change can be undone.</returns>
    public async Task<bool> ChangeFilesAsync(
        string description, IReadOnlyList<WorkspaceChange> changes, bool discardEdits = false)
    {
        if (!IsOpen)
        {
            throw new ToolException($"The user opened another stage instead of {Name}. Nothing was changed.");
        }
        var hasScript = IsChanged(ScriptPath) || (ScriptPath == null && IsAdded(".gcx"));
        var hasGeometry = IsChanged(GeometryPath) || (GeometryPath == null && IsAdded(".geom"));
        var hasLights = Map.LightDocuments.Any(light => IsChanged(light.Path)) || IsAdded(".lt2", ".lt3");
        // Navigation is looked for again with every GEOM.
        var hasNavigation = hasGeometry || IsAdded(".zon", ".nv2") ||
                            IsChanged(Map.NavigationEditor.ZonDocument?.Path) || IsChanged(Map.NavigationEditor.Nv2Document?.Path);
        if (!discardEdits)
        {
            string?[] edited =
            [
                hasScript && Script.IsDirty ? ScriptPath!.FileName : null,
                hasGeometry && Collision.IsDirty ? GeometryPath!.FileName : null,
                .. hasLights ? Map.LightDocuments.Where(light => light.IsDirty).Select(light => light.Path.FileName) : [],
                hasNavigation && Map.HasUnsavedNavigation ? "the navigation" : null
            ];
            if (edited.OfType<string>().ToArray() is { Length: > 0 } names)
            {
                throw new ToolException(
                    $"Edits of {string.Join(", ", names)} are not saved yet and would be lost. Nothing was changed. Use save_stage first, or undo.");
            }
        }

        var stem = Path.GetFileNameWithoutExtension((GeometryPath ?? ScriptPath)?.FileName);
        await Map.EditFilesAsync(description, changes);
        await WaitUntilLoadedAsync();
        if (hasNavigation && discardEdits)
        {
            Map.NavigationEditor.Discard();
        }
        if (hasGeometry && Find(GeometryPath, ".geom") is { } geometry)
        {
            await Editors.LoadGeomFromWorkspacePathAsync(geometry);
        }
        if (hasScript && Find(ScriptPath, ".gcx") is { } script)
        {
            await Editors.LoadGcxFromWorkspacePathAsync(script);
        }
        if (hasLights)
        {
            await Map.DiscoverLightsAsync(Files, stem);
        }
        if (hasNavigation && !hasGeometry)
        {
            await Map.DiscoverNavigationAsync(Files, stem, anchor: GeometryPath ?? ScriptPath);
        }
        await WaitUntilLoadedAsync();
        var isReloaded = hasGeometry || hasScript || hasLights || hasNavigation;
        if (isReloaded)
        {
            // Some editors only forget their own steps.
            Map.ForgetEdits();
        }
        return !isReloaded;

        bool IsChanged(WorkspacePath? path) => path != null && changes.Any(change =>
            change.Path == path || (!change.Path.IsArchiveEntry && change.Path.PhysicalPath == path.PhysicalPath));

        // A new archive can have everything.
        bool IsAdded(params string[] extensions) => changes.Any(change =>
            change.Data != null && extensions.Append(".dar").Append(".qar").Contains(change.Path.Extension) &&
            !Files.Snapshot!.TryGetFile(change.Path, out _));

        WorkspacePath? Find(WorkspacePath? path, string extension) =>
            path ?? Files.Snapshot!.WithExtension(extension).FirstOrDefault()?.Path;
    }

    public async Task SaveAsync()
    {
        (WorkspacePath? Path, byte[]? Hash)[] documents =
        [
            Script.IsDirty ? (ScriptPath, Script.SavedHash) : default,
            Collision.IsDirty ? (GeometryPath, Collision.SavedHash) : default,
            .. Map.LightDocuments
                .Where(light => light.IsDirty)
                .Select(light => (light.Path, SHA256.HashData(light.OriginalBytes)))
        ];
        foreach (var (path, hash) in documents)
        {
            if (path != null && !await Task.Run(() => IsOnDisk(path, hash)))
            {
                throw new ToolException(
                    $"{path.FileName} was changed by another program since it was opened. Saving would overwrite that. Nothing was saved. Ask the user which version to keep.");
            }
        }
        try
        {
            await Map.SaveAsync();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new ToolException(exception.Message);
        }
        finally
        {
            Editors.RefreshUnsaved();
        }
    }

    private bool IsOnDisk(WorkspacePath path, byte[]? hash)
    {
        Files.InvalidateArchive(path.PhysicalPath);
        using var stream = Files.OpenRead(path);
        return SHA256.HashData(stream).AsSpan().SequenceEqual(hash);
    }

    public void Dispose() => Script.PlacementsReplaced -= Objects.Clear;
}
