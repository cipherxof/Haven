using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace HavenStudio.Services.Updates;

/// <summary>
/// A running program cannot replace itself, so the new version does it from the folder where it waits: it lets the old one
/// close, takes its place and starts there. A new version that does not run on this computer is noticed before anything
/// was changed.
/// </summary>
public static class UpdateInstaller
{
    // Older versions start newer ones with these, so they have to stay as they are.
    private const string InstallOption = "--install-update";
    private const string DoneOption = "--updated";
    private const string FailedOption = "--update-failed";

    private static readonly TimeSpan StartPatience = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    /// <summary>Starts the new version, and waits until it is ready to take over.</summary>
    /// <param name="stage">The stage to open again.</param>
    public static async Task<Process> StartAsync(UpdateFolder folder, string? stage, CancellationToken cancellationToken)
    {
        File.Delete(folder.ReadyMark);
        var installer = Start(
            folder.NewVersion,
            [InstallOption, folder.Application, Environment.ProcessId.ToString(), .. stage == null ? [] : new[] { stage }]);
        try
        {
            var waited = Stopwatch.StartNew();
            while (!File.Exists(folder.ReadyMark))
            {
                if (installer.HasExited || waited.Elapsed > StartPatience)
                {
                    throw new InvalidOperationException(
                        "The new version does not start on this computer. It may need a newer .NET. Nothing was changed.");
                }
                await Task.Delay(Pause, cancellationToken);
            }
            return installer;
        }
        catch
        {
            Stop(installer);
            throw;
        }
    }

    /// <summary>For when Haven stays open after all.</summary>
    public static void Stop(Process installer)
    {
        if (!installer.HasExited)
        {
            installer.Kill();
        }
        installer.Dispose();
    }

    /// <summary>Installs the update when the program was started for that.</summary>
    public static bool TryRun(IReadOnlyList<string> arguments)
    {
        if (arguments is not [InstallOption, var application, var process, ..] || !int.TryParse(process, out var id))
        {
            return false;
        }
        var folder = new UpdateFolder(application);
        if (folder.NewVersion != Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))
        {
            Log.Error("An update can only be installed from the folder of the update, not from {Folder}", AppContext.BaseDirectory);
            return true;
        }
        WaitForClose(folder, id);
        string[] result = [DoneOption];
        try
        {
            folder.Install();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error(exception, "The update could not be installed");
            result = [FailedOption, exception.Message];
        }
        Start(folder.Application, [.. result, .. arguments.Skip(3)]).Dispose();
        return true;
    }

    /// <summary>Takes what an update left on the command line, and removes its folder.</summary>
    /// <param name="problem">Why the update could not be installed.</param>
    /// <returns>The arguments that a user could have given.</returns>
    public static string[] Finish(string[] arguments, string application, out string? problem)
    {
        problem = null;
        switch (arguments)
        {
            case [DoneOption, .. var rest]:
                _ = Task.Run(() => CleanUpAsync(application));
                return rest;
            case [FailedOption, var message, .. var rest]:
                problem = message;
                _ = Task.Run(() => CleanUpAsync(application));
                return rest;
            default:
                return arguments;
        }
    }

    private static async Task CleanUpAsync(string application)
    {
        // The program that installed the update may still be closing.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(500);
            try
            {
                new UpdateFolder(application).Delete();
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Debug(exception, "The folder of the update cannot be removed yet");
            }
        }
        Log.Warning("The folder of the update could not be removed");
    }

    /// <summary>
    /// Waits as long as it takes, because Haven may ask about unsaved changes. If it stays open, it stops this program.
    /// </summary>
    private static void WaitForClose(UpdateFolder folder, int id)
    {
        Process? old = null;
        try
        {
            old = Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            // It is closed already.
        }
        using (old)
        {
            File.WriteAllText(folder.ReadyMark, string.Empty);
            old?.WaitForExit();
        }
    }

    /// <summary>The working folder stays the same, because Haven reads its lists of names from there.</summary>
    private static Process Start(string folder, IEnumerable<string> arguments) => Process.Start(
        new ProcessStartInfo(Path.Combine(folder, UpdateFolder.ProgramName), arguments) { UseShellExecute = false }) ??
        throw new InvalidOperationException("The program could not be started.");
}
