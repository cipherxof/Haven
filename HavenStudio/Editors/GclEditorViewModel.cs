using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AvaloniaEdit.Document;
using HavenStudio.Editors.GcxEditing;
using HavenStudio.Formats.Gcl;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors;

/// <summary>A problem or a found use, shown in the list below the script.</summary>
public sealed record GclResultItem(
    GclSeverity? Severity,
    string Message,
    string Position,
    GclLocation Location,
    GclDiagnostic? Diagnostic = null)
{
    public bool IsError => Severity == GclSeverity.Error;
    public bool IsWarning => Severity == GclSeverity.Warning;
    public bool IsHint => Severity is GclSeverity.Hint or null;
    public string? FixText => Diagnostic?.Replacement is { } text ? $"Use {text}" : null;
}

/// <summary>Why the text needs attention before it can be used.</summary>
public enum GclTextState
{
    Ready,
    /// <summary>The script cannot be shown as text at all.</summary>
    Unreadable,
    /// <summary>The text does not build back to the same file, so it is only shown until the user decides to edit it.</summary>
    ReadOnly,
    /// <summary>The map or the hex editor changed the script while the text had unapplied edits.</summary>
    Conflict
}

/// <summary>
/// The open script as text. Edits stay here until they compile and are applied to the document that the map editor
/// and the hex editor share.
/// </summary>
public sealed class GclEditorViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly TimeSpan AnalysisDelay = TimeSpan.FromMilliseconds(350);

    private readonly GcxDocumentSession _session;
    private readonly GclLanguageStore _language;
    private readonly Action<byte[]> _apply;
    private Task _refresh = Task.CompletedTask;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private CancellationTokenSource? _analysisCancellation;
    private GclAnalysis? _lastGood;
    private byte[] _font = [];
    private int _revision = -1;
    private int _edits;
    private bool _isLoadingText;
    private bool _disposed;
    private string _filter = string.Empty;
    private string _stateText = string.Empty;
    private (string Title, IReadOnlyList<GclResultItem> Items)? _uses;

    public GclEditorViewModel(GcxDocumentSession session, GclLanguageStore language, Action<byte[]> apply)
    {
        _session = session;
        _language = language;
        _apply = apply;
        Script.Changed += OnTextChanged;
        Resources.Changed += OnTextChanged;
        _language.Changed += OnLanguageChanged;
    }

    public TextDocument Script { get; } = new();
    public TextDocument Resources { get; } = new();
    public GclLanguageData Language => _language.Data;

    /// <summary>What is known about the current text. It lags behind while the user types.</summary>
    public GclAnalysis? Analysis { get; private set; }
    /// <summary>The latest analysis of text without syntax errors, for suggestions and explanations.</summary>
    public GclAnalysis? References => _lastGood ?? Analysis;

    public GclTextState State { get; private set; }
    public string StateText => _stateText;
    public bool HasNotice => State != GclTextState.Ready;
    public bool IsConflict => State == GclTextState.Conflict;
    public bool IsEditable => State is GclTextState.Ready or GclTextState.Conflict && _session.HasDocument;
    public bool IsReadOnly => !IsEditable;
    public bool CanEditAnyway => State == GclTextState.ReadOnly;
    public bool IsLoading { get; private set; }
    public bool HasPendingEdits { get; private set; }
    /// <summary>Why the latest <see cref="ApplyAsync"/> failed.</summary>
    public string ApplyError { get; private set; } = string.Empty;

    public string Filter
    {
        get => _filter;
        set
        {
            _filter = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Outline));
        }
    }

    public IReadOnlyList<GclOutlineItem> Outline => Analysis == null ? [] : Analysis.Outline
        .Where(item => item.Title.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
            item.Summary.Contains(_filter, StringComparison.OrdinalIgnoreCase))
        .ToArray();

    public IReadOnlyList<GclResultItem> Problems { get; private set; } = [];
    public IReadOnlyList<GclResultItem> Results => _uses?.Items ?? Problems;
    public string ResultsTitle => _uses?.Title ?? $"Problems ({Problems.Count})";
    public bool HasResults => Results.Count > 0;
    public bool IsShowingUses => _uses != null;

    public string StatusText
    {
        get
        {
            if (IsLoading)
            {
                return "Reading the script…";
            }
            if (Analysis == null || State == GclTextState.Unreadable)
            {
                return string.Empty;
            }
            var errors = Problems.Count(problem => problem.IsError);
            var warnings = Problems.Count(problem => problem.IsWarning);
            if (errors > 0)
            {
                return $"Line {Analysis.Diagnostics[0].Line}: {Analysis.Diagnostics[0].Message}";
            }
            var result = warnings == 0 ? "Compiles" : $"Compiles with {warnings} warning{(warnings == 1 ? "" : "s")}";
            return $"{result}, {Analysis.Compiled?.Length ?? 0:N0} bytes";
        }
    }

    /// <summary>Raised after <see cref="Analysis"/> changed.</summary>
    public event Action? AnalysisChanged;
    public event Action<GclLocation>? NavigationRequested;
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Shows the current document, unless the text already belongs to it.</summary>
    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        // A load that is under way continues until it has the latest document.
        if (_refresh.IsCompleted)
        {
            _refresh = LoadDocumentAsync(cancellationToken);
        }
        return _refresh;
    }

    private async Task LoadDocumentAsync(CancellationToken cancellationToken)
    {
        while (!_disposed && !IsLoading && _session.Revision != _revision)
        {
            if (!_session.HasDocument)
            {
                _revision = _session.Revision;
                Show(GclSource.Empty, null, GclTextState.Ready, string.Empty);
                return;
            }
            if (HasPendingEdits)
            {
                SetState(
                    GclTextState.Conflict,
                    "The script was also changed on the map or as bytes. Load those changes, or keep this text instead.");
                return;
            }

            var revision = _session.Revision;
            var bytes = _session.ToBytes()!;
            var names = _language.Names;
            IsLoading = true;
            OnPropertyChanged(nameof(StatusText));
            try
            {
                var (source, analysis, error) = await Task.Run(() => Load(bytes, names, cancellationToken), cancellationToken);
                if (_disposed || revision != _session.Revision || HasPendingEdits)
                {
                    // The document changed again meanwhile.
                    continue;
                }
                _revision = revision;
                if (analysis == null)
                {
                    Show(source, null, GclTextState.Unreadable, $"This script cannot be shown as text. {error}");
                }
                else if (error != null)
                {
                    Show(source, analysis, GclTextState.ReadOnly, error);
                }
                else
                {
                    Show(source, analysis, GclTextState.Ready, string.Empty);
                }
            }
            finally
            {
                IsLoading = false;
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    /// <summary>Compiles the text and puts it into the document. Returns false when it has errors or a conflict.</summary>
    public async Task<bool> ApplyAsync(CancellationToken cancellationToken = default)
    {
        while (HasPendingEdits)
        {
            if (_session.Revision != _revision)
            {
                await RefreshAsync(cancellationToken);
                ApplyError = "The script was changed as text and on the map. Open Scripting and choose which one to keep.";
                return false;
            }

            var edits = _edits;
            var source = CurrentSource();
            var names = _language.Names;
            var analysis = await Task.Run(() => GclAnalysis.Run(source, names, cancellationToken), cancellationToken);
            if (edits != _edits)
            {
                continue;
            }
            Publish(analysis);
            if (analysis.Compiled == null)
            {
                var error = analysis.Diagnostics[0];
                ApplyError = $"The script has an error in {(error.IsInResources ? "resource " : "")}line {error.Line}: {error.Message}";
                return false;
            }

            _apply(analysis.Compiled);
            _revision = _session.Revision;
            SetPendingEdits(false);
        }
        return true;
    }

    /// <summary>Drops the edits of the text and shows the document again.</summary>
    public Task DiscardEditsAsync()
    {
        SetPendingEdits(false);
        _revision = -1;
        return RefreshAsync();
    }

    /// <summary>The text with edits that are not in the document yet. Null when there are none.</summary>
    public UnsavedScript? CopyPendingEdits() => HasPendingEdits && _session.CurrentPath is { } path
        ? new UnsavedScript(path, Script.Text, Resources.Text, _session.Revision != _revision)
        : null;

    /// <summary>Puts edits from <see cref="CopyPendingEdits"/> back into the text of the same document.</summary>
    public Task RestorePendingEditsAsync(UnsavedScript edits)
    {
        EditAnyway();
        ReplaceChangedPart(Script, edits.Script);
        ReplaceChangedPart(Resources, edits.Resources);
        if (!edits.IsConflict)
        {
            return Task.CompletedTask;
        }
        _revision = -1;
        return RefreshAsync();
    }

    /// <summary>Forgets the text because another script is being opened.</summary>
    public void Reset()
    {
        _analysisCancellation?.Cancel();
        SetPendingEdits(false);
        _revision = -1;
        Show(GclSource.Empty, null, GclTextState.Ready, string.Empty);
    }

    /// <summary>Resolves a conflict in favour of the text.</summary>
    public void KeepEdits()
    {
        _revision = _session.Revision;
        SetState(GclTextState.Ready, string.Empty);
    }

    /// <summary>Allows edits although the text does not build back to the same file.</summary>
    public void EditAnyway()
    {
        if (CanEditAnyway)
        {
            SetState(GclTextState.Ready, string.Empty);
        }
    }

    public void Navigate(GclLocation location) => NavigationRequested?.Invoke(location);

    public void Navigate(GclOutlineItem item) => Navigate(new GclLocation(item.Offset, false));

    /// <summary>Lists the calls of the proc at a position: a reference to it, or the proc around the position.</summary>
    public void ShowUses(int offset)
    {
        if (References is not { } references)
        {
            return;
        }
        var word = GclLanguageService.FindWord(Script.Text, offset)?.Text ?? string.Empty;
        if ((GclLanguageService.ReadProcId(word) is { } id ? references.FindProc(id) : references.FindOutlineItem(offset))
            is not { IsMain: false } proc)
        {
            return;
        }
        ListUses(references, proc.Title, proc.Ids.SelectMany(references.FindUses));
    }

    /// <summary>Lists where the script uses a name, for example that of a marker.</summary>
    /// <returns>The first use. Null when there is none.</returns>
    public GclLocation? ShowUsesOfName(string title, uint hash)
    {
        if (References is not { } references)
        {
            return null;
        }
        var uses = references.References
            .Where(reference => reference.Kind == GclReferenceKind.Word && reference.Value == hash)
            .ToArray();
        return uses.Length == 0 ? null : ListUses(references, title, uses)[0].Location;
    }

    private IReadOnlyList<GclResultItem> ListUses(GclAnalysis analysis, string title, IEnumerable<GclReference> uses)
    {
        var items = uses
            .OrderBy(reference => reference.Token.Offset)
            .Select(reference => new GclResultItem(
                null,
                LineText(analysis.Source.Script, reference.Token.Offset),
                $"{analysis.FindOutlineItem(reference.Token.Offset)?.Title}, line {reference.Token.Line}",
                new GclLocation(reference.Token.Offset, false)))
            .ToArray();
        _uses = ($"Uses of {title} ({items.Length})", items);
        NotifyResults();
        return items;
    }

    /// <summary>Finds a command of the file in the text.</summary>
    /// <param name="script">The name of its script: main, or proc with a number.</param>
    /// <param name="offset">Where the command starts in the bytes of the script.</param>
    /// <returns>The start of the script when the text is not the same as the file. Null when it is not there.</returns>
    public GclLocation? FindCommand(string script, byte[] bytes, int offset)
    {
        if (References is not { } references ||
            references.Outline.FirstOrDefault(item => item.IsMain
                ? script == "main"
                : item.Ids.Any(id => script == $"proc{id}")) is not { } item)
        {
            return null;
        }
        if (HasPendingEdits || State is GclTextState.Unreadable)
        {
            return new GclLocation(item.Offset, false);
        }

        var commands = new List<GclNode>();
        Collect(new GclBytecodeReader(bytes, 0, GclDialect.Mgs4).ReadSequence(bytes.Length));
        if (commands.Find(command => command.Offset == offset) is not { } wanted)
        {
            return new GclLocation(item.Offset, false);
        }
        // The text has the same commands in the same order.
        var index = commands.Where(command => command.Value == wanted.Value).TakeWhile(command => command != wanted).Count();
        var found = references.References
            .Where(reference => reference.Kind == GclReferenceKind.Command && reference.Value == wanted.Value &&
                reference.Token.Offset >= item.Offset && reference.Token.Offset <= item.EndOffset)
            .OrderBy(reference => reference.Token.Offset)
            .Skip(index)
            .Select(reference => reference.Token.Offset)
            .FirstOrDefault(item.Offset);
        return new GclLocation(found, false);

        void Collect(IEnumerable<GclNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.Kind == GclKind.Command)
                {
                    commands.Add(node);
                }
                Collect(node.Arguments);
                Collect(node.Body);
            }
        }
    }

    public void CloseUses()
    {
        _uses = null;
        NotifyResults();
    }

    public void ApplyFix(GclResultItem item)
    {
        if (item.Diagnostic is { Replacement: { } text, IsInResources: false } diagnostic && IsEditable &&
            diagnostic.Line <= Script.LineCount)
        {
            var line = Script.GetLineByNumber(diagnostic.Line);
            if (diagnostic.Column - 1 + diagnostic.Length <= line.Length)
            {
                Script.Replace(line.Offset + diagnostic.Column - 1, diagnostic.Length, text);
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _analysisCancellation?.Cancel();
        _language.Changed -= OnLanguageChanged;
    }

    private GclSource CurrentSource() => new(Script.Text, Resources.Text, _font);

    private static (GclSource Source, GclAnalysis? Analysis, string? Error) Load(
        byte[] bytes,
        GclNames names,
        CancellationToken cancellationToken)
    {
        try
        {
            var container = GclContainer.Read(bytes);
            var source = GclDecompiler.Decompile(container, names, cancellationToken);
            var analysis = GclAnalysis.Run(source, names, cancellationToken);
            return (source, analysis, bytes.AsSpan().SequenceEqual(analysis.Compiled)
                ? null
                : DescribeDifference(container, analysis));
        }
        catch (GclException exception)
        {
            return (GclSource.Empty, null, exception.Message);
        }
    }

    private static string DescribeDifference(GclContainer original, GclAnalysis analysis)
    {
        if (analysis.Compiled == null)
        {
            return $"This text has an error that the original script does not have (line {analysis.Diagnostics[0].Line}). " +
                   "Fix it before you save, or use the hex view.";
        }
        var compiled = GclContainer.Read(analysis.Compiled);
        var changed = original.Slots.Zip(compiled.Slots)
            .Select((pair, slot) => Encode(pair.First.Body).AsSpan().SequenceEqual(Encode(pair.Second.Body)) ? null : NameOf(slot))
            .Append(Encode(original.Main).AsSpan().SequenceEqual(Encode(compiled.Main)) ? null : "main")
            .OfType<string>()
            .ToArray();
        var parts = changed.Length switch
        {
            0 => "the layout of the file, but no proc",
            <= 6 => string.Join(", ", changed),
            _ => $"{string.Join(", ", changed.Take(6))} and {changed.Length - 6} more"
        };
        return $"Building this text does not give exactly the same file. It would also change {parts}.";

        string NameOf(int slot) => $"proc {original.Table.FindIndex(entry => entry.Slot == slot) + 1}";
        static byte[] Encode(GclNode? body) => body == null ? [] : GclBytecodeWriter.Write(body);
    }

    private void Show(GclSource source, GclAnalysis? analysis, GclTextState state, string text)
    {
        _isLoadingText = true;
        _font = source.Font;
        ReplaceChangedPart(Script, source.Script);
        ReplaceChangedPart(Resources, source.Resources);
        _isLoadingText = false;
        _lastGood = null;
        _uses = null;
        SetState(state, text);
        Publish(analysis);
    }

    /// <summary>Changes only the part that differs, which keeps the caret and the folded procs in place.</summary>
    private static void ReplaceChangedPart(TextDocument document, string text)
    {
        var current = document.Text;
        var start = current.AsSpan().CommonPrefixLength(text);
        var end = 0;
        while (end < Math.Min(current.Length, text.Length) - start && current[^(end + 1)] == text[^(end + 1)])
        {
            end++;
        }
        if (start + end < current.Length || start + end < text.Length)
        {
            document.Replace(start, current.Length - start - end, text[start..^end]);
        }
    }

    private void OnTextChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (_isLoadingText)
        {
            return;
        }
        _edits++;
        SetPendingEdits(true);
        _ = AnalyzeLaterAsync();
    }

    private async Task AnalyzeLaterAsync()
    {
        _analysisCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _analysisCancellation = cancellation;
        try
        {
            await Task.Delay(AnalysisDelay, cancellation.Token);
            var source = CurrentSource();
            var names = _language.Names;
            var analysis = await Task.Run(() => GclAnalysis.Run(source, names, cancellation.Token), cancellation.Token);
            if (!cancellation.IsCancellationRequested && !_disposed)
            {
                Publish(analysis);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_analysisCancellation, cancellation))
            {
                _analysisCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private void OnLanguageChanged()
    {
        if (_context == null || SynchronizationContext.Current == _context)
        {
            Reload();
        }
        else
        {
            _context.Post(_ => Reload(), null);
        }

        void Reload()
        {
            OnPropertyChanged(nameof(Language));
            if (HasPendingEdits)
            {
                _ = AnalyzeLaterAsync();
            }
            else if (Analysis != null)
            {
                _revision = -1;
                _ = RefreshAsync();
            }
        }
    }

    private void Publish(GclAnalysis? analysis)
    {
        Analysis = analysis;
        if (analysis is not { Compiled: null })
        {
            _lastGood = analysis;
        }
        Problems = analysis == null ? [] : analysis.Diagnostics
            .Select(diagnostic => new GclResultItem(
                diagnostic.Severity,
                diagnostic.Message,
                $"{(diagnostic.IsInResources ? "Resources, line" : "Line")} {diagnostic.Line}",
                Locate(diagnostic),
                diagnostic))
            .OrderBy(item => item.Severity)
            .ToArray();
        OnPropertyChanged(nameof(Outline));
        NotifyResults();
        AnalysisChanged?.Invoke();
    }

    private GclLocation Locate(GclDiagnostic diagnostic)
    {
        var document = diagnostic.IsInResources ? Resources : Script;
        var line = document.GetLineByNumber(Math.Clamp(diagnostic.Line, 1, document.LineCount));
        return new GclLocation(line.Offset + Math.Min(diagnostic.Column - 1, line.Length), diagnostic.IsInResources);
    }

    private static string LineText(string text, int offset)
    {
        var start = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
        var end = text.IndexOf('\n', offset);
        return text[start..(end < 0 ? text.Length : end)].Trim();
    }

    private void SetState(GclTextState state, string text)
    {
        State = state;
        _stateText = text;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(HasNotice));
        OnPropertyChanged(nameof(IsConflict));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(CanEditAnyway));
        OnPropertyChanged(nameof(StatusText));
    }

    private void SetPendingEdits(bool value)
    {
        if (HasPendingEdits != value)
        {
            HasPendingEdits = value;
            OnPropertyChanged(nameof(HasPendingEdits));
        }
    }

    private void NotifyResults()
    {
        OnPropertyChanged(nameof(Problems));
        OnPropertyChanged(nameof(Results));
        OnPropertyChanged(nameof(ResultsTitle));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(IsShowingUses));
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
