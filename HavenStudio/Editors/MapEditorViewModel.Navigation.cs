using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia3DControl;
using HavenStudio.Formats.Zon;
using HavenStudio.Rendering;
using OpenTK.Mathematics;

namespace HavenStudio.Editors;

/// <summary>A movement zone in the legend.</summary>
public sealed record NavigationZoneOption(int ZoneIndex, string Name, string Details)
{
    public IBrush Color => ZoneColors.Of(ZoneIndex);
}

/// <summary>The movement graph that is drawn over the viewport.</summary>
public sealed partial class MapEditorViewModel
{
    /// <summary>How far the stage steps back in navigation mode.</summary>
    private const float NavigationMute = 0.6f;

    private IReadOnlyList<NavigationZoneOption> _navigationZones = [];
    private NavigationZoneOption? _highlightedNavigationZone;
    private NavigationGraph _navigationGraph = NavigationGraph.Empty;
    private SightBlockers _sightBlockers = SightBlockers.None;
    private (NavigationGraph Graph, SightBlockers Blockers, Vector3 Eye)? _sightSource;
    private bool _isFindingSight;

    /// <summary>Raised when the graph, or what the camera sees of it, changed.</summary>
    public event Action? NavigationGraphChanged;

    /// <summary>The nodes and links to draw, without a node at its old place while it is dragged.</summary>
    public NavigationGraph NavigationGraph =>
        _manipulationController is { IsDragging: true, DraggedEntity: NavigationEntity { Primitive: var dragged } } &&
        _navigationGraph.IndexOf(dragged.ZoneIndex, dragged.NodeIndex) is >= 0 and var index
            ? _navigationGraph.WithNodeAt(index, _manipulationController.Position)
            : _navigationGraph;

    public bool IsNavigationGraphVisible => NavigationVisible && _navigationShowZon && _navigationGraph.Nodes.Count > 0;

    /// <summary>What the camera sees of the graph, or null before the first test.</summary>
    public NavigationSight? NavigationSight { get; private set; }

    /// <summary>The place of the selected node in the graph, or -1.</summary>
    public int SelectedNavigationNode => NavigationEditor.Selected is { NodeIndex: >= 0 } node
        ? _navigationGraph.IndexOf(node.ZoneIndex, node.NodeIndex)
        : -1;

    /// <summary>The previewed route as places in the graph.</summary>
    public IReadOnlyList<int> NavigationRoute => NavigationEditor.Selected is { } start
        ? NavigationEditor.Route.Select(node => _navigationGraph.IndexOf(start.ZoneIndex, node)).Where(place => place >= 0).ToArray()
        : [];

    public IReadOnlyList<NavigationZoneOption> NavigationZones => _navigationZones;
    public bool HasNavigationZones => _navigationZones.Count > 0;

    /// <summary>The number of nodes and links in the file. Both directions of a link count as one.</summary>
    public string NavigationCounts { get; private set; } = string.Empty;

    /// <summary>The zone that stands out while the others are faded, or null.</summary>
    public NavigationZoneOption? HighlightedNavigationZone
    {
        get => _highlightedNavigationZone;
        set
        {
            if (value == _highlightedNavigationZone)
            {
                return;
            }
            _highlightedNavigationZone = value;
            RebuildNavigationGraph();
            if (value != null)
            {
                FocusNavigation();
            }
            OnPropertyChanged();
        }
    }

    public NavigationGraphView? GetNavigationView(OpenGL3DControl control)
    {
        ArgumentNullException.ThrowIfNull(control);
        var camera = control.Scene.Camera;
        return IsNavigationGraphVisible
            ? NavigationGraphView.Create(
                NavigationGraph, camera.GetViewMatrix() * camera.GetProjectionMatrix(), control.Bounds.Size, NavigationSight)
            : null;
    }

    /// <summary>
    /// Finds out what the stage hides of the graph. Does nothing if neither the camera nor the scene changed.
    /// Returns false if it has to be called again, because an earlier test still runs.
    /// </summary>
    public async Task<bool> UpdateNavigationSightAsync()
    {
        if (_isFindingSight)
        {
            return false;
        }
        if (_disposed || !IsNavigationGraphVisible)
        {
            return true;
        }
        // A wireframe hides nothing.
        _sightBlockers = Shading == ViewportShading.Wireframe
            ? SightBlockers.None
            : SightBlockers.Collect(_sceneHost.GetLayerModels(SceneLayer.VisualModels), _sightBlockers);
        var (graph, blockers, eye) = (_navigationGraph, _sightBlockers, _sceneHost.Scene.Camera.Position);
        if (_sightSource == (graph, blockers, eye))
        {
            return true;
        }

        _isFindingSight = true;
        try
        {
            var sight = await Task.Run(() => NavigationSight.Find(graph, blockers, eye));
            if (!_disposed && ReferenceEquals(graph, _navigationGraph))
            {
                NavigationSight = sight;
                _sightSource = (graph, blockers, eye);
                NavigationGraphChanged?.Invoke();
            }
        }
        finally
        {
            _isFindingSight = false;
        }
        return true;
    }

    private void RefreshNavigationZones()
    {
        var previous = _highlightedNavigationZone?.ZoneIndex;
        var zones = _zonFile?.Zones
            .Select((zone, index) => new NavigationZoneOption(
                index,
                $"Zone {zone.ZoneId}",
                $"0x{zone.NameHash:X8}, {zone.Nodes.Count:N0} nodes. Click to highlight it and fade the others."))
            .ToArray() ?? [];
        // An edit gives the same zones again, and the legend must keep its selection.
        if (!zones.SequenceEqual(_navigationZones))
        {
            _navigationZones = zones;
            OnPropertyChanged(nameof(NavigationZones));
            OnPropertyChanged(nameof(HasNavigationZones));
        }
        _highlightedNavigationZone = _navigationZones.FirstOrDefault(zone => zone.ZoneIndex == previous);
        var all = _zonFile is { } zon ? NavigationGraph.Create(zon, null, new NavigationSceneFilter()) : null;
        NavigationCounts = all == null ? "No movement graph" : $"{all.Nodes.Count:N0} nodes, {all.Links.Count:N0} links";
        OnPropertyChanged(nameof(HighlightedNavigationZone));
        OnPropertyChanged(nameof(NavigationCounts));
    }

    private void RebuildNavigationGraph()
    {
        var previous = _navigationGraph;
        _navigationGraph = _zonFile is { } zon && _navigationShowZon
            ? NavigationGraph.Create(zon, _highlightedNavigationZone?.ZoneIndex, NavigationEditor.Filter)
            : NavigationGraph.Empty;
        // After most changes the last result still fits, and showing hidden nodes until the next test would flicker.
        if (_navigationGraph.Nodes.Count != previous.Nodes.Count || !_navigationGraph.Links.SequenceEqual(previous.Links))
        {
            NavigationSight = null;
        }
        NavigationGraphChanged?.Invoke();
    }

    /// <summary>The movement node or link at a point. In other modes only nodes in sight can be clicked.</summary>
    private NavigationEntity? PickNavigationNode(Point point, OpenGL3DControl control) =>
        _navigation.Zon is { } session &&
        GetNavigationView(control)?.HitTest(point, onlyNodesInSight: !IsNavigationMode) is { } node
            ? new NavigationEntity(new NavigationPrimitive(false, node.ZoneIndex, node.NodeIndex, 0), session.Id)
            : null;

    private void UpdateStageMute() =>
        _sceneHost.MuteVisualModels(IsNavigationMode && NavigationVisible ? NavigationMute : 0);
}
