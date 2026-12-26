using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcx;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using HavenStudio.Formats.Zon;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors.MapCheck;

/// <param name="Marker">The marker on the map, only to lead there. It can change at any time.</param>
/// <param name="Position">Null for folders and other markers without one.</param>
public sealed record MarkerCopy(GeoEffect Marker, uint Hash, string Name, Vector3? Position);

/// <param name="Placement">The object on the map, only to lead there.</param>
/// <param name="Collision">The collision mesh that the object refers to, if any.</param>
public sealed record ObjectCopy(
    PlacedModelReference Placement, IReadOnlyList<uint> Models, Vector3? Position, Vector3? Rotation, uint? Collision)
{
    public uint Model => Models[0];
    public ObjectTarget Target => new(Placement, Model, Position);
}

/// <param name="Lights">The file on the map, only to lead to its lights.</param>
public sealed record LightFileCopy(string Name, LitFile Lights, LitFile Copy);

/// <summary>
/// The open stage at one moment, with the edits that are not saved yet. The checks read it in the background, while the
/// user goes on with the map.
/// </summary>
public sealed class MapSnapshot
{
    private readonly Lazy<byte[]?> _scriptBytes;
    private readonly Lazy<byte[]?> _geometryBytes;
    private readonly Lazy<Gcx?> _script;
    private readonly Lazy<GeomFile?> _geometry;
    private readonly Lazy<StageModes?> _modes;
    private readonly Lazy<IReadOnlyDictionary<uint, WorkspacePath>> _modelFiles;
    private readonly Lazy<IReadOnlyDictionary<uint, WorkspacePath>> _sharedModelFiles;

    private MapSnapshot(MainWindowViewModel editors, IWorkspaceCatalog files, IWorkspaceCatalog? shared)
    {
        var script = editors.GcxEditor;
        var collision = editors.CollisionEditor;
        var map = editors.MapEditor;
        Files = files;
        Listing = files.Snapshot!;
        Shared = shared;
        IsOnline = SettingsStore.Current.SelectedGame is GameType.MetalGearOnline2 or GameType.MetalGearArcade;
        ModeNames = map.GameModes
            .Where(option => option.Mode != null)
            .ToDictionary(option => option.Mode!.Value, option => option.Name);
        PendingText = script.Text.HasPendingEdits ? script.Text.ApplyError : null;

        // Copying a file with edits takes a moment, so the others are read in the background.
        _scriptBytes = ReadLater(script.HasDocument ? script.GcxWorkspacePath : null, script.IsDirty, script.CopyDocument);
        _script = new(() => ScriptBytes is { } bytes ? GcxFile.Read(new MemoryStream(bytes)) : null);
        _geometryBytes = ReadLater(
            collision.HasGeomLoaded ? collision.GeomWorkspacePath : null, collision.IsDirty, collision.CopyDocument);
        _geometry = new(() => GeometryBytes is { } bytes ? new GeomFile(new MemoryStream(bytes), files.Endianness) : null);
        var hasModes = StageModes.IsAskedFor(script.StageScript);
        _modes = new(() => hasModes && Script is { } document
            ? StageModes.Read(document, GclLanguageStore.Current.Names)
            : null);
        _modelFiles = new(() => ProjectModelLoader.BuildPathLookup(Listing));
        _sharedModelFiles = new(() => shared?.Snapshot is { } listing
            ? ProjectModelLoader.BuildPathLookup(listing)
            : new Dictionary<uint, WorkspacePath>());

        Markers = !collision.HasGeomLoaded
            ? null
            : TreeTraversal.Flatten(collision.Effects, effect => effect.Children)
                .Select(effect => new MarkerCopy(
                    effect.Effect,
                    unchecked((uint)effect.Effect.Name),
                    effect.DisplayName,
                    GeoEffectLayout.GetPositionSlot(effect.Effect.Index) == 0
                        ? null
                        : new Vector3(effect.Effect.X, effect.Effect.Y, effect.Effect.Z)))
                .ToArray();
        Objects = script.Placements
            .Where(placement => placement.ModelHash != 0)
            .Select(placement => new ObjectCopy(
                placement,
                [placement.ModelHash, .. placement.AdditionalModelHashes.Where(hash => hash != 0)],
                placement.Position,
                placement.Rotation,
                placement.CollisionReferenceHash is { } mesh and not 0 ? mesh : null))
            .ToArray();
        StageModels = script.StageScript.StageModels.Select(model => model.Hash).Distinct().ToArray();
        Lights = map.LightDocuments
            .Select(light => new LightFileCopy(light.DisplayName, light.Document, light.Document.Clone()))
            .ToArray();
        Navigation = map.NavigationEditor.ZonDocument?.Document;

        Lazy<byte[]?> ReadLater(WorkspacePath? path, bool isDirty, Func<byte[]> copy) =>
            path == null ? new((byte[]?)null)
            : isDirty ? new(copy())
            : new(() => files.ReadAllBytes(path));
    }

    public IWorkspaceCatalog Files { get; }
    public WorkspaceSnapshot Listing { get; }

    /// <summary>The stage whose files all others can use. Null when the folder of the game is not known.</summary>
    public IWorkspaceCatalog? Shared { get; }

    /// <summary>Whether it is a map of Metal Gear Online 2 or Arcade.</summary>
    public bool IsOnline { get; }

    public IReadOnlyDictionary<GameMode, string> ModeNames { get; }

    /// <summary>
    /// Why edits of the script text are not in <see cref="Script"/>. Empty when nobody applied them yet, and null when
    /// there are none.
    /// </summary>
    public string? PendingText { get; }

    /// <summary>Null when no script is open.</summary>
    public byte[]? ScriptBytes => _scriptBytes.Value;
    public byte[]? GeometryBytes => _geometryBytes.Value;
    public Gcx? Script => _script.Value;
    public GeomFile? Geometry => _geometry.Value;

    /// <summary>Null when the script does not ask for the game mode.</summary>
    public StageModes? Modes => _modes.Value;

    /// <summary>Null when no GEOM is open.</summary>
    public IReadOnlyList<MarkerCopy>? Markers { get; }
    public IReadOnlyList<ObjectCopy> Objects { get; }

    /// <summary>The models that the script loads for the whole stage.</summary>
    public IReadOnlyList<uint> StageModels { get; }
    public IReadOnlyList<LightFileCopy> Lights { get; }
    public ZonFile? Navigation { get; }

    /// <summary>Copies the open stage, once everything of it is loaded. Needs the thread of the editors.</summary>
    /// <returns>Null when no stage is open.</returns>
    public static async Task<MapSnapshot?> TakeAsync(
        MainWindowViewModel editors, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(editors);
        var shared = await editors.Library.OpenSharedAsync(
            Extensions.EndianBinaryReader.DefaultEndianness, cancellationToken);
        while (editors.IsLoadingStage || editors.GcxEditor.IsBusy)
        {
            await Task.Delay(20, cancellationToken);
        }
        return editors.Workspace is { Snapshot: not null } files ? new MapSnapshot(editors, files, shared) : null;
    }

    /// <summary>Opens a model of the stage or of the shared one. The files of the stage come first, as in the game.</summary>
    /// <returns>Null when neither has it.</returns>
    public Stream? OpenModel(uint hash) =>
        _modelFiles.Value.TryGetValue(hash, out var path) ? Files.OpenRead(path)
        : _sharedModelFiles.Value.TryGetValue(hash, out path) ? Shared!.OpenRead(path)
        : null;

    public bool HasModel(uint hash) => _modelFiles.Value.ContainsKey(hash) || _sharedModelFiles.Value.ContainsKey(hash);

    public string NameModel(uint hash) =>
        DictionaryFile.TryGetLookupName(hash, out var name) ? name
        : _modelFiles.Value.TryGetValue(hash, out var path) ? Path.GetFileNameWithoutExtension(path.FileName)
        : $"0x{hash:X6}";

    /// <summary>Where a model stands: one of its objects, or the stage itself.</summary>
    /// <returns>Null when it is only known in the game where its objects are.</returns>
    public MapTarget? FindModel(uint hash) =>
        Objects.FirstOrDefault(placed => placed.Position != null && placed.Models.Contains(hash)) is { } found ? found.Target
        : StageModels.Contains(hash) ? new StageModelTarget(hash)
        : null;
}
