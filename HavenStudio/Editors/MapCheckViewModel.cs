using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.MapCheck;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>The list of what is wrong with the open map. It stays open while the user fixes things.</summary>
public sealed class MapCheckViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<MapCheckViewModel>();

    private readonly MainWindowViewModel _editors;
    private readonly IReadOnlyList<IMapCheck> _checks;
    private CancellationTokenSource? _running;
    /// <summary>The stage that the list is about.</summary>
    private IWorkspaceCatalog? _stage;

    /// <param name="checks">The default is all of them.</param>
    public MapCheckViewModel(MainWindowViewModel editors, IReadOnlyList<IMapCheck>? checks = null)
    {
        _editors = editors ?? throw new ArgumentNullException(nameof(editors));
        _checks = checks ?? MapChecker.Checks;
        _editors.PropertyChanged += OnEditorsChanged;
    }

    /// <summary>What came out of the check, or what it is doing.</summary>
    public string Summary { get; private set; } = string.Empty;
    /// <summary>Why a click did not lead anywhere.</summary>
    public string Message { get; private set; } = string.Empty;
    public bool HasMessage => Message.Length > 0;
    public bool IsRunning => _running != null;
    public IReadOnlyList<MapFinding> Findings { get; private set; } = [];
    public IReadOnlyList<SkippedCheck> Skipped { get; private set; } = [];
    public bool HasSkipped => Skipped.Count > 0;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Checks the open stage with all edits. A check that is still running is dropped.</summary>
    public async Task RunAsync()
    {
        _running?.Cancel();
        using var running = new CancellationTokenSource();
        _running = running;
        _stage = _editors.Workspace;
        Show($"Checking {_editors.StageName}…");
        try
        {
            await ApplyScriptAsync(running.Token);
            var map = await MapSnapshot.TakeAsync(_editors, running.Token);
            var report = map == null
                ? null
                : await Task.Run(() => MapChecker.Run(map, _checks, running.Token), running.Token);
            if (_running == running)
            {
                _running = null;
                _stage = map?.Files;
                Show(
                    report == null ? "Open a stage to check it." : Summarize(report, _editors.StageName),
                    report);
            }
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            // Whoever stopped it shows something else.
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException
                                              or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Error(exception, "Failed to check the map {Stage}", _stage?.RootPath);
            if (_running == running)
            {
                _running = null;
                Show($"The map could not be checked: {exception.Message}");
            }
        }
    }

    /// <summary>Selects what an entry is about, and moves the camera there.</summary>
    public void Show(MapFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        if (finding.Target is { } target)
        {
            _editors.ShowMap();
            Message = _editors.MapEditor.Show(target)
                ? string.Empty
                : "This is not on the map any more. Check the map again.";
        }
        else
        {
            Message = "This is not at one place of the map.";
        }
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }

    public void Dispose()
    {
        _editors.PropertyChanged -= OnEditorsChanged;
        _running?.Cancel();
        _running = null;
    }

    /// <summary>
    /// Takes over what is typed in the script editors, as the map does when it is shown. The list says when the text has
    /// errors, and the rest of the map can still be checked.
    /// </summary>
    private async Task ApplyScriptAsync(CancellationToken cancellationToken)
    {
        await _editors.GcxEditor.CommitHexAsync(cancellationToken);
        await _editors.GcxEditor.Text.ApplyAsync(cancellationToken);
    }

    private void OnEditorsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.Workspace) || ReferenceEquals(_editors.Workspace, _stage))
        {
            return;
        }
        _running?.Cancel();
        _running = null;
        _stage = _editors.Workspace;
        Show("Another stage was opened. Check it to see its problems.");
    }

    private static string Summarize(MapCheckReport report, string stage)
    {
        var problems = report.Findings.Count(finding => finding.IsProblem);
        var found = (problems, report.Findings.Count - problems) switch
        {
            (0, 0) => $"Nothing was found in {stage}.",
            (var count, 0) => $"{Count(count, "problem")} in {stage}.",
            (0, var count) => $"{Count(count, "warning")} in {stage}.",
            var (first, second) => $"{Count(first, "problem")} and {Count(second, "warning")} in {stage}."
        };
        return report.Skipped.Count == 0
            ? $"{found} All {report.Finished.Count} checks ran."
            : $"{found} {report.Finished.Count} of {report.Finished.Count + report.Skipped.Count} checks ran.";

        static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count:N0} {noun}s";
    }

    private void Show(string summary, MapCheckReport? report = null)
    {
        Summary = summary;
        Message = string.Empty;
        Findings = report?.Findings ?? [];
        Skipped = report?.Skipped ?? [];
        OnPropertyChanged(string.Empty);
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
