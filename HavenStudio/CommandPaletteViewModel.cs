using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using HavenStudio.Editors;

namespace HavenStudio;

/// <summary>Something the palette can run. Layer is set for scene objects and null for commands.</summary>
public sealed record PaletteEntry(string Title, string Detail, Action Run, OutlineLayer? Layer = null)
{
    public bool IsCommand => Layer == null;
    public OutlineLayer IconLayer => Layer.GetValueOrDefault();
}

/// <summary>Search box that finds scene objects and runs editor commands (Ctrl+K).</summary>
public sealed class CommandPaletteViewModel : INotifyPropertyChanged
{
    private const int MaximumResults = 60;
    private const int MaximumStages = 8;

    private readonly SceneTreeViewModel _tree;
    private readonly Action<SceneTreeMatch> _openMatch;
    private IReadOnlyList<PaletteEntry> _commands = [];
    private IReadOnlyList<PaletteEntry> _stages = [];
    private string _query = string.Empty;
    private bool _isOpen;
    private int _selectedIndex;

    public CommandPaletteViewModel(SceneTreeViewModel tree, Action<SceneTreeMatch> openMatch)
    {
        _tree = tree;
        _openMatch = openMatch;
    }

    public IReadOnlyList<PaletteEntry> Results { get; private set; } = [];
    public bool HasNoResults => _isOpen && Results.Count == 0;

    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            _isOpen = value;
            OnPropertyChanged();
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            value ??= string.Empty;
            if (_query == value)
            {
                return;
            }
            _query = value;
            OnPropertyChanged();
            Refresh();
        }
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (_selectedIndex == value)
            {
                return;
            }
            _selectedIndex = value;
            OnPropertyChanged();
        }
    }

    public void SetCommands(IReadOnlyList<PaletteEntry> commands) => _commands = commands;

    /// <summary>Stages of the game. There are many, so they are only listed once something is typed.</summary>
    public void SetStages(IReadOnlyList<PaletteEntry> stages) => _stages = stages;

    public void Open()
    {
        _query = string.Empty;
        OnPropertyChanged(nameof(Query));
        IsOpen = true;
        Refresh();
    }

    public void Close()
    {
        IsOpen = false;
        Results = [];
        OnPropertyChanged(nameof(Results));
        OnPropertyChanged(nameof(HasNoResults));
    }

    public void MoveSelection(int step)
    {
        if (Results.Count > 0)
        {
            SelectedIndex = (Math.Max(SelectedIndex, 0) + step + Results.Count) % Results.Count;
        }
    }

    public void RunSelected()
    {
        if (SelectedIndex < 0 || SelectedIndex >= Results.Count)
        {
            return;
        }
        var entry = Results[SelectedIndex];
        Close();
        entry.Run();
    }

    private void Refresh()
    {
        var query = _query.Trim();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var commands = _commands.Where(IsMatch).Concat(
            words.Length > 0 ? _stages.Where(IsMatch).Take(MaximumStages) : []);
        var objects = _tree.Search(query, MaximumResults).Select(match =>
            new PaletteEntry(match.Title, match.Detail, () => _openMatch(match), match.Layer));
        Results = commands.Concat(objects).Take(MaximumResults).ToArray();
        OnPropertyChanged(nameof(Results));
        OnPropertyChanged(nameof(HasNoResults));
        _selectedIndex = Results.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(SelectedIndex));

        bool IsMatch(PaletteEntry entry) =>
            words.All(word => entry.Title.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
