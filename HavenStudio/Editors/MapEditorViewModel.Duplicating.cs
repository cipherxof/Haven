using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Copying what is selected on the map.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>How far a copy lies beside something without a size, such as a marker or a light.</summary>
    private const float DistanceBeside = 500;

    private bool _isDuplicating;

    /// <summary>The drag that is going on, or the last one, moves a copy.</summary>
    private bool _isCopyDrag;

    public bool CanDuplicateSelection => _selectedEntity is
        PlacementEntity or EffectEntity or CameraEntity or LightEntity { CanEditStructure: true } or MultiSelectionEntity;

    /// <summary>The copying that a drag started.</summary>
    public Task DuplicateTask { get; private set; } = Task.CompletedTask;

    /// <summary>Copies what is selected and selects the copies. One undo takes all of them back.</summary>
    /// <param name="distance">Where the copies go, from the originals. Without it they lie beside them.</param>
    public async Task DuplicateSelectedAsync(Vector3? distance = null)
    {
        if (!CanDuplicateSelection || _isDuplicating)
        {
            return;
        }
        CancelManipulation();
        _isDuplicating = true;
        try
        {
            // Scripts have whole numbers. With a whole distance, the copies keep their places relative to each other.
            var by = distance ?? GetPlaceBeside(SelectedTogether().ToArray());
            by = new Vector3(MathF.Round(by.X), MathF.Round(by.Y), MathF.Round(by.Z));
            if (_selectedEntity is CameraEntity camera)
            {
                DuplicateCamera(camera, by);
            }
            else
            {
                await DuplicateTogetherAsync(SelectedTogether().ToArray(), by);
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

    private async Task DuplicateTogetherAsync(IReadOnlyList<MapEntity> items, Vector3 distance)
    {
        var selected = items.Select(KeyOf).ToArray();
        var description = items is [var only]
            ? $"duplicate {(only as PlacementEntity)?.ModelName ?? only.DisplayName}"
            : $"duplicate {Count(items.Count, "item")}";
        var copies = new List<object>();
        var problems = new List<string>();

        using var group = _history.BeginGroup(description);
        // Undo runs from the last step to the first, so everything is as before when this selects it again.
        _history.RecordApplied(description, () => RebindMultiSelection(selected), () => { });
        var copiedMarkers = new HashSet<GeoEffect>(ReferenceEqualityComparer.Instance);
        foreach (var key in items.OrderBy(item => item is PlacementEntity ? 0 : 1).Select(KeyOf))
        {
            switch (FindEntity(key))
            {
                case PlacementEntity placement:
                    await CopyPlacementAsync(placement, isMarker: false);
                    break;
                case EffectEntity { Effect: var effect } when !HasSelectedParent(effect):
                    // The script places an object at every marker of such a group, also at the new one.
                    if (_placements.Values.FirstOrDefault(entity =>
                            entity.Placement.StandsOnPropertyChild &&
                            ReferenceEquals(entity.Placement.SourceEffect, effect.Effect)) is { } standing)
                    {
                        await CopyPlacementAsync(standing, isMarker: true);
                    }
                    // A copied object has brought a copy of its marker.
                    else if (copiedMarkers.Add(effect.Effect))
                    {
                        copies.Add(DuplicateMarker(effect, distance, problems));
                    }
                    break;
                case LightEntity light:
                    if (DuplicateLight(light, distance) is { } copy)
                    {
                        copies.Add(copy);
                    }
                    else
                    {
                        problems.Add("Lights whose position is not known cannot be copied.");
                    }
                    break;
            }
        }

        if (copies.Count == 0)
        {
            // Leaving the group takes the first step back, so the selection is as before.
            group.Dispose();
            SetManipulationStatus(string.Join(" ", problems.Distinct()));
            return;
        }
        ReportAddObjectStatus(string.Empty);
        RebindMultiSelection(copies);
        _history.RecordApplied(description, () => { }, () => RebindMultiSelection(copies));
        group.Complete();
        SetManipulationStatus(string.Join(" ", problems.Distinct()));

        bool HasSelectedParent(CollisionEffectViewModel effect)
        {
            for (var parent = effect.Parent; parent != null; parent = parent.Parent)
            {
                if (selected.Contains(parent, ReferenceEqualityComparer.Instance))
                {
                    return true;
                }
            }
            return false;
        }

        async Task CopyPlacementAsync(PlacementEntity placement, bool isMarker)
        {
            var marker = placement.Placement.SourceEffect;
            if (placement.Placement.StandsOnPropertyChild && !copiedMarkers.Add(marker!))
            {
                // The copy of the marker has the copies of all objects that stand on it.
                return;
            }
            if (marker != null)
            {
                copiedMarkers.Add(marker);
            }
            var copy = await DuplicatePlacementAsync(placement);
            if (AddObjectStatus.Length > 0)
            {
                problems.Add(AddObjectStatus);
            }
            if (copy == null)
            {
                return;
            }
            if (copy.Placement.Position is { } position)
            {
                WritePlaces(description, [new(copy, position + distance)], problems);
            }
            else
            {
                problems.Add("The script does not say where the object is.");
            }
            copies.Add(isMarker && _collisionEditor.FindEffect(copy.Placement.SourceEffect!) is { } effect
                ? effect
                : copy.Placement);
        }
    }

    private CollisionEffectViewModel DuplicateMarker(
        CollisionEffectViewModel effect, Vector3 distance, List<string> problems)
    {
        var change = _collisionEditor.DuplicateEffect(effect.Effect).Change;
        _history.RecordApplied(
            "duplicate effect",
            () => _collisionEditor.RemoveEffect(change, null),
            () => _collisionEditor.RestoreEffect(change, change.Effect));
        var copies = Utils.TreeTraversal.Flatten([change.Effect], child => child.Children)
            .Where(child => GeoEffectLayout.CanRotate(child.Effect))
            .Select(child => new NewPlace(new EffectEntity(child), new Vector3(child.X, child.Y, child.Z) + distance))
            .ToArray();
        WritePlaces("move effect", copies, problems);
        if (change.Parent == null)
        {
            problems.Add("The copy has a name of its own, so it does nothing until a script uses it.");
        }
        return change.Effect;
    }

    private LitLight? DuplicateLight(LightEntity light, Vector3 distance)
    {
        if (light is not { Group: { } group, Light: { } original } || original is LitRawLight)
        {
            return null;
        }
        var wasOutside = light.IsOutsideGroupBounds;
        var copy = original.Clone();
        var index = light.RecordIndex!.Value + 1;
        SetSelectedEntity(null, null);
        _history.Execute(
            "duplicate light",
            () => ApplyLightStructureChange(light.Session, () => group.Lights.Insert(index, copy)),
            () => ApplyLightStructureChange(light.Session, () => group.Lights.RemoveAt(index)));

        var added = (LightEntity)FindEntity(copy)!;
        if (added.CanEditPosition && added.GetPosition() is { } position)
        {
            WritePlaces("move light", [new(added, position + distance)], []);
        }
        if (added.Box is { } box)
        {
            // The light shines only in there.
            added.Box = (box.Min + distance, box.Max + distance);
        }
        if (added.IsOutsideGroupBounds && !wasOutside)
        {
            // The game would not draw the copy.
            GrowLightBounds(added);
        }
        return copy;
    }

    private void DuplicateCamera(CameraEntity camera, Vector3 distance)
    {
        if (!CanAddCamera)
        {
            SetManipulationStatus(AddCameraToolTip + ".");
            return;
        }
        var copy = camera.Camera.MoveTo(camera.Camera.Position + distance);
        if (ChangeCameras(
                $"duplicate {camera.DisplayName.ToLowerInvariant()}",
                [.. _cameras.Select(other => other.Camera), copy]))
        {
            SelectCamera(_cameras[^1]);
        }
    }

    /// <summary>The way to the right on the screen, along an axis, by which copies do not touch the originals.</summary>
    private Vector3 GetPlaceBeside(IReadOnlyList<MapEntity> entities)
    {
        var view = _sceneHost.Scene.Camera.GetViewMatrix();
        var isAlongX = MathF.Abs(view.M11) >= MathF.Abs(view.M31);
        var axis = isAlongX ? Vector3.UnitX * MathF.Sign(view.M11) : Vector3.UnitZ * MathF.Sign(view.M31);

        var boxes = entities
            .OfType<PlacementEntity>()
            .SelectMany(placement => placement.Models)
            .Select(model => model.GetBoundingBox())
            .ToArray();
        if (boxes.Length == 0)
        {
            return axis * DistanceBeside;
        }
        var size = boxes.Select(box => box.Max).Aggregate(Vector3.ComponentMax) -
            boxes.Select(box => box.Min).Aggregate(Vector3.ComponentMin);
        return axis * MathF.Max(1, MathF.Ceiling(isAlongX ? size.X : size.Z));
    }
}
