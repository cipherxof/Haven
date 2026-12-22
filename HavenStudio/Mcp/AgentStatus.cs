using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace HavenStudio.Mcp;

/// <summary>What the user of a window sees of the agents that work there.</summary>
public sealed class AgentStatus : INotifyPropertyChanged
{
    private const int LongestName = 40;

    private readonly Dictionary<MapSession, string> _names = [];
    private MapSession? _editing;

    /// <summary>Whether an agent changes the map right now. Edits of the user at the same time would get lost.</summary>
    public bool IsEditing => _editing != null;

    public bool IsConnected => _names.Count > 0;

    public string Text => _editing != null
        ? $"{_names[_editing]} is editing…"
        : _names.Count switch
        {
            0 => string.Empty,
            1 => $"{_names.Values.Single()} is connected",
            _ => $"{_names.Count} agents are connected"
        };

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Connect(MapSession session, string? name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "An agent" : name.Trim();
        name = name.Length > LongestName ? name[..LongestName] : name;
        if (_names.GetValueOrDefault(session) != name)
        {
            _names[session] = name;
            Update();
        }
    }

    internal void Disconnect(MapSession session)
    {
        EndEdit(session);
        if (_names.Remove(session))
        {
            Update();
        }
    }

    internal void BeginEdit(MapSession session)
    {
        _names.TryAdd(session, "An agent");
        _editing = session;
        Update();
    }

    internal void EndEdit(MapSession session)
    {
        if (_editing == session)
        {
            _editing = null;
            Update();
        }
    }

    private void Update() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
