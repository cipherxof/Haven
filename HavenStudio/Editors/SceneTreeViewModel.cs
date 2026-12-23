using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Collections;
using Avalonia.Controls.Selection;
using Avalonia.Threading;
using HavenStudio.Editors.Navigation;

namespace HavenStudio.Editors;

/// <summary>
/// The scene list. Stages hold tens of thousands of nested objects, so the tree is flattened to
/// the rows that are currently expanded and the view only creates controls for rows on screen.
/// </summary>
public sealed class SceneTreeViewModel : INotifyPropertyChanged, IDisposable
{
    private const int MaximumFilteredRows = 2000;

    private readonly MapEditorViewModel _map;
    private readonly SceneTreeNavigationSwitches _navigationSwitches;
    private readonly HashSet<object> _expanded = [];
    private readonly Dictionary<object, SceneTreeRow> _rowByItem = new(ReferenceEqualityComparer.Instance);
    private string _filter = string.Empty;
    private SceneTreeEntry? _selectedRow;
    private bool _rebuildPending;
    private bool _syncing;
    private bool _isListChanging;
    private bool _disposed;

    public SceneTreeViewModel(MapEditorViewModel map)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _navigationSwitches = new SceneTreeNavigationSwitches(map);
        Selection.SelectionChanged += OnListSelectionChanged;
        foreach (var group in map.Outline)
        {
            group.Children.CollectionChanged += OnChildrenChanged;
        }
        _map.PropertyChanged += OnMapPropertyChanged;
        ExpandForMode(map.Mode);
        Rebuild();
    }

    public AvaloniaList<SceneTreeEntry> Rows { get; } = [];
    public bool IsFiltering => _filter.Length > 0;
    public bool HasNoMatches => IsFiltering && Rows.Count == 0;

    /// <summary>Raised with a row index when the selection came from elsewhere and should scroll into view.</summary>
    public event Action<int>? RevealRequested;

    public string Filter
    {
        get => _filter;
        set
        {
            value = (value ?? string.Empty).Trim();
            if (_filter == value)
            {
                return;
            }
            _filter = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsFiltering));
            Rebuild();
            if (!IsFiltering)
            {
                Reveal(_map.SelectedOutlineItem);
            }
        }
    }

    /// <summary>The selected rows of the list. It can have several.</summary>
    public SelectionModel<SceneTreeEntry> Selection { get; } = new() { SingleSelect = false };

    /// <summary>The row of what was selected last.</summary>
    public SceneTreeEntry? SelectedRow => _selectedRow;

    /// <summary>Set while the keys are held that add to a selection, so that rows that are not listed stay.</summary>
    public bool IsAddingToSelection { get; set; }

    private void OnListSelectionChanged(object? sender, SelectionModelSelectionChangedEventArgs<SceneTreeEntry> e)
    {
        if (_syncing)
        {
            return;
        }
        // The row that was picked now comes last, the way it counts as the last selection.
        var picked = ItemsOf(e.SelectedIndexes);
        var items = ItemsOf(Selection.SelectedIndexes).Except(picked, ReferenceEqualityComparer.Instance).ToList();
        if (IsAddingToSelection)
        {
            items.InsertRange(0, _map.SelectedOutlineItems.Where(item => !_rowByItem.ContainsKey(item)));
        }
        items.AddRange(picked);
        // The list cannot be changed while it reports a change, so it is brought in line afterwards. This also
        // takes back what may not be deselected: the switches row is not selectable, and the last row stays.
        _isListChanging = true;
        try
        {
            if (items.Count > 0)
            {
                _map.SelectItems(items);
            }
            SyncSelectedRow();
        }
        finally
        {
            _isListChanging = false;
        }
        Dispatcher.UIThread.Post(SyncSelectedRow);

        // By index, which works also while no list shows the rows.
        object[] ItemsOf(IEnumerable<int> indexes) => indexes
            .Where(index => index >= 0 && index < Rows.Count)
            .Select(index => Rows[index])
            .OfType<SceneTreeRow>()
            .Select(row => row.Item)
            .ToArray();
    }

    public void Toggle(SceneTreeRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        SetExpanded(row, !row.IsExpanded);
    }

    public void SetExpanded(SceneTreeRow row, bool expanded)
    {
        if (IsFiltering || !row.HasChildren || row.IsExpanded == expanded)
        {
            return;
        }

        var index = Rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        var key = ExpansionKey(row.Item);
        // Rows that leave the list must not leave the selection.
        _syncing = true;
        try
        {
            if (expanded)
            {
                _expanded.Add(key);
                row.IsExpanded = true;
                var added = new List<SceneTreeEntry>();
                AppendChildren(added, row);
                Rows.InsertRange(index + 1, added);
            }
            else
            {
                _expanded.Remove(key);
                row.IsExpanded = false;
                var end = index + 1;
                while (end < Rows.Count && DepthOf(Rows[end]) > row.Depth)
                {
                    end++;
                }
                for (var i = index + 1; i < end; i++)
                {
                    Release(Rows[i]);
                }
                Rows.RemoveRange(index + 1, end - index - 1);
            }
        }
        finally
        {
            _syncing = false;
        }
        SyncSelectedRow();
    }

    /// <summary>Opens the group a mode works on and closes the others.</summary>
    public void ShowMode(EditorMode mode)
    {
        ExpandForMode(mode);
        Rebuild();
        Reveal(_map.SelectedOutlineItem, expand: false);
    }

    public void CollapseAll()
    {
        _expanded.Clear();
        Rebuild();
    }

    /// <summary>Finds objects by name, hash or type, best matches first.</summary>
    public IReadOnlyList<SceneTreeMatch> Search(string query, int limit)
    {
        query = Normalize(query);
        var matches = new List<SceneTreeMatch>();
        if (query.Length == 0)
        {
            return matches;
        }
        foreach (var group in _map.Outline)
        {
            foreach (var item in Descendants(group))
            {
                var (title, detail) = SceneTreeText.Describe(item);
                if (Matches(item, query))
                {
                    var name = Normalize(title);
                    var rank = name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0
                        : name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
                    matches.Add(new SceneTreeMatch(item, group.Layer, title, detail, rank));
                }
            }
        }
        return matches.OrderBy(match => match.Rank).Take(limit).ToArray();
    }

    public void Rebuild()
    {
        _rebuildPending = false;
        if (_disposed)
        {
            return;
        }

        var rows = new List<SceneTreeEntry>();
        var previous = new Dictionary<object, SceneTreeRow>(_rowByItem, ReferenceEqualityComparer.Instance);
        _rowByItem.Clear();
        if (IsFiltering)
        {
            var query = Normalize(_filter);
            foreach (var group in _map.Outline)
            {
                var found = new List<(object Item, int Depth, bool Open)>();
                Collect(group, 0, query, found);
                foreach (var (item, depth, open) in found)
                {
                    if (rows.Count >= MaximumFilteredRows)
                    {
                        break;
                    }
                    var row = GetRow(item, group.Layer, depth, previous);
                    row.HasChildren = open;
                    row.IsExpanded = open;
                    rows.Add(row);
                }
            }
        }
        else
        {
            foreach (var group in _map.Outline)
            {
                AppendRow(rows, group, group.Layer, 0, previous);
            }
        }

        foreach (var stale in previous.Values)
        {
            stale.Dispose();
        }

        _syncing = true;
        try
        {
            Rows.Clear();
            Rows.AddRange(rows);
        }
        finally
        {
            _syncing = false;
        }
        OnPropertyChanged(nameof(HasNoMatches));
        SyncSelectedRow();
    }

    private void Reveal(object? item, bool expand = true)
    {
        if (item == null)
        {
            return;
        }
        if (_rebuildPending)
        {
            Rebuild();
        }
        if (expand && !IsFiltering && !_rowByItem.ContainsKey(item) && FindPath(item) is { } path)
        {
            foreach (var ancestor in path)
            {
                _expanded.Add(ExpansionKey(ancestor));
            }
            Rebuild();
        }
        SyncSelectedRow();
        if (_rowByItem.TryGetValue(item, out var row))
        {
            RevealRequested?.Invoke(Rows.IndexOf(row));
        }
    }

    /// <summary>Selects the rows of what is selected on the map.</summary>
    private void SyncSelectedRow()
    {
        if (_disposed)
        {
            return;
        }
        _selectedRow = _map.SelectedOutlineItem is { } item ? _rowByItem.GetValueOrDefault(item) : null;
        OnPropertyChanged(nameof(SelectedRow));
        if (_isListChanging)
        {
            return;
        }

        var wanted = _map.SelectedOutlineItems
            .Select(selected => _rowByItem.GetValueOrDefault(selected))
            .OfType<SceneTreeEntry>()
            .ToHashSet();
        var indexes = new List<int>(wanted.Count);
        for (var index = 0; index < Rows.Count && indexes.Count < wanted.Count; index++)
        {
            if (wanted.Contains(Rows[index]))
            {
                indexes.Add(index);
            }
        }
        // A change of the same rows would move the start of a range that is selected with Shift.
        if (Selection.SelectedIndexes.Order().SequenceEqual(indexes))
        {
            return;
        }
        _syncing = true;
        try
        {
            using var batch = Selection.BatchUpdate();
            Selection.Clear();
            foreach (var index in indexes)
            {
                Selection.Select(index);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>Opens the groups that hide selected rows.</summary>
    private void ExpandTo(IReadOnlyList<object> items)
    {
        if (IsFiltering)
        {
            return;
        }
        if (_rebuildPending)
        {
            Rebuild();
        }
        var added = false;
        foreach (var item in items.Where(item => !_rowByItem.ContainsKey(item)).ToArray())
        {
            foreach (var ancestor in FindPath(item) ?? [])
            {
                added |= _expanded.Add(ExpansionKey(ancestor));
            }
        }
        if (added)
        {
            Rebuild();
        }
    }

    private void ExpandForMode(EditorMode mode)
    {
        OutlineLayer? layer = mode switch
        {
            EditorMode.Scene => OutlineLayer.Placements,
            EditorMode.Collision => OutlineLayer.Collision,
            EditorMode.Lighting => OutlineLayer.Lights,
            EditorMode.Navigation => OutlineLayer.Navigation,
            _ => null
        };
        if (layer == null)
        {
            return;
        }
        foreach (var group in _map.Outline)
        {
            if (group.Layer == layer)
            {
                _expanded.Add(ExpansionKey(group));
            }
            else
            {
                _expanded.Remove(ExpansionKey(group));
            }
        }
    }

    private void AppendRow(
        List<SceneTreeEntry> output,
        object item,
        OutlineLayer layer,
        int depth,
        Dictionary<object, SceneTreeRow>? previous = null)
    {
        var row = GetRow(item, layer, depth, previous);
        row.HasChildren = HasChildren(item);
        row.IsExpanded = row.HasChildren && _expanded.Contains(ExpansionKey(item));
        output.Add(row);
        if (row.IsExpanded)
        {
            AppendChildren(output, row, previous);
        }
    }

    private void AppendChildren(
        List<SceneTreeEntry> output,
        SceneTreeRow parent,
        Dictionary<object, SceneTreeRow>? previous = null)
    {
        if (parent.Item is MapOutlineGroup { Layer: OutlineLayer.Navigation })
        {
            output.Add(_navigationSwitches);
        }
        foreach (var child in ChildrenOf(parent.Item))
        {
            AppendRow(output, child, parent.Layer, parent.Depth + 1, previous);
        }
    }

    private SceneTreeRow GetRow(
        object item,
        OutlineLayer layer,
        int depth,
        Dictionary<object, SceneTreeRow>? previous)
    {
        if (previous == null || !previous.Remove(item, out var row) || row.Depth != depth)
        {
            row = new SceneTreeRow(this, item, layer, depth);
        }
        _rowByItem[item] = row;
        return row;
    }

    private void Release(SceneTreeEntry entry)
    {
        if (entry is SceneTreeRow row)
        {
            _rowByItem.Remove(row.Item);
            row.Dispose();
        }
    }

    private static int DepthOf(SceneTreeEntry entry) => entry is SceneTreeRow row ? row.Depth : 1;

    private static bool Collect(
        object item,
        int depth,
        string query,
        List<(object Item, int Depth, bool Open)> output)
    {
        var start = output.Count;
        output.Add((item, depth, false));
        var childMatches = false;
        // Polygons number in the hundreds of thousands and carry no names worth searching.
        if (item is not CollisionPrimViewModel)
        {
            foreach (var child in ChildrenOf(item))
            {
                childMatches |= Collect(child, depth + 1, query, output);
            }
        }
        if (childMatches)
        {
            output[start] = (item, depth, true);
            return true;
        }
        if (Matches(item, query))
        {
            return true;
        }
        output.RemoveAt(start);
        return false;
    }

    private static bool Matches(object item, string query)
    {
        var (title, detail) = SceneTreeText.Describe(item);
        return Contains(title) || Contains(detail) || item switch
        {
            PlacementEntity placement => Contains(placement.ModelHashText) || Contains(placement.DisplayName),
            CollisionEffectViewModel effect => Contains(effect.NameText),
            _ => false
        };

        bool Contains(string text) => Normalize(text).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string text) => text.Replace("#", string.Empty).Trim();

    private static IEnumerable<object> Descendants(object item)
    {
        foreach (var child in ChildrenOf(item))
        {
            yield return child;
            if (child is CollisionPrimViewModel)
            {
                continue;
            }
            foreach (var nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    private List<object>? FindPath(object target)
    {
        var path = new List<object>();
        switch (target)
        {
            case CollisionGeoPrimViewModel polygon:
                path.Add(polygon.ParentPrim);
                AddBlock(polygon.ParentPrim);
                return path;
            case CollisionPrimViewModel prim:
                AddBlock(prim);
                return path;
            case CollisionEffectViewModel effect:
                for (var parent = effect.Parent; parent != null; parent = parent.Parent)
                {
                    path.Add(parent);
                }
                path.Add(Group(OutlineLayer.Effects));
                return path;
        }

        foreach (var group in _map.Outline)
        {
            if (group.Layer is OutlineLayer.Collision or OutlineLayer.Effects)
            {
                if (target is CollisionBlockViewModel && group.Layer == OutlineLayer.Collision)
                {
                    return [group];
                }
                continue;
            }
            if (Find(group))
            {
                return path;
            }
        }
        return null;

        MapOutlineGroup Group(OutlineLayer layer) => _map.Outline.First(group => group.Layer == layer);

        void AddBlock(CollisionPrimViewModel prim)
        {
            if (prim.ParentBlock is { } block)
            {
                path.Add(block);
            }
            path.Add(Group(OutlineLayer.Collision));
        }

        bool Find(object item)
        {
            foreach (var child in ChildrenOf(item))
            {
                if (ReferenceEquals(child, target) || Find(child))
                {
                    path.Add(item);
                    return true;
                }
            }
            return false;
        }
    }

    private static bool HasChildren(object item) => item switch
    {
        MapOutlineGroup group => group.Children.Count > 0,
        StageBranchOutline branch => branch.Models.Count > 0,
        CollisionBlockViewModel block => block.Prims.Count > 0,
        CollisionPrimViewModel prim => prim.Children.Count > 0,
        CollisionEffectViewModel effect => effect.Children.Any(child => child.IsInMode),
        LightFileOutline file => file.Children.Count > 0,
        LightGroupOutline group => group.Children.Count > 0,
        NavigationOutlineItem navigation => navigation.Children.Count > 0,
        _ => false
    };

    private static IEnumerable<object> ChildrenOf(object item) => item switch
    {
        MapOutlineGroup group => group.Children,
        StageBranchOutline branch => branch.Models,
        CollisionBlockViewModel block => block.Prims,
        CollisionPrimViewModel prim => prim.Children,
        CollisionEffectViewModel effect => effect.Children.Where(child => child.IsInMode),
        LightFileOutline file => file.Children,
        LightGroupOutline group => group.Children,
        NavigationOutlineItem navigation => navigation.Children,
        _ => []
    };

    /// <summary>
    /// Stage model, light and navigation outlines are recreated after every structural edit, so they are
    /// remembered by what they stand for instead of by reference.
    /// </summary>
    private static object ExpansionKey(object item) => item switch
    {
        StageBranchOutline branch => ("stage branch", branch.Branch),
        LightFileOutline file => ("light file", file.Session.Path.ToString()),
        LightGroupOutline group => ("light group", group.Group),
        NavigationOutlineItem navigation => ("navigation", navigation.Key),
        _ => item
    };

    private void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_rebuildPending)
        {
            return;
        }
        _rebuildPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_rebuildPending)
            {
                Rebuild();
            }
        }, DispatcherPriority.Normal);
    }

    private void OnMapPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // What was picked in the list is in view already, and its rows must not change now.
        if (_isListChanging)
        {
            return;
        }
        if (e.PropertyName == nameof(MapEditorViewModel.SelectedOutlineItems))
        {
            ExpandTo(_map.SelectedOutlineItems);
            SyncSelectedRow();
            return;
        }
        if (e.PropertyName != nameof(MapEditorViewModel.SelectedOutlineItem))
        {
            return;
        }
        if (_selectedRow is SceneTreeRow row && ReferenceEquals(row.Item, _map.SelectedOutlineItem))
        {
            return;
        }
        if (_map.SelectedOutlineItem is { } item)
        {
            Reveal(item);
        }
        else
        {
            SyncSelectedRow();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _map.PropertyChanged -= OnMapPropertyChanged;
        Selection.SelectionChanged -= OnListSelectionChanged;
        foreach (var group in _map.Outline)
        {
            group.Children.CollectionChanged -= OnChildrenChanged;
        }
        foreach (var row in _rowByItem.Values)
        {
            row.Dispose();
        }
        _rowByItem.Clear();
    }
}

public sealed record SceneTreeMatch(object Item, OutlineLayer Layer, string Title, string Detail, int Rank);
