using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;
using HavenStudio.Utils;

namespace HavenStudio;

/// <summary>What to do with changes that an earlier Haven could not save.</summary>
public enum RecoveryChoice
{
    /// <summary>Ask again when the stage is opened next time.</summary>
    NotNow,
    Restore,
    Discard
}

/// <summary>Asks the user about changes that an earlier Haven could not save.</summary>
/// <param name="changed">The files that do not fit the changes any more. With any of them, nothing can be restored.</param>
public delegate Task<RecoveryChoice> AskAboutRecovery(RecoveredWork work, IReadOnlyList<string> changed);

/// <summary>Keeps copies of changes that are not saved, so that a crash does not lose them.</summary>
public sealed partial class MainWindowViewModel
{
    private static readonly TimeSpan CopyInterval = TimeSpan.FromMinutes(2);
    /// <summary>The wait after the first change of a file, and while an edit is not complete.</summary>
    private static readonly TimeSpan ShortCopyInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestRecoveryWait = TimeSpan.FromSeconds(5);

    private AskAboutRecovery? _askAboutRecovery;
    private DispatcherTimer? _copyTimer;
    /// <summary>The copies are written and deleted one after the other, on other threads.</summary>
    private Task _recoveryWork = Task.CompletedTask;
    private bool _isRecoveryFailing;
    /// <summary>Restored text of a script that is not open yet.</summary>
    private UnsavedScript? _restoredScript;

    /// <summary>Where the copies are. Only <see cref="StartRecovery"/> makes use of it.</summary>
    public RecoveryStore Recovery { private get; init; } = new(AppPaths.Recovery);

    /// <summary>
    /// Copies changes from now on, and offers those of an earlier Haven when their stage is opened. Stages that agents
    /// open in the background have nobody who could answer.
    /// </summary>
    public void StartRecovery(AskAboutRecovery ask)
    {
        _askAboutRecovery = ask;
        PropertyChanged += OnUnsavedChanged;
        _copyTimer = new DispatcherTimer { Interval = CopyInterval };
        _copyTimer.Tick += OnCopyTimerTick;
        _copyTimer.Start();
    }

    private void StopRecovery()
    {
        if (_copyTimer == null)
        {
            return;
        }
        _copyTimer.Stop();
        _copyTimer.Tick -= OnCopyTimerTick;
        _copyTimer = null;
        PropertyChanged -= OnUnsavedChanged;
        // Haven must not end before the copies of discarded changes are deleted.
        if (!RunRecovery(Recovery.Dispose).Wait(LongestRecoveryWait))
        {
            _log.Warning("The copies of unsaved changes are still being written");
        }
    }

    private void OnUnsavedChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Until a stage is open, some documents still belong to the one before.
        if (e.PropertyName != nameof(HasUnsavedChanges) || IsLoadingStage)
        {
            return;
        }
        if (!HasUnsavedChanges)
        {
            ForgetRecovery();
        }
        else if (_copyTimer != null)
        {
            // Files that were just saved would not fit the last copies.
            _copyTimer.Interval = ShortCopyInterval;
        }
    }

    private async void OnCopyTimerTick(object? sender, EventArgs e)
    {
        _copyTimer!.Interval = CopyInterval;
        if (!await KeepUnsavedWorkAsync() && _copyTimer != null)
        {
            _copyTimer.Interval = ShortCopyInterval;
        }
    }

    /// <summary>Copies all changes that are not saved, unless they are the same as last time.</summary>
    /// <returns>False while an edit is not complete, so that it has to be tried again.</returns>
    public async Task<bool> KeepUnsavedWorkAsync()
    {
        if (IsLoadingStage || Agents.IsEditing || MapEditor.IsManipulating || GcxEditor.IsSaving || CollisionEditor.IsSaving)
        {
            return false;
        }
        if (Workspace is not { } stage)
        {
            return true;
        }
        try
        {
            var work = CopyUnsavedWork(stage);
            await RunRecovery(() => Recovery.Keep(stage.RootPath, work));
            _isRecoveryFailing = false;
        }
        catch (Exception exception)
        {
            // Whatever is wrong with the copies, the map can still be edited and saved.
            _log.Error(exception, "The unsaved changes could not be copied");
            if (!_isRecoveryFailing && !_disposed)
            {
                MapEditor.ReportAddObjectStatus(
                    $"Haven could not make a copy of your unsaved changes, so a crash would lose them. {exception.Message}");
            }
            _isRecoveryFailing = true;
        }
        return true;
    }

    /// <summary>Deletes the copies, because the changes are saved or not wanted.</summary>
    public void ForgetRecovery() => _ = RunRecovery(() =>
    {
        try
        {
            Recovery.Clear();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Error(exception, "The copies of saved or discarded changes could not be deleted");
        }
    });

    /// <summary>The bytes that saving would write. The documents stay as they are.</summary>
    private UnsavedWork CopyUnsavedWork(IWorkspaceCatalog stage)
    {
        var documents = new List<UnsavedFile>();
        if (MapEditor.NavigationEditor.ZonDocument is { IsDirty: true } zon)
        {
            documents.Add(new UnsavedFile(zon.Path, zon.Snapshot(), zon.SavedHash));
        }
        if (MapEditor.NavigationEditor.Nv2Document is { IsDirty: true } nv2)
        {
            documents.Add(new UnsavedFile(nv2.Path, nv2.Snapshot(), nv2.SavedHash));
        }
        // Text that is not compiled yet is kept as text, but it belongs to this script, too.
        if (GcxEditor is { IsDirty: true, GcxWorkspacePath: { } script })
        {
            documents.Add(new UnsavedFile(script, GcxEditor.CopyDocument(), GcxEditor.SavedHash));
        }
        if (CollisionEditor is { IsDirty: true, GeomWorkspacePath: { } geometry })
        {
            documents.Add(new UnsavedFile(geometry, CollisionEditor.CopyDocument(), CollisionEditor.SavedHash));
        }
        documents.AddRange(MapEditor.LightDocuments
            .Where(lights => lights.IsDirty)
            .Select(lights => new UnsavedFile(lights.Path, lights.Document.ToArray(), lights.SavedHash)));
        // A single file can also be opened from somewhere else.
        documents.RemoveAll(document => !stage.Contains(document.Path.PhysicalPath));

        // Saving writes the documents over files that were changed without an editor.
        var edits = stage.GetEdits();
        var files = edits
            .Where(edit => documents.All(document => document.Path != edit.Path))
            .Concat(documents.Select(document => edits.FirstOrDefault(edit => edit.Path == document.Path) is { } edit
                ? document with { SavedHash = edit.SavedHash }
                : document));
        var text = GcxEditor.Text.CopyPendingEdits();
        return new UnsavedWork(
            files.ToArray(),
            _restoredScript ?? (text != null && stage.Contains(text.Path.PhysicalPath) ? text : null));
    }

    /// <summary>Offers changes that an earlier Haven could not save, before the documents of the stage are read.</summary>
    /// <param name="isCurrent">False once another stage is being opened, or the window is closed.</param>
    private async Task OfferRecoveryAsync(IWorkspaceCatalog stage, Func<bool> isCurrent)
    {
        // The user saved or discarded the changes of the last stage before opening this one.
        ForgetRecovery();
        _restoredScript = null;
        if (_askAboutRecovery is not { } ask)
        {
            return;
        }
        RecoveredWork? work = null;
        try
        {
            while (true)
            {
                (work, var changed) = await RunRecovery(() => FindRecovery(stage));
                var choice = work != null && isCurrent() ? await ask(work, changed) : RecoveryChoice.NotNow;
                if (work == null || choice == RecoveryChoice.NotNow || !isCurrent() ||
                    choice == RecoveryChoice.Restore && changed.Count > 0)
                {
                    return;
                }
                if (choice == RecoveryChoice.Restore)
                {
                    var files = work.Work.Files.Select(file => new WorkspaceChange(file.Path, file.Data)).ToArray();
                    await RunRecovery(() => stage.Edit(files));
                    if (isCurrent())
                    {
                        _restoredScript = work.Work.Script;
                        var restored = work;
                        work = null;
                        _ = RunRecovery(() => Recovery.Continue(restored));
                    }
                    return;
                }
                var discarded = work;
                work = null;
                await RunRecovery(() => Recovery.Delete(discarded));
            }
        }
        catch (Exception exception)
        {
            // The stage itself can still be opened.
            _log.Error(exception, "The unsaved changes of {Stage} could not be restored", stage.RootPath);
            MessageDialog.Error(
                "Unsaved changes from last time could not be restored",
                work == null ? exception.Message : $"{exception.Message}\n\nThe copies are in {work.Folder}.");
        }
        finally
        {
            work?.Dispose();
        }
    }

    private (RecoveredWork? Work, IReadOnlyList<string> Changed) FindRecovery(IWorkspaceCatalog stage)
    {
        while (Recovery.Find(stage.RootPath) is { } work)
        {
            try
            {
                if (!work.IsSaved(stage))
                {
                    return (work, work.FindChanged(stage));
                }
            }
            catch
            {
                work.Dispose();
                throw;
            }
            Recovery.Delete(work);
        }
        return (null, []);
    }

    /// <summary>Puts restored text into the open script.</summary>
    private async Task RestoreScriptAsync(UnsavedScript script, Func<bool> isCurrent)
    {
        await GcxEditor.Text.RefreshAsync();
        if (!isCurrent())
        {
            return;
        }
        await GcxEditor.Text.RestorePendingEditsAsync(script);
        _restoredScript = null;
        // The text can have an error, and going back to the map compiles it.
        Mode = EditorMode.Scripting;
    }

    private Task RunRecovery(Action run) => RunRecovery(() =>
    {
        run();
        return true;
    });

    private Task<T> RunRecovery<T>(Func<T> run)
    {
        var work = _recoveryWork.ContinueWith(
            _ => run(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _recoveryWork = work;
        return work;
    }
}
