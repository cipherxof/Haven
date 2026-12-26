using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Editors.MapCheck;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Editors;

/// <summary>A list about the open stage that is made in the background and stays open beside the map.</summary>
public abstract class StageListViewModel<TReport> : INotifyPropertyChanged, IDisposable
    where TReport : class
{
    private static readonly ILogger Log = Serilog.Log.ForContext<StageListViewModel<TReport>>();

    private CancellationTokenSource? _running;
    /// <summary>The stage that the list is about.</summary>
    private IWorkspaceCatalog? _stage;

    private protected StageListViewModel(MainWindowViewModel editors)
    {
        Editors = editors ?? throw new ArgumentNullException(nameof(editors));
        Editors.PropertyChanged += OnEditorsChanged;
    }

    protected MainWindowViewModel Editors { get; }

    /// <summary>What came out, or what it is doing.</summary>
    public string Summary { get; private set; } = string.Empty;
    /// <summary>Why a click did not lead anywhere.</summary>
    public string Message { get; private set; } = string.Empty;
    public bool HasMessage => Message.Length > 0;
    public bool IsRunning => _running != null;
    /// <summary>What the list does not know.</summary>
    public IReadOnlyList<SkippedCheck> Skipped { get; private set; } = [];
    public bool HasSkipped => Skipped.Count > 0;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>What the list says while it is made, without a stage, when it fails, and after another stage was opened.</summary>
    private protected abstract (string Running, string NoStage, string Failed, string Outdated) Texts { get; }

    /// <summary>Starts on the thread of the editors with a stage that was just copied.</summary>
    private protected abstract Task<TReport> FindAsync(MapSnapshot map, CancellationToken cancellationToken);
    private protected abstract string Summarize(TReport report);
    private protected abstract IReadOnlyList<SkippedCheck> GetSkipped(TReport report);

    /// <param name="report">Null for an empty list.</param>
    private protected abstract void SetEntries(TReport? report);

    /// <summary>Makes the list of the open stage with all edits. One that is still made is dropped.</summary>
    public async Task RunAsync()
    {
        _running?.Cancel();
        using var running = new CancellationTokenSource();
        _running = running;
        _stage = Editors.Workspace;
        Show(Texts.Running);
        try
        {
            await ApplyScriptAsync(running.Token);
            var map = await MapSnapshot.TakeAsync(Editors, running.Token);
            var report = map == null ? null : await FindAsync(map, running.Token);
            if (_running == running)
            {
                _running = null;
                _stage = map?.Files;
                Show(report == null ? Texts.NoStage : Summarize(report), report);
            }
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            // Whoever stopped it shows something else.
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException
                                              or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Error(exception, "Failed to make a list about the map {Stage}", _stage?.RootPath);
            if (_running == running)
            {
                _running = null;
                Show($"{Texts.Failed} {exception.Message}");
            }
        }
    }

    public void Dispose()
    {
        Editors.PropertyChanged -= OnEditorsChanged;
        _running?.Cancel();
        _running = null;
    }

    /// <summary>Selects what an entry is about, and moves the camera there.</summary>
    private protected void Show(MapTarget? target)
    {
        if (target == null)
        {
            ShowMessage("This is not at one place of the map.");
            return;
        }
        Editors.ShowMap();
        ShowMessage(Editors.MapEditor.Show(target)
            ? target is PlaceTarget ? "This is not on the map any more. The camera shows where it was." : string.Empty
            : "This is not on the map any more. Make the list again to see what there is now.");
    }

    private protected void ShowMessage(string message)
    {
        Message = message;
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(HasMessage));
    }

    private protected void Show(string summary, TReport? report = null)
    {
        Summary = summary;
        Message = string.Empty;
        Skipped = report == null ? [] : GetSkipped(report);
        SetEntries(report);
        OnPropertyChanged(string.Empty);
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>
    /// Takes over what is typed in the script editors, as the map does when it is shown. The list says when the text has
    /// errors, and the rest of the map can still be used.
    /// </summary>
    private async Task ApplyScriptAsync(CancellationToken cancellationToken)
    {
        await Editors.GcxEditor.CommitHexAsync(cancellationToken);
        await Editors.GcxEditor.Text.ApplyAsync(cancellationToken);
    }

    private void OnEditorsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.Workspace) || ReferenceEquals(Editors.Workspace, _stage))
        {
            return;
        }
        _running?.Cancel();
        _running = null;
        _stage = Editors.Workspace;
        OnStageChanged();
        Show(Texts.Outdated);
    }

    private protected virtual void OnStageChanged()
    {
    }
}
