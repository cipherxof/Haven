using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.Collision;

/// <summary>
/// The glTF file that the collision of the open stage came from last, and whether another program changed it since.
/// </summary>
public sealed class CollisionReimport : INotifyPropertyChanged, IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2);

    private readonly CollisionEditorViewModel _editor;
    private readonly DispatcherTimer _timer;

    public CollisionReimport(CollisionEditorViewModel editor)
    {
        _editor = editor;
        _editor.PropertyChanged += OnEditorChanged;
        _timer = new DispatcherTimer { Interval = CheckInterval };
        _timer.Tick += OnCheck;
        _timer.Start();
    }

    /// <summary>Null when nothing was imported into the open GEOM.</summary>
    public CollisionSource? Source { get; private set; }
    /// <summary>The file is not the one that was imported any more.</summary>
    public bool IsChanged { get; private set; }
    public bool IsMissing { get; private set; }

    public bool HasSource => Source != null;
    public string FileName => Path.GetFileName(Source?.File) ?? string.Empty;
    public string Title => $"Reimport {FileName}{(IsMissing ? " (not found)" : IsChanged ? " (changed)" : string.Empty)}";
    public string ChangedText => $"{FileName} changed";
    public string ChangedDetails =>
        $"{Source?.File} is newer than the collision of this stage. Click to import it again (Ctrl+R).";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Remembers the file that was imported into a GEOM.</summary>
    public void Remember(WorkspacePath geometry, CollisionSource source)
    {
        SettingsStore.Current.SetCollisionSource(geometry.ToLegacyString(), source);
        // Another stage can be open by now.
        if (geometry == _editor.GeomWorkspacePath)
        {
            Show(source, isChanged: false, isMissing: false);
        }
    }

    /// <summary>Looks at the file. It can be on a slow drive, so the window does not wait for it.</summary>
    public async Task CheckAsync()
    {
        if (Source is not { } source)
        {
            return;
        }
        var file = await Task.Run(() => new FileInfo(source.File) is { Exists: true } info
            ? (info.LastWriteTimeUtc, info.Length)
            : ((DateTime Modified, long Length)?)null);
        if (ReferenceEquals(source, Source))
        {
            Show(source, isChanged: file != null && file != (source.Modified, source.Length), isMissing: file == null);
        }
    }

    private async void OnCheck(object? sender, EventArgs e) => await CheckAsync();

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CollisionEditorViewModel.GeomFile))
        {
            Show(SettingsStore.Current.GetCollisionSource(_editor.GeomPath), isChanged: false, isMissing: false);
            _ = CheckAsync();
        }
    }

    private void Show(CollisionSource? source, bool isChanged, bool isMissing)
    {
        if ((source, isChanged, isMissing) == (Source, IsChanged, IsMissing))
        {
            return;
        }
        (Source, IsChanged, IsMissing) = (source, isChanged, isMissing);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnCheck;
        _editor.PropertyChanged -= OnEditorChanged;
    }
}
