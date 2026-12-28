using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HavenStudio.Editors.MapChanges;

namespace HavenStudio.Editors;

/// <summary>Gives things of the map back what they were in the original.</summary>
public sealed partial class MapEditorViewModel
{
    private const string ChangedAgain = "This was changed again since the list was made. Compare again to see it as it is now.";

    /// <summary>Takes a change of the map back as one edit that can be undone.</summary>
    /// <returns>Why it is not possible. Null when it was done.</returns>
    public string? TakeBack(MapChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        using var group = GroupEdits($"take back the change of {change.Name}");
        var problem = change.Original switch
        {
            OriginalObject original => TakeBack(original),
            OriginalEffect original => TakeBack(original),
            OriginalLight original => TakeBack(original),
            OriginalCamera original => TakeBack(original),
            OriginalNode original => TakeBack(original),
            _ => throw new ArgumentException("This change cannot be taken back on its own.", nameof(change))
        };
        if (problem == null)
        {
            group.Complete();
        }
        return problem;
    }

    private string? TakeBack(OriginalObject original)
    {
        if (FindPlacement(original.Target) is not { } placement || ObjectState.Of(placement) != original.Now)
        {
            return ChangedAgain;
        }
        var model = original.Before.ModelHash;
        if (model != placement.ModelHash && !_gcxEditor.GetProjectModelPaths().ContainsKey(model) && !_gcxEditor.SharedModels.ContainsKey(model))
        {
            return "The stage does not have the model of this object any more.";
        }
        var problem = EditScript(
            "take back object", placement, () => _gcxEditor.ReturnPlacement(placement, original.Before));
        _placements.GetValueOrDefault(placement)?.RefreshFromSource();
        return problem;
    }

    private string? TakeBack(OriginalEffect original)
    {
        var (before, now) = (original.Before, original.Now);
        var marker = original.Target.Marker;
        return _collisionEditor.FindEffect(marker) == null || EffectState.Of(marker, now.Folder) != now
            ? ChangedAgain
            : EditEffect("take back effect", marker, effect =>
            {
                effect.SetPosition(before.Position.X, before.Position.Y, before.Position.Z);
                effect.SetRotation(before.Rotation.X, before.Rotation.Y, before.Rotation.Z);
                _collisionEditor.SetEffectIndex(effect, before.Layout);
            });
    }

    private string? TakeBack(OriginalLight original)
    {
        var (light, state) = original.Target switch
        {
            GlobalLightTarget { Lights: var file } when FindGlobalLight(file) is { } global => (global, LightState.Of(file)),
            LightTarget { Light: var record } when FindEntity(record) is LightEntity { Group: { } group } entity =>
                (entity, LightState.Of(record, group.Type)),
            _ => default
        };
        if (light == null || state != original.Now)
        {
            return ChangedAgain;
        }
        var before = original.Before;
        if (before.Area is { } area)
        {
            light.Area = area;
        }
        else if (before.Position is { } position)
        {
            (light.PositionX, light.PositionY, light.PositionZ) = position;
        }
        if (before.Direction is { } direction)
        {
            (light.DirectionX, light.DirectionY, light.DirectionZ) = direction;
        }
        if (before.Color is { } color)
        {
            (light.ColorR, light.ColorG, light.ColorB, light.ColorA) = (color.R, color.G, color.B, color.A);
        }
        if (before.Ambient is { } ambient)
        {
            (light.AmbientR, light.AmbientG, light.AmbientB, light.AmbientA) = (ambient.R, ambient.G, ambient.B, ambient.A);
        }
        light.RangeValue = before.Range;
        light.BoxRangeValue = before.BoxRange;
        light.LengthValue = before.Length;
        light.UmbraValue = before.Umbra;
        light.PenumbraValue = before.Penumbra;
        light.ForceValue = before.Force;
        light.Box = before.Box;
        return null;
    }

    private string? TakeBack(OriginalCamera original)
    {
        if (_cameras.ElementAtOrDefault(original.Index)?.Camera != original.Now)
        {
            return ChangedAgain;
        }
        return ChangeCameras(
            "take back camera",
            _cameras.Select(camera => camera.Index == original.Index ? original.Before : camera.Camera).ToArray())
            ? null
            : ManipulationStatus;
    }

    private string? TakeBack(OriginalNode original)
    {
        var node = NavigationEditor.ZonDocument is { } navigation
            ? navigation.Document.Zones.ElementAtOrDefault(original.Zone)?.Nodes.ElementAtOrDefault(original.Node)
            : null;
        if (node == null || (node.Position, node.Size) != (original.Now.Position, original.Now.Size))
        {
            return ChangedAgain;
        }
        try
        {
            EditNavigation(history => NavigationEditor.ZonDocument!.EditNode(
                original.Zone, original.Node, original.Before.Position, original.Before.Size, history));
            return null;
        }
        catch (InvalidDataException exception)
        {
            return exception.Message;
        }
    }
}
