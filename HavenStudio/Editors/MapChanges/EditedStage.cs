using System.Collections.Generic;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Editors.MapCheck;
using HavenStudio.Formats.Gcl;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.MapChanges;

/// <summary>A light file as it is now.</summary>
internal sealed record LightDocument(WorkspacePath Path, LightFile Lights);

/// <summary>
/// The open stage at one moment, for a comparison in the background. Everything that a click leads to is still the one
/// on the map.
/// </summary>
internal sealed class EditedStage
{
    /// <summary>The files with edits that only their editor has so far.</summary>
    private readonly Dictionary<WorkspacePath, byte[]> _edited = [];

    /// <summary>Needs the thread of the editors.</summary>
    /// <param name="map">Was just taken.</param>
    public EditedStage(MainWindowViewModel editors, MapSnapshot map)
    {
        var script = editors.GcxEditor;
        var collision = editors.CollisionEditor;
        var navigation = editors.MapEditor.NavigationEditor;
        Map = map;
        Names = GclLanguageStore.Current.Names;
        IsMgs3 = SettingsStore.Current.IsMgs3;

        Script = script.HasDocument ? script.GcxWorkspacePath : null;
        Geometry = collision.HasGeomLoaded ? collision.GeomWorkspacePath : null;
        Navigation = navigation.ZonDocument?.Path;
        Objects = ObjectItem.ReadAll(script.Placements);
        ModelsOnMarkers = FindModelsOnMarkers(script.Placements);
        Effects = EffectItem.ReadAll(collision.Effects.Select(effect => effect.Effect));
        Lights = editors.MapEditor.LightDocuments
            .Select(light => new LightDocument(light.Path, LightFile.Read(light.Document)))
            .ToArray();

        Keep(Script, script.IsDirty ? map.ScriptBytes : null);
        Keep(Geometry, collision.IsDirty ? map.GeometryBytes : null);
        Keep(Navigation, navigation.ZonDocument is { IsDirty: true } zon ? zon.Snapshot() : null);
        Keep(navigation.Nv2Document?.Path, navigation.Nv2Document is { IsDirty: true } nv2 ? nv2.Snapshot() : null);
        foreach (var light in editors.MapEditor.LightDocuments)
        {
            Keep(light.Path, light.IsDirty ? light.Document.ToArray() : null);
        }

        void Keep(WorkspacePath? path, byte[]? bytes)
        {
            if (path != null && bytes != null)
            {
                _edited[path] = bytes;
            }
        }
    }

    public MapSnapshot Map { get; }
    public GclNames Names { get; }
    public bool IsMgs3 { get; }

    /// <summary>Null when none is open.</summary>
    public WorkspacePath? Script { get; }
    public WorkspacePath? Geometry { get; }
    public WorkspacePath? Navigation { get; }
    public IReadOnlyList<ObjectItem> Objects { get; }
    public IReadOnlyList<EffectItem> Effects { get; }
    /// <summary>The names of markers with the models of the objects that stand on them.</summary>
    public IReadOnlyList<(uint Marker, uint Model)> ModelsOnMarkers { get; }
    public IReadOnlyList<LightDocument> Lights { get; }

    public bool HasEdits(WorkspaceFile file) => file.Revision != 0 || _edited.ContainsKey(file.Path);

    public static IReadOnlyList<(uint Marker, uint Model)> FindModelsOnMarkers(IEnumerable<PlacedModelReference> objects) => objects
        .Where(placement => placement is { SourceEffect: not null, ModelHash: not 0 })
        .Select(placement => (unchecked((uint)placement.SourceEffect!.Name), placement.ModelHash))
        .Distinct()
        .ToArray();

    public byte[] Read(WorkspacePath path) => _edited.GetValueOrDefault(path) ?? Map.Files.ReadAllBytes(path);
}
