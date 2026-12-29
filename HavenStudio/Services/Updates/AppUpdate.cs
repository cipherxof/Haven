using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace HavenStudio.Services.Updates;

/// <summary>Whether there is a newer Haven, and how far it is with getting it.</summary>
public sealed class AppUpdate : INotifyPropertyChanged
{
    private static readonly ILogger Log = Serilog.Log.ForContext<AppUpdate>();
    private static readonly Lazy<AppUpdate> Instance = new(() => new AppUpdate(
        new HavenReleases(), typeof(AppUpdate).Assembly.GetName().Version!, AppContext.BaseDirectory, PackageOfSystem));

    private readonly HavenReleases _releases;
    private readonly string? _package;
    private readonly UpdateFolder _folder;
    private HavenRelease? _available;
    private bool _isDownloaded;
    private Process? _installer;
    private bool _isBusy;
    private double _progress;
    private string _status = string.Empty;

    /// <param name="package">The file of a release for this system. Null when there is none.</param>
    public AppUpdate(HavenReleases releases, Version version, string application, string? package)
    {
        _releases = releases;
        _package = package;
        _folder = new UpdateFolder(application);
        Version = version;
    }

    public static AppUpdate Current => Instance.Value;

    /// <summary>Someone who builds Haven gets a new version from the source, and it must not replace what was built.</summary>
    public static bool IsDevelopmentBuild =>
#if DEBUG
        true;
#else
        false;
#endif

    private static string? PackageOfSystem => IsDevelopmentBuild || RuntimeInformation.ProcessArchitecture != Architecture.X64 ? null
        : OperatingSystem.IsWindows() ? "win-x64.zip"
        : OperatingSystem.IsLinux() ? "linux-x64.zip"
        : null;

    /// <summary>Why the last update could not be installed.</summary>
    public static string? InstallProblem { get; set; }

    public Version Version { get; }
    public string VersionText => $"Haven {Version.ToString(3)}{(IsDevelopmentBuild ? ", built from the source" : string.Empty)}";

    /// <summary>The newest release, if this is not it.</summary>
    public HavenRelease? Available => _available;
    public bool IsAvailable => _available != null;
    public string ButtonText => _available == null ? "Check for updates" : $"Update to {_available.Tag}…";
    public string Title => _available == null ? string.Empty : $"Haven {_available.Tag} is available";

    /// <summary>Otherwise the user can only get it from the page of the release.</summary>
    public bool CanInstall => _package != null;

    public bool IsBusy => _isBusy;
    public bool CanAct => !_isBusy;
    public double Progress => _progress;
    public string Status => _status;
    public bool HasStatus => _status.Length > 0;

    /// <summary>Asks GitHub for the newest version.</summary>
    /// <param name="isQuiet">Nobody asked for it, so nobody has to know that it did not work.</param>
    public Task CheckAsync(bool isQuiet, CancellationToken cancellationToken) => RunAsync(isQuiet, async () =>
    {
        SetStatus(isQuiet ? string.Empty : "Checking…");
        var release = await _releases.GetLatestAsync(cancellationToken);
        var isNewer = UpdateFolder.IsNewer(release.Version, Version);
        if (_available != release)
        {
            _isDownloaded = false;
        }
        _available = isNewer ? release : null;
        SetStatus(isNewer || isQuiet ? string.Empty : "This is the newest version.");
    }, cancellationToken);

    /// <summary>Gets the new version ready next to this one.</summary>
    /// <returns>Whether it can be installed now.</returns>
    public async Task<bool> PrepareAsync(CancellationToken cancellationToken)
    {
        if (_available is not { } release || _package is not { } package)
        {
            return false;
        }
        await RunAsync(isQuiet: false, async () =>
        {
            if (_isDownloaded && Directory.Exists(_folder.NewVersion))
            {
                return;
            }
            if (IsOpenTwice())
            {
                throw new InvalidOperationException("Haven is open more than once. Close the other windows first.");
            }
            SetStatus($"Downloading {release.Tag}…");
            // All of this is reported on the thread that asked for it.
            var progress = new Progress<double>(SetProgress);
            _isDownloaded = false;
            await Task.Run(_folder.Clear, cancellationToken);
            try
            {
                await _releases.DownloadAsync(release, package, _folder.Download, progress, cancellationToken);
                SetStatus("Unpacking…");
                await Task.Run(() => _folder.Unpack(release.Version), cancellationToken);
                _isDownloaded = true;
            }
            catch
            {
                await Task.Run(_folder.Delete, CancellationToken.None);
                throw;
            }
            SetStatus(string.Empty);
        }, cancellationToken);
        return _isDownloaded;
    }

    /// <summary>Starts the new version, which waits until Haven is closed.</summary>
    /// <returns>Whether it runs on this computer.</returns>
    public async Task<bool> StartInstallerAsync(string? stage, CancellationToken cancellationToken)
    {
        await RunAsync(isQuiet: false, async () =>
        {
            SetStatus("Starting the new version…");
            _installer = await UpdateInstaller.StartAsync(_folder, stage, cancellationToken);
            SetStatus(string.Empty);
        }, cancellationToken);
        return _installer != null;
    }

    /// <summary>For when Haven stays open after all.</summary>
    public void StopInstaller()
    {
        if (_installer is { } installer)
        {
            _installer = null;
            UpdateInstaller.Stop(installer);
        }
    }

    /// <summary>Removes a new version that nobody wants now. One that is being installed stays.</summary>
    public async Task ForgetDownloadAsync()
    {
        if (!_isDownloaded || _installer != null || _isBusy)
        {
            return;
        }
        _isDownloaded = false;
        try
        {
            await Task.Run(_folder.Delete);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning(exception, "The folder of the update could not be removed");
        }
        SetStatus(string.Empty);
    }

    /// <summary>The files of a program that is still open somewhere else cannot be replaced on Windows.</summary>
    private bool IsOpenTwice()
    {
        var program = Path.Combine(_folder.Application, UpdateFolder.ProgramName);
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(UpdateFolder.ProgramName));
        try
        {
            return processes.Any(process =>
                process.Id != Environment.ProcessId && program.Equals(FindProgram(process), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        static string? FindProgram(Process process)
        {
            try
            {
                return process.MainModule?.FileName;
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                // It belongs to another user, or was closed just now.
                return null;
            }
        }
    }

    private async Task RunAsync(bool isQuiet, Func<Task> run, CancellationToken cancellationToken)
    {
        if (_isBusy)
        {
            return;
        }
        _isBusy = true;
        _progress = 0;
        Publish();
        try
        {
            await run();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _status = string.Empty;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException
                                              or InvalidDataException or InvalidOperationException
                                              or UnauthorizedAccessException or Win32Exception)
        {
            Log.Warning(exception, "The update did not work");
            _status = isQuiet ? string.Empty
                : exception is OperationCanceledException ? "GitHub did not answer in time."
                : exception is UnauthorizedAccessException ? $"Haven may not change its own folder: {exception.Message}"
                : exception.Message;
        }
        finally
        {
            _isBusy = false;
            Publish();
        }
    }

    private void SetStatus(string text)
    {
        _status = text;
        Publish();
    }

    private void SetProgress(double value)
    {
        _progress = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Progress)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Everything depends on the same few things.</summary>
    private void Publish() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
