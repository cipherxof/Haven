using System;
using System.Collections.Generic;
using System.Linq;

namespace HavenStudio.Services;

public sealed class EditHistory
{
    internal sealed record Entry(string Description, Action Undo, Action Redo, object? Owner = null);

    private sealed class PendingEntry
    {
        public PendingEntry(string description, Action undo)
        {
            Description = description;
            Undo = undo;
        }

        public string Description { get; }
        public Action Undo { get; }
        public Action? Redo { get; set; }
    }

    private readonly List<Entry> _undo = [];
    private readonly List<Entry> _redo = [];
    private readonly int _capacity;
    private PendingEntry? _pending;
    private Group? _group;

    public EditHistory(int capacity = 100)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _capacity = capacity;
    }

    public bool CanUndo => _undo.Count > 0 && _group == null;
    public bool CanRedo => _redo.Count > 0 && _group == null;
    public int Count => _undo.Count;
    public string? UndoDescription => _undo.Count == 0 ? null : _undo[^1].Description;
    public string? RedoDescription => _redo.Count == 0 ? null : _redo[^1].Description;
    public bool IsCoalescing => _pending != null;

    public event Action? Changed;

    /// <summary>
    /// Runs after a new edit, before it becomes a step. It can change what depends on the edit, and returns how to undo
    /// and redo that, which then belongs to the same step.
    /// </summary>
    internal Func<string, Entry?>? Follow { get; set; }

    public void Execute(string description, Action execute, Action undo, object? owner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(undo);

        execute();
        RecordApplied(description, undo, execute, owner);
    }

    public void RecordApplied(string description, Action undo, Action redo, object? owner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(redo);

        CancelCoalesced();
        var entry = new Entry(description, undo, redo, owner);
        if (_group != null)
        {
            _group.Entries.Add(entry);
            return;
        }
        AddUndo(WithFollowing(entry));
        _redo.Clear();
        Changed?.Invoke();
    }

    /// <summary>
    /// Makes one step of all edits that are recorded until the group is completed. A group that is disposed before that
    /// takes its edits back.
    /// </summary>
    public Group BeginGroup(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (_group != null)
        {
            throw new InvalidOperationException("Another group of edits is active.");
        }
        return _group = new Group(this, description);
    }

    public sealed class Group : IDisposable
    {
        private readonly EditHistory _history;
        private readonly string _description;

        internal Group(EditHistory history, string description)
        {
            _history = history;
            _description = description;
        }

        private bool IsActive => ReferenceEquals(_history._group, this);
        internal List<Entry> Entries { get; } = [];

        public void Complete()
        {
            if (!IsActive)
            {
                return;
            }
            _history._group = null;
            if (Entries.Count > 0)
            {
                _history.RecordApplied(_description, Undo, Redo);
            }
        }

        public void Dispose()
        {
            if (IsActive)
            {
                _history._group = null;
                Undo();
            }
        }

        private void Undo() => UndoAll(Entries);
        private void Redo() => RedoAll(Entries);
    }

    private Entry WithFollowing(Entry entry) => Follow?.Invoke(entry.Description) is { } following
        ? entry with { Undo = () => UndoAll([entry, following]), Redo = () => RedoAll([entry, following]) }
        : entry;

    private static void UndoAll(IReadOnlyList<Entry> steps) =>
        Run(steps.Reverse().ToArray(), entry => entry.Undo, entry => entry.Redo);

    private static void RedoAll(IReadOnlyList<Entry> steps) => Run(steps, entry => entry.Redo, entry => entry.Undo);

    /// <summary>Runs all steps. When one fails, those before it are taken back, so that they stay whole.</summary>
    private static void Run(IReadOnlyList<Entry> steps, Func<Entry, Action> run, Func<Entry, Action> takeBack)
    {
        var done = 0;
        try
        {
            for (; done < steps.Count; done++)
            {
                run(steps[done])();
            }
        }
        catch
        {
            while (done > 0)
            {
                takeBack(steps[--done])();
            }
            throw;
        }
    }

    public void BeginCoalesced(string description, Action undo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(undo);

        CancelCoalesced();
        _pending = new PendingEntry(description, undo);
    }

    public void UpdateCoalesced(Action redo)
    {
        ArgumentNullException.ThrowIfNull(redo);
        if (_pending == null)
        {
            throw new InvalidOperationException("No coalesced edit is active.");
        }

        _pending.Redo = redo;
    }

    public bool CommitCoalesced()
    {
        var pending = _pending;
        _pending = null;
        if (pending?.Redo == null)
        {
            return false;
        }

        AddUndo(WithFollowing(new Entry(pending.Description, pending.Undo, pending.Redo)));
        _redo.Clear();
        Changed?.Invoke();
        return true;
    }

    public void CancelCoalesced()
    {
        _pending = null;
    }

    public bool Undo()
    {
        CancelCoalesced();
        if (!CanUndo)
        {
            return false;
        }

        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        try
        {
            entry.Undo();
        }
        catch
        {
            _undo.Add(entry);
            throw;
        }

        _redo.Add(entry);
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        CancelCoalesced();
        if (!CanRedo)
        {
            return false;
        }

        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        try
        {
            entry.Redo();
        }
        catch
        {
            _redo.Add(entry);
            throw;
        }

        AddUndo(entry);
        Changed?.Invoke();
        return true;
    }

    public void RemoveOwner(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        int removed = _undo.RemoveAll(entry => Equals(entry.Owner, owner));
        removed += _redo.RemoveAll(entry => Equals(entry.Owner, owner));
        if (removed > 0) Changed?.Invoke();
    }

    public void Clear()
    {
        _pending = null;
        _group?.Entries.Clear();
        if (_undo.Count == 0 && _redo.Count == 0)
        {
            return;
        }

        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }

    private void AddUndo(Entry entry)
    {
        _undo.Add(entry);
        if (_undo.Count > _capacity)
        {
            _undo.RemoveAt(0);
        }
    }
}
