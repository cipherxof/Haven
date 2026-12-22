using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Geo;
using HavenStudio.Formats.Lit;

namespace HavenStudio.Mcp;

/// <summary>The numbers that an agent gets for what is in a stage.</summary>
public sealed class StageIds
{
    public IdMap<PlacedModelReference> Objects { get; } = new();
    public IdMap<GeoEffect> Markers { get; } = new();
    public IdMap<GeoBlock> Blocks { get; } = new();
    /// <summary>Lights, and the files for their global lights.</summary>
    public IdMap<object> Lights { get; } = new();
    public IdMap<LitGroup> LightGroups { get; } = new();

    public void Clear()
    {
        Objects.Clear();
        Markers.Clear();
        Blocks.Clear();
        Lights.Clear();
        LightGroups.Clear();
    }
}

/// <summary>
/// Numbers for things that have no lasting name in the files. A number is never used again, so an old one cannot
/// mean something else.
/// </summary>
public sealed class IdMap<T> where T : class
{
    private readonly Dictionary<T, int> _ids = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, T> _items = [];
    private int _last;

    public int GetId(T item)
    {
        if (!_ids.TryGetValue(item, out var id))
        {
            id = ++_last;
            _ids[item] = id;
            _items[id] = item;
        }
        return id;
    }

    public bool TryGet(int id, [NotNullWhen(true)] out T? item) => _items.TryGetValue(id, out item);

    /// <summary>Makes all numbers invalid.</summary>
    public void Clear()
    {
        _ids.Clear();
        _items.Clear();
    }
}
