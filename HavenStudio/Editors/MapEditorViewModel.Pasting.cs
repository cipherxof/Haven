using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Formats.Gcl;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Copying from one place, or stage, to another.</summary>
public sealed partial class MapEditorViewModel
{
    private const uint PutObject = 0x07A516;

    /// <summary>What a copied object keeps in another script. A marker becomes the place that it stands for.</summary>
    private static readonly HashSet<uint> KeptOptions =
    [
        .. new[] { "model", "pos", "dir", "refcol", "eft", "prop_pos" }.Select(name => GclNames.Hash(name))
    ];

    public bool CanCopySelection => SelectedTogether().Any();

    /// <summary>Takes what is selected into memory. Cameras stay out, because they are a list in the script.</summary>
    public MapClip? CopySelected()
    {
        var selected = SelectedTogether().ToArray();
        if (selected.Length == 0)
        {
            return null;
        }
        return new MapClip
        {
            StageFolder = _gcxEditor.StageFolder,
            Document = _gcxEditor.Document,
            Geometry = _collisionEditor.GeomFile,
            Files = Files,
            Originals = selected.Select(KeyOf).ToArray(),
            Anchor = GetAnchor(selected),
            Objects = selected.OfType<PlacementEntity>()
                .Select(entity => CopyObject(entity) is { } copy ? copy with { Shape = GetShape(entity.Placement) } : null)
                .OfType<CopiedObject>().ToArray(),
            Effects = selected.OfType<EffectEntity>()
                .Where(effect => !HasParentIn(effect.Effect, selected))
                .Select(effect => _collisionEditor.CopyEffect(effect.Effect))
                .OfType<CopiedEffect>().ToArray(),
            LightGroups = selected.OfType<LightEntity>()
                .Where(light => light is { Group: not null, Light: not (null or LitRawLight) })
                .GroupBy(light => light.Group!)
                .Select(group => new CopiedLightGroup(
                    group.Key.Type,
                    group.Key.Pad,
                    group.Key.BoundsMin,
                    group.Key.BoundsMax,
                    group.First().Session.Document.Variant,
                    group.First().Session.Document.BigEndian,
                    group.Select(light => light.Light!.Clone()).ToArray()))
                .ToArray()
        };
    }

    private static CopiedObject? CopyObject(PlacementEntity entity)
    {
        var placement = entity.Placement;
        if (placement.Position is not { } position)
        {
            return null;
        }
        byte[]? command = null;
        var hasOnlyPlace = false;
        if (placement.Binding is { Script.Bytes: { } script, Site: var site })
        {
            var bytes = script.AsSpan(site.CommandOffset, site.CommandLength).ToArray();
            hasOnlyPlace = placement.AdditionalModelHashes.Count == 0 &&
                new GclBytecodeReader(bytes, 0, GclDialect.Mgs4).ReadValue() is
                {
                    Arguments: [{ Value: var kind }, ..],
                    Body: var options
                } && kind == PutObject &&
                options.TrueForAll(option => option.IsEnd || KeptOptions.Contains((uint)option.Value));
            command = site.Editable ? bytes : null;
        }
        return new CopiedObject(
            placement.ModelHash,
            entity.ModelName,
            position,
            placement.Rotation,
            placement.CollisionReferenceHash,
            command,
            placement.Binding?.ScriptName,
            hasOnlyPlace);
    }

    private static bool HasParentIn(CollisionEffectViewModel effect, IEnumerable<MapEntity> entities)
    {
        var effects = entities.OfType<EffectEntity>().Select(entity => entity.Effect).ToHashSet();
        for (var parent = effect.Parent; parent != null; parent = parent.Parent)
        {
            if (effects.Contains(parent))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The middle of the things, at the height of the lowest.</summary>
    private Vector3? GetAnchor(IEnumerable<MapEntity> entities)
    {
        var places = entities.SelectMany(entity => entity switch
        {
            // A group of effects has no place of its own.
            EffectEntity { Effect: var effect } => TreeTraversal.Flatten([effect], child => child.Children)
                .Where(child => GeoEffectLayout.CanRotate(child.Effect))
                .Select(child => new Vector3(child.X, child.Y, child.Z)),
            _ => GetMarkPosition(entity) is { } place ? [place] : []
        }).ToArray();
        if (places.Length == 0)
        {
            return null;
        }
        var min = places.Aggregate(Vector3.ComponentMin);
        var max = places.Aggregate(Vector3.ComponentMax);
        return new Vector3((min.X + max.X) / 2, min.Y, (min.Z + max.Z) / 2);
    }

    /// <summary>Adds what was copied and selects it. One undo takes all of it back.</summary>
    /// <param name="place">Where it goes. Null keeps the places from which it was copied.</param>
    /// <param name="script">
    /// The script that gets objects from another stage. Without one, or when this stage does not have it, the first
    /// script that places objects gets them.
    /// </param>
    /// <param name="files">What this stage needs to show objects from another stage. Can be empty.</param>
    public async Task PasteAsync(
        MapClip clip,
        Vector3? place,
        string? script,
        IReadOnlyList<WorkspaceChange> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(files);
        if (_isDuplicating)
        {
            return;
        }
        CancelManipulation();
        _isDuplicating = true;
        try
        {
            await _gcxEditor.ApplyTextAsync(cancellationToken);
            var originals = clip.Originals.Select(FindEntity).OfType<MapEntity>().ToArray();
            // While all of them are here, the copies can have everything that their commands say.
            if (originals.Length == clip.Originals.Count)
            {
                await DuplicateTogetherAsync(originals, GetPasteDistance(GetAnchor(originals), place, originals.Length), "paste");
            }
            else
            {
                await PasteTogetherAsync(
                    clip, GetPasteDistance(clip.Anchor, place, clip.Count), script, files, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or OverflowException)
        {
            SetManipulationStatus(exception.Message);
        }
        finally
        {
            _isDuplicating = false;
        }
    }

    /// <summary>In steps, a single thing goes to the grid, and several keep how they stand on it.</summary>
    private Vector3 GetPasteDistance(Vector3? anchor, Vector3? place, int count)
    {
        if (anchor is not { } from || place is not { } to)
        {
            return Vector3.Zero;
        }
        var step = IsSnapping ? SnapStep : 1;
        var distance = to - from;
        return count == 1
            ? new Vector3(Round(to.X) - from.X, MathF.Round(to.Y) - from.Y, Round(to.Z) - from.Z)
            : new Vector3(Round(distance.X), MathF.Round(distance.Y), Round(distance.Z));

        float Round(float value) => MathF.Round(value / step) * step;
    }

    private async Task PasteTogetherAsync(
        MapClip clip,
        Vector3 distance,
        string? script,
        IReadOnlyList<WorkspaceChange> files,
        CancellationToken cancellationToken)
    {
        if (files.Count > 0)
        {
            await PrepareForFilesAsync(cancellationToken);
        }
        var missing = FindMissingMeshes(clip);
        var meshes = missing.Length > 0 && _collisionEditor.GeomFile is { } geometry
            ? await Task.Run(() => clip.ReadMeshes(missing, geometry.Reader.Endianness), cancellationToken)
            : new Dictionary<uint, GeoReferenceMesh>();
        var selected = SelectedTogether().Select(KeyOf).ToArray();
        var description = $"paste {(clip.Objects is [var only] && clip.Count == 1 ? only.Title : Count(clip.Count, "item"))}";
        var problems = new List<string>();
        var added = new List<object>();

        using var group = _history.BeginGroup(description);
        // Undo runs from the last step to the first, so everything is as before when this selects it again.
        _history.RecordApplied(description, () => RebindMultiSelection(selected), () => { });
        await AddFilesAsync(description, files, cancellationToken);
        await PasteObjectsAsync(clip, distance, script, meshes, added, problems, cancellationToken);
        PasteEffects(clip, distance, added, problems);
        PasteLights(clip, distance, added, problems);

        if (added.Count == 0)
        {
            group.Dispose();
        }
        else
        {
            RebindMultiSelection(added);
            _history.RecordApplied(description, () => { }, () => RebindMultiSelection(added));
            group.Complete();
        }
        SetManipulationStatus(string.Join(" ", problems.Distinct()));
    }

    private async Task PasteObjectsAsync(
        MapClip clip,
        Vector3 distance,
        string? chosen,
        IReadOnlyDictionary<uint, GeoReferenceMesh> meshes,
        List<object> added,
        List<string> problems,
        CancellationToken cancellationToken)
    {
        // Other options of a command can name things that only its own script has.
        var keepsCommands = clip.Document != null && ReferenceEquals(clip.Document, _gcxEditor.Document);
        // Finding this reads all scripts.
        var target = clip.Objects.All(KeepsCommand) ? null
            : _gcxEditor.ProcedureNames.Contains(chosen) ? chosen
            : _gcxEditor.DefaultPlacementProcedureName;
        foreach (var script in clip.Objects.GroupBy(item => KeepsCommand(item) ? item.Script : target))
        {
            if (script.Key == null)
            {
                problems.Add("This stage has no script, so it cannot get objects.");
                continue;
            }
            var commands = new List<byte>();
            foreach (var item in script)
            {
                if (KeepsCommand(item))
                {
                    commands.AddRange(item.Command!);
                    continue;
                }
                if (!item.HasOnlyPlace)
                {
                    problems.Add("Only the model, the place and the collision were copied. The script of the other stage says more about some of these objects.");
                }
                commands.AddRange(GcxCommandBuilder.BuildPlacement(
                    item.ModelHash, item.Position + distance, UseMesh(item), item.Rotation));
            }

            // All at once, because the scripts are read again after every change.
            var result = await _gcxEditor.AddObjectAsync([.. commands], script.Key, cancellationToken);
            RecordAdded("paste objects", result, () => { }, () => { });
            var placements = (result?.Change?.Added.AsEnumerable() ?? _gcxEditor.Placements
                    .Where(placement => placement.Binding?.ScriptName == script.Key)
                    .OrderBy(placement => placement.Binding!.Site.CommandOffset)
                    .TakeLast(script.Count()))
                .ToArray();
            var pasted = placements.Select(placement => _placements.GetValueOrDefault(placement)).OfType<PlacementEntity>().ToArray();
            if (pasted.Length < script.Count())
            {
                problems.Add("The models of some objects are not in this stage, so they are only in the script.");
            }
            if (script.Any(KeepsCommand))
            {
                // The stored commands still have the old place. New ones were made with the right one.
                WritePlaces(
                    "move object",
                    [
                        .. pasted
                            .Where(entity => script.Any(item => KeepsCommand(item) && item.ModelHash == entity.Placement.ModelHash &&
                                item.Position == entity.Placement.Position))
                            .Select(entity => new NewPlace(entity, entity.Placement.Position!.Value + distance))
                    ],
                    problems);
            }
            PasteShapes(
                script.Where(item => item.Shape != null).Select(item => (item.ModelHash, item.Position + distance, item.Shape!)),
                placements,
                problems);
            added.AddRange(placements);
        }

        bool KeepsCommand(CopiedObject item) => keepsCommands && item.Command != null;

        uint? UseMesh(CopiedObject item)
        {
            if (item.CollisionHash is not { } hash || HasCollisionMesh(hash) == true)
            {
                return item.CollisionHash;
            }
            if (HasCollisionMesh(hash) == false && meshes.TryGetValue(hash, out var mesh))
            {
                AddCollisionMesh(mesh, item.Title);
                return hash;
            }
            problems.Add($"{item.Title} comes without its collision, because this stage does not have the mesh and it could not be copied.");
            return null;
        }
    }

    private uint[] FindMissingMeshes(MapClip clip) => clip.Objects
        .Select(item => item.CollisionHash)
        .OfType<uint>()
        .Distinct()
        .Where(hash => HasCollisionMesh(hash) == false)
        .ToArray();

    private void PasteEffects(MapClip clip, Vector3 distance, List<object> added, List<string> problems)
    {
        foreach (var copy in clip.Effects)
        {
            try
            {
                var change = _collisionEditor.AddCopiedEffect(copy, distance);
                _history.RecordApplied(
                    "paste effect",
                    () => _collisionEditor.RemoveEffect(change, null),
                    () => _collisionEditor.RestoreEffect(change, change.Effect));
                added.Add(change.Effect);
                if (change.Parent == null)
                {
                    problems.Add("A pasted effect does nothing until a script uses its name.");
                }
                EffectsVisible = true;
            }
            catch (InvalidOperationException exception)
            {
                problems.Add(exception.Message);
            }
        }
    }

    private void PasteLights(MapClip clip, Vector3 distance, List<object> added, List<string> problems)
    {
        foreach (var copy in clip.LightGroups)
        {
            if (PrimaryLightDocument is not { } session)
            {
                problems.Add("This stage has no light file that could get the lights.");
                return;
            }
            if (session.Document.Variant != copy.Variant || session.Document.BigEndian != copy.IsBigEndian)
            {
                problems.Add("Lights can only be copied between stages with the same kind of light file.");
                return;
            }
            var group = new LitGroup
            {
                Type = copy.Type,
                Pad = copy.Pad,
                BoundsMin = new Vector4(copy.BoundsMin.Xyz + distance, copy.BoundsMin.W),
                BoundsMax = new Vector4(copy.BoundsMax.Xyz + distance, copy.BoundsMax.W)
            };
            group.Lights.AddRange(copy.Lights.Select(light => light.Clone()));
            var index = session.Document.Groups.Count;
            SetSelectedEntity(null, null);
            _history.Execute(
                "paste lights",
                () => ApplyLightStructureChange(session, () => session.Document.Groups.Insert(index, group)),
                () => ApplyLightStructureChange(session, () => session.Document.Groups.Remove(group)));
            foreach (var light in group.Lights)
            {
                MoveNewLight((LightEntity)FindEntity(light)!, distance);
                added.Add(light);
            }
            LightsVisible = true;
        }
    }
}
