using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using HavenStudio.Services;

namespace HavenStudio.Mcp;

/// <summary>
/// How the server that agents start finds the windows of Haven: every window has an empty file with the number of its
/// process, which its pipe is named after.
/// </summary>
public sealed class WindowRegistration : IDisposable
{
    private const string Extension = ".window";
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private readonly string _file;

    private readonly string _pipe;

    private WindowRegistration(string file)
    {
        _file = file;
        // On Linux and macOS a pipe without a folder would lie in the temporary folder that all users share.
        _pipe = OperatingSystem.IsWindows()
            ? $"HavenStudio-{Path.GetFileNameWithoutExtension(file)}"
            : Path.ChangeExtension(file, ".pipe");
    }

    private static string DefaultFolder => Path.Combine(AppPaths.DataDirectory, "windows");

    public static WindowRegistration Create(string? folder = null)
    {
        folder ??= DefaultFolder;
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        foreach (var other in FindAll(folder))
        {
            other.RemoveIfGone();
        }
        var file = Path.Combine(folder, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + Extension);
        File.WriteAllBytes(file, []);
        return new WindowRegistration(file);
    }

    /// <summary>All windows, the one that was used last first.</summary>
    public static IReadOnlyList<WindowRegistration> FindAll(string? folder = null)
    {
        var files = new DirectoryInfo(folder ?? DefaultFolder);
        return !files.Exists
            ? []
            : files.GetFiles("*" + Extension)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Select(file => new WindowRegistration(file.FullName))
                .ToArray();
    }

    public NamedPipeServerStream CreateServer() => new(
        _pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, Options);

    public NamedPipeClientStream CreateClient() => new(".", _pipe, PipeDirection.InOut, Options);

    /// <summary>Notes that the user works in this window now.</summary>
    public void MarkAsUsed() => File.SetLastWriteTimeUtc(_file, DateTime.UtcNow);

    /// <summary>Removes the file when a crash left it behind.</summary>
    /// <returns>Whether the window is gone.</returns>
    public bool RemoveIfGone()
    {
        if (int.TryParse(Path.GetFileNameWithoutExtension(_file), NumberStyles.None, CultureInfo.InvariantCulture, out var process) &&
            IsRunning(process))
        {
            return false;
        }
        Dispose();
        return true;
    }

    private static bool IsRunning(int process)
    {
        try
        {
            using var found = Process.GetProcessById(process);
            return !found.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        File.Delete(_file);
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(_pipe);
        }
    }
}
