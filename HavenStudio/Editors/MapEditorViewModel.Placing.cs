using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia3DControl;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Rendering;
using HavenStudio.Services.Scripting;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>The collision mesh of a new object.</summary>
/// <param name="Missing">The mesh itself when the stage does not have it yet.</param>
public sealed record PlacedCollision(uint Hash, GeoReferenceMesh? Missing = null);

/// <summary>Where new objects go, and adding them to the script.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>Skies are models too, but nothing can stand on them.</summary>
    private const float FarthestSurface = 300_000;
    private const float DistanceWithoutSurface = 8_000;

    private Vector3? _spawnPosition;
    private PlacedModelReference? _lastPlaced;
    private IReadOnlyDictionary<uint, string> _collisionMeshNames = new Dictionary<uint, string>();

    /// <summary>Where new things appear: where the user clicked last, or in the middle of the view.</summary>
    public Vector3 SpawnPosition
    {
        get
        {
            var control = _sceneHost.ViewportControl;
            var size = control.Bounds.Size;
            return _spawnPosition is { } clicked && ScreenProjection.Contains(_sceneHost.Scene.Camera, size, clicked)
                ? clicked
                : FindSurface(new Point(size.Width / 2, size.Height / 2), control);
        }
    }

    public void SetSpawnPoint(Point point, OpenGL3DControl control) => _spawnPosition = FindSurface(point, control);

    /// <summary>What is visible at a point: a model, the collision, the ground, or a position in front of the camera.</summary>
    public Vector3 FindSurface(Point point, OpenGL3DControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        var camera = _sceneHost.Scene.Camera;
        if (!SelectionRaycaster.TryGetPickRay(point, control, out var origin, out var direction))
        {
            return camera.Target;
        }
        var surfaces = _sceneHost.GetLayerModels(SceneLayer.VisualModels)
            .Where(model => !model.IsDecoration)
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Collision))
            .Concat(_sceneHost.GetLayerModels(SceneLayer.Grid));
        if (SelectionRaycaster.TryPickPoint(point, control, surfaces, out var hit) &&
            (hit - origin).Length <= FarthestSurface)
        {
            return hit;
        }
        var ground = MathF.Abs(direction.Y) > 0.0001f ? -origin.Y / direction.Y : -1;
        return origin + direction * (ground is >= 0 and <= FarthestSurface ? ground : DistanceWithoutSurface);
    }

    /// <summary>Adds a model to a script. Returns false when it could not be placed, which the notice explains.</summary>
    /// <param name="shape">What the static collision gets for the object, in the space of the object.</param>
    public async Task<bool> PlaceModelAsync(
        uint modelHash,
        string title,
        Vector3 position,
        string procedure,
        PlacedCollision? collision = null,
        CancellationToken cancellationToken = default,
        GeoShape? shape = null)
    {
        PlacementEntity? added = null;
        ShapeChange? baked = null;
        var mesh = collision?.Missing;
        try
        {
            await _gcxEditor.ApplyTextAsync(cancellationToken);
            var result = await _gcxEditor.AddObjectAsync(
                GcxCommandBuilder.BuildPlacement(modelHash, position, collision?.Hash), procedure, cancellationToken);
            if (mesh != null)
            {
                _collisionEditor.AddReferenceMesh(mesh);
            }
            _lastPlaced = result?.Placement;
            if (_lastPlaced != null && _placements.TryGetValue(_lastPlaced, out added))
            {
                _addObjectStatus = string.Empty;
                SelectPlacement(added);
            }
            else
            {
                _addObjectStatus = _lastPlaced == null
                    ? $"{title} was added to {procedure}, but the script does not show it as a placed object."
                    : $"{title} was added to {procedure}, but its model could not be loaded.";
            }
            if (added != null && shape != null)
            {
                baked = ChangeShapes([(added.Placement, shape)], out var problem);
                _addObjectStatus = problem ?? string.Empty;
            }
            RecordAdded(
                $"place {title}",
                result,
                undo: () =>
                {
                    if (baked != null)
                    {
                        Apply(baked.Reverse());
                    }
                    if (mesh != null)
                    {
                        _collisionEditor.RemoveReferenceMesh(mesh);
                    }
                },
                redo: () =>
                {
                    if (mesh != null)
                    {
                        _collisionEditor.AddReferenceMesh(mesh);
                    }
                    if (baked != null)
                    {
                        Apply(baked);
                    }
                });
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            _addObjectStatus = exception.Message;
        }
        OnPropertyChanged(nameof(AddObjectStatus));
        OnPropertyChanged(nameof(HasAddObjectStatus));
        NotifyNoticeChanged();
        return added != null;
    }

    /// <summary>Lets the user take back a new object.</summary>
    /// <param name="undo">Removes what else was added for it.</param>
    private void RecordAdded(string description, AddedPlacement? added, Action undo, Action redo)
    {
        if (added?.Change is not { } change)
        {
            return;
        }
        IReadOnlyList<RemovedPlacementModel> models = [];
        _history.RecordApplied(
            description,
            () =>
            {
                ReturnToScript(change.After, change.Before);
                models = TakeAway(change.Added);
                undo();
            },
            () =>
            {
                ReturnToScript(change.Before, change.After);
                redo();
                _sceneHost.RestorePlacements(models);
                Select(added.Placement);
            });
    }

    /// <summary>
    /// Shows the copy of an object whose command places one at every marker of a group. The script stays as it is,
    /// because the copied marker is in the group, too.
    /// </summary>
    private async Task ShowCopyAtMarkerAsync(
        PlacementEntity source,
        CollisionEffectStructureChange marker,
        CancellationToken cancellationToken)
    {
        var added = await _gcxEditor.ShowNewPlacementsAsync(cancellationToken);
        var copy = _gcxEditor.Placements.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.SourceEffect, marker.Effect.Effect) &&
            candidate.ModelHash == source.Placement.ModelHash);
        Select(copy);
        _addObjectStatus = copy == null
            ? "The marker was duplicated, but the script does not place an object there."
            : added?.Count > 1
                ? $"{added.Count} objects were added, because the map data places them together."
                : string.Empty;
        if (added == null)
        {
            return;
        }

        IReadOnlyList<RemovedPlacementModel> models = [];
        var references = GcxModelReferences.Empty;
        _history.RecordApplied(
            $"duplicate {source.ModelName}",
            () =>
            {
                _collisionEditor.RemoveEffect(marker, null);
                references = _gcxEditor.ForgetPlacements(added);
                models = TakeAway(added);
            },
            () =>
            {
                _collisionEditor.RestoreEffect(marker, null);
                _gcxEditor.RestorePlacements(references);
                _sceneHost.RestorePlacements(models);
                Select(copy);
            });
    }

    private IReadOnlyList<RemovedPlacementModel> TakeAway(IReadOnlySet<PlacedModelReference> placements)
    {
        if (_selectedEntity is PlacementEntity { Placement: var selected } && placements.Contains(selected))
        {
            SetSelectedEntity(null, null);
        }
        return _sceneHost.RemovePlacements(placements);
    }

    /// <summary>Whether objects of this stage can use a collision mesh. Null when the stage has no collision at all.</summary>
    public bool? HasCollisionMesh(uint hash) =>
        _collisionEditor.GeomFile?.GeomRefs.Any(reference => reference.Hash == hash);

    /// <summary>Adds a collision mesh to the stage without placing anything.</summary>
    public void AddCollisionMesh(GeoReferenceMesh mesh, string title)
    {
        _collisionEditor.AddReferenceMesh(mesh);
        _history.RecordApplied(
            $"add collision of {title}",
            () => _collisionEditor.RemoveReferenceMesh(mesh),
            () => _collisionEditor.AddReferenceMesh(mesh));
    }

    /// <summary>The models that collision meshes belong to, because the names of the meshes are not known.</summary>
    public void SetCollisionMeshNames(IReadOnlyDictionary<uint, string> names)
    {
        if (names.Count != _collisionMeshNames.Count ||
            names.Any(name => _collisionMeshNames.GetValueOrDefault(name.Key) != name.Value))
        {
            _collisionMeshNames = names;
            RefreshPlacements();
        }
    }

    /// <summary>Finds the command of the object placed last in the text of the script.</summary>
    public Task<GclLocation?> FindLastPlacedInScriptAsync(CancellationToken cancellationToken = default) =>
        FindInScriptAsync(_lastPlaced, cancellationToken);

    public bool CanShowInScript =>
        _selectedEntity is PlacementEntity { Placement.Binding: not null } or EffectEntity or CameraEntity;

    /// <summary>
    /// Finds the command behind the selected object or camera in the text of the script. A marker has none, so the text
    /// lists where the script uses it.
    /// </summary>
    /// <returns>Null when it is not in the script, which the notice explains.</returns>
    public async Task<GclLocation?> FindSelectedInScriptAsync(CancellationToken cancellationToken = default)
    {
        switch (_selectedEntity)
        {
            case PlacementEntity { Placement: var placement }:
                return await FindInScriptAsync(placement, cancellationToken);
            case EffectEntity { Effect: var effect }:
                await _gcxEditor.Text.RefreshAsync(cancellationToken);
                // Scripts use a group of markers by the name of the group.
                for (var marker = effect; marker != null; marker = marker.Parent)
                {
                    if (_gcxEditor.Text.ShowUsesOfName(marker.DisplayName, unchecked((uint)marker.Effect.Name)) is { } use)
                    {
                        return use;
                    }
                }
                SetManipulationStatus("The script of this stage does not use this marker.");
                return null;
            case CameraEntity when _gcxEditor.FindCameraList() is { Command: var command }:
                return await FindInScriptAsync(command.Script, command.Node.Offset, cancellationToken);
            default:
                return null;
        }
    }

    private async Task<GclLocation?> FindInScriptAsync(PlacedModelReference? placement, CancellationToken cancellationToken) =>
        placement?.Binding is { } binding
            ? await FindInScriptAsync(binding.ScriptName, binding.Site.CommandOffset, cancellationToken)
            : null;

    private async Task<GclLocation?> FindInScriptAsync(string script, int offset, CancellationToken cancellationToken)
    {
        await _gcxEditor.Text.RefreshAsync(cancellationToken);
        return _gcxEditor.ScriptItems.FirstOrDefault(item => item.Name == script) is { } node
            ? _gcxEditor.Text.FindCommand(script, node.Script.Bytes, offset)
            : null;
    }
}
