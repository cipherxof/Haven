using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia3DControl;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Rendering;
using HavenStudio.Utils;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>Where new objects go, and adding them to the script.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>Skies are models too, but nothing can stand on them.</summary>
    private const float FarthestSurface = 300_000;
    private const float DistanceWithoutSurface = 8_000;

    private Vector3? _spawnPosition;
    private PlacedModelReference? _lastPlaced;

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
    public async Task<bool> PlaceModelAsync(
        uint modelHash,
        string title,
        Vector3 position,
        string procedure,
        CancellationToken cancellationToken = default)
    {
        PlacementEntity? added = null;
        try
        {
            await _gcxEditor.ApplyTextAsync(cancellationToken);
            var before = _gcxEditor.CopyDocument();
            var placement = await _gcxEditor.AddObjectAsync(
                GcxCommandBuilder.BuildPlacement(modelHash, position), procedure, cancellationToken);
            var after = _gcxEditor.CopyDocument();
            _lastPlaced = placement;
            if (placement != null && _placements.TryGetValue(placement, out added))
            {
                _addObjectStatus = string.Empty;
                SelectPlacement(added);
            }
            else
            {
                _addObjectStatus = placement == null
                    ? $"{title} was added to {procedure}, but the script does not show it as a placed object."
                    : $"{title} was added to {procedure}, but its model could not be loaded.";
            }
            _history.RecordApplied(
                $"place {title}",
                () => _gcxEditor.RestoreDocument(after, before),
                () => _gcxEditor.RestoreDocument(before, after));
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

    /// <summary>Finds the command of the object placed last in the script text.</summary>
    public int? FindLastPlaced(string script)
    {
        if (_lastPlaced is not { Position: { } position } placed)
        {
            return null;
        }
        // Numbers can be followed by their type.
        var positions = Regex.Matches(
            script, $@"-pos {position.X:0}(:\w+)? {position.Z:0}(:\w+)? {position.Y:0}\b", RegexOptions.CultureInvariant);
        foreach (var match in positions.Reverse())
        {
            var start = FindCommandStart(script, match.Index);
            // A model is written as its number, with or without a name, or only as its name.
            if (Regex.Matches(script[start..match.Index], @"\w+").Any(word =>
                    word.Value.Equals(placed.ModelHash.ToString("x6", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase) ||
                    Utils.String.HashString(word.Value) == placed.ModelHash))
            {
                return start;
            }
        }
        return null;
    }

    /// <summary>A command continues on the next line after a backslash.</summary>
    private static int FindCommandStart(string script, int offset)
    {
        var start = script.LastIndexOf('\n', offset) + 1;
        while (start > 1 && script.AsSpan(0, start - 1).TrimEnd('\r').EndsWith("\\"))
        {
            start = script.LastIndexOf('\n', start - 2) + 1;
        }
        return start;
    }
}
