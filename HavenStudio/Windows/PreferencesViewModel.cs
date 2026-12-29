using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Services.Game;
using HavenStudio.Services.Scripting;
using HavenStudio.Services.Updates;
using HavenStudio.Utils;
using Serilog;

namespace HavenStudio.Windows;

public sealed class PreferencesViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<PreferencesViewModel>();

    private readonly GclLanguageStore _language;
    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly CancellationTokenSource _closed = new();
    private GclRelease? _update;
    private string _languageStatus = string.Empty;
    private bool _isBusy;

    public PreferencesViewModel(SettingsStore settings, GameLibrary library, GclLanguageStore language)
    {
        Settings = settings;
        Library = library;
        _language = language;
        GameType[] games =
        [
            GameType.MetalGearSolid4, GameType.MetalGearOnline2, GameType.MetalGearArcade,
            GameType.MetalGearSolid3GcxOnly
        ];
        Games = games.Select(game => new GameFolderViewModel(settings, game)).ToArray();
        Settings.PropertyChanged += OnSettingsChanged;
        Settings.GameDirectoriesChanged += OnGameDirectoriesChanged;
    }

    public SettingsStore Settings { get; }
    public GameLibrary Library { get; }
    public AppUpdate Update => AppUpdate.Current;

    public IReadOnlyList<GameFolderViewModel> Games { get; }

    public GameFolderViewModel SelectedGame
    {
        get => Games.First(folder => folder.Game == Settings.SelectedGame);
        set
        {
            if (value != null)
            {
                Settings.SelectedGame = value.Game;
            }
        }
    }

    public string LanguageVersion => _language.IsPinned
        ? $"Version {_language.Data.Version}, built in"
        : $"Version {_language.Data.Version}, installed over the built-in {_language.PinnedVersion}";
    public string LanguageStatus => _languageStatus.Length > 0
        ? _languageStatus
        : _language.HasCompilerChanges
            ? "This version also changed the compiler of the extension. HavenStudio still compiles as the built-in version does."
            : string.Empty;
    public bool HasLanguageStatus => LanguageStatus.Length > 0;
    public bool CanRevert => !_language.IsPinned && !_isBusy;
    public bool CanCheck => !_isBusy;
    public string UpdateText => _update == null ? "Check for updates" : $"Install {_update.Version}";

    /// <summary>Looks for a newer release, or installs the one that was found.</summary>
    public Task UpdateLanguageAsync() => RunAsync(async token =>
    {
        if (_update is { } update)
        {
            SetLanguageStatus($"Downloading {update.Version}…");
            await _language.InstallAsync(_client, update, token);
            _update = null;
            // The version line says the rest, and the compiler note appears if it applies.
            SetLanguageStatus(string.Empty);
            return;
        }
        SetLanguageStatus("Checking…");
        var release = await GclLanguageStore.GetLatestReleaseAsync(_client, token);
        if (release.Version > _language.Data.Version)
        {
            _update = release;
            SetLanguageStatus($"Version {release.Version} is available ({FileSize.Format(release.Size)}).");
        }
        else
        {
            SetLanguageStatus("This is the newest version.");
        }
    });

    public Task RevertLanguageAsync() => RunAsync(_ =>
    {
        _language.Revert();
        _update = null;
        SetLanguageStatus(string.Empty);
        return Task.CompletedTask;
    });

    private async Task RunAsync(Func<CancellationToken, Task> run)
    {
        if (_isBusy)
        {
            return;
        }
        _isBusy = true;
        PublishLanguage();
        try
        {
            await run(_closed.Token);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException
                                              or InvalidDataException or UnauthorizedAccessException
                                              or System.Text.Json.JsonException)
        {
            Log.Warning(exception, "Updating the GCL language data failed");
            SetLanguageStatus(exception is OperationCanceledException
                ? "GitHub did not answer in time."
                : $"That did not work: {exception.Message}");
        }
        finally
        {
            _isBusy = false;
            PublishLanguage();
        }
    }

    private void SetLanguageStatus(string text)
    {
        _languageStatus = text;
        PublishLanguage();
    }

    private void PublishLanguage()
    {
        OnPropertyChanged(nameof(LanguageVersion));
        OnPropertyChanged(nameof(LanguageStatus));
        OnPropertyChanged(nameof(HasLanguageStatus));
        OnPropertyChanged(nameof(CanRevert));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(UpdateText));
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsStore.SelectedGame))
        {
            OnPropertyChanged(nameof(SelectedGame));
        }
    }

    private void OnGameDirectoriesChanged()
    {
        foreach (var folder in Games)
        {
            folder.Refresh();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        Settings.PropertyChanged -= OnSettingsChanged;
        Settings.GameDirectoriesChanged -= OnGameDirectoriesChanged;
        _closed.Cancel();
        _client.Dispose();
    }
}
