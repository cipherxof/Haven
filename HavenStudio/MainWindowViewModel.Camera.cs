using System;
using System.Collections.Generic;
using Avalonia.Threading;
using HavenStudio.Services;

namespace HavenStudio;

/// <summary>What Haven remembers of the camera of the 3D view.</summary>
public sealed partial class MainWindowViewModel
{
    public const int BookmarkCount = 9;
    private static readonly TimeSpan BookmarkTextTime = TimeSpan.FromSeconds(3);

    /// <summary>The stage that the camera is in. Null while another one is being opened.</summary>
    private string? _viewedFolder;
    private string _bookmarkText = string.Empty;
    private IDisposable? _bookmarkTextTimer;

    public string FlySpeedText => $"Speed {ViewportControl.FlySpeed:0.##}×";

    /// <summary>What the last use of a bookmark did, for a few seconds.</summary>
    public string BookmarkText
    {
        get => _bookmarkText;
        private set
        {
            _bookmarkText = value;
            OnPropertyChanged();
        }
    }

    public bool HasBookmark(int number) => _viewedFolder is { } folder &&
        SettingsStore.Current.GetStageViews(folder).Bookmarks?.ContainsKey(number) == true;

    /// <summary>Keeps the current view of the open stage under a number from 1 to <see cref="BookmarkCount"/>.</summary>
    public void SetBookmark(int number)
    {
        if (_viewedFolder is not { } folder || SceneHost.View is not { } view || !view.IsFinite())
        {
            return;
        }
        var views = SettingsStore.Current.GetStageViews(folder);
        SettingsStore.Current.SetStageViews(views with
        {
            Bookmarks = new Dictionary<int, CameraView>(views.Bookmarks ?? new Dictionary<int, CameraView>()) { [number] = view }
        });
        ShowBookmarkText($"Bookmark {number} set");
    }

    public void GoToBookmark(int number)
    {
        if (_viewedFolder is not { } folder)
        {
            return;
        }
        if (SettingsStore.Current.GetStageViews(folder).Bookmarks?.GetValueOrDefault(number) is not { } view)
        {
            ShowBookmarkText($"Bookmark {number} is not set");
            return;
        }
        MapEditor.CloseCameraView();
        SceneHost.GoTo(view);
        RefreshOverhead();
        ShowBookmarkText($"Bookmark {number}");
    }

    private void ShowBookmarkText(string text)
    {
        _bookmarkTextTimer?.Dispose();
        BookmarkText = text;
        _bookmarkTextTimer = DispatcherTimer.RunOnce(() => BookmarkText = string.Empty, BookmarkTextTime);
    }

    private void ConnectCamera()
    {
        ViewportControl.FlySpeed = SettingsStore.Current.FlySpeed;
        ViewportControl.FlySpeedChanged += OnFlySpeedChanged;
    }

    private void DisconnectCamera()
    {
        LeaveView();
        _bookmarkTextTimer?.Dispose();
        ViewportControl.FlySpeedChanged -= OnFlySpeedChanged;
    }

    /// <summary>Remembers where the camera is in the stage that is being left.</summary>
    private void LeaveView()
    {
        // What a camera of the map sees is not where the user was.
        MapEditor.CloseCameraView();
        if (_viewedFolder is { } folder && SceneHost.View is { } view && view.IsFinite())
        {
            SettingsStore.Current.SetStageViews(SettingsStore.Current.GetStageViews(folder) with { Last = view });
        }
        _viewedFolder = null;
    }

    /// <summary>Goes to where the camera was in the stage last time.</summary>
    private void RestoreView(string folder)
    {
        _viewedFolder = folder;
        if (SettingsStore.Current.GetStageViews(folder).Last is { } view)
        {
            SceneHost.GoTo(view);
        }
    }

    private void OnFlySpeedChanged()
    {
        SettingsStore.Current.FlySpeed = ViewportControl.FlySpeed;
        OnPropertyChanged(nameof(FlySpeedText));
    }
}
