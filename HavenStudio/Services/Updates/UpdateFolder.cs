using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace HavenStudio.Services.Updates;

/// <summary>
/// The folder in the folder of Haven where a new version waits. It is there, because files can be moved within one drive
/// without copying them, and because it shows early whether Haven may change its own folder.
/// </summary>
public sealed class UpdateFolder(string application)
{
    /// <summary>The folder that a package has everything in.</summary>
    private const string PackageRoot = "HavenStudio";
    private const string KeptEnding = ".previous";
    private const int Tries = 20;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    public static string ProgramName { get; } = OperatingSystem.IsWindows() ? "HavenStudio.exe" : "HavenStudio";

    public string Application { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(application));

    private string Root => Path.Combine(Application, ".update");
    public string Download => Path.Combine(Root, "package.zip");
    /// <summary>The program of the new version writes this when it is ready to take over.</summary>
    public string ReadyMark => Path.Combine(Root, "ready");
    private string Unpacked => Path.Combine(Root, "package");
    public string NewVersion => Path.Combine(Unpacked, PackageRoot);
    private string Backup => Path.Combine(Root, "backup");

    /// <summary>Makes room for a download.</summary>
    public void Clear()
    {
        Delete();
        Directory.CreateDirectory(Root);
    }

    public void Delete()
    {
        // An update that was interrupted, for example by a power cut, left the only copies of the old files there.
        if (Directory.Exists(Backup))
        {
            throw new IOException(
                $"An earlier update was interrupted. The files from before are in {Backup}. Download Haven again and unpack it into a new folder.");
        }
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    /// <summary>Unpacks the download, and makes sure that it is the version that it should be.</summary>
    public void Unpack(Version version)
    {
        // This refuses names that lead out of the folder.
        ZipFile.ExtractToDirectory(Download, Unpacked);
        File.Delete(Download);
        var program = Path.Combine(NewVersion, ProgramName);
        var library = Path.Combine(NewVersion, "HavenStudio.dll");
        if (!File.Exists(program) || !File.Exists(library))
        {
            throw new InvalidDataException("The package does not have Haven in it.");
        }
        // With another number, Haven would offer the same update again after each start.
        if (AssemblyName.GetAssemblyName(library).Version is not { } found || !AreSame(found, version))
        {
            throw new InvalidDataException($"The package says that it is another version than {version}.");
        }
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(program, File.GetUnixFileMode(program) | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Puts the new version in the place of the old one. When that fails, everything is as it was before.</summary>
    public void Install()
    {
        var moved = new List<string>();
        var added = new List<string>();
        try
        {
            foreach (var source in Directory.EnumerateFiles(NewVersion, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(NewVersion, source);
                var target = Path.Combine(Application, name);
                if (File.Exists(target))
                {
                    Move(target, Path.Combine(Backup, name));
                    moved.Add(name);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                added.Add(target);
                // The new version runs from there, so its files cannot be moved on Windows.
                File.Copy(source, target);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            foreach (var target in added.Where(File.Exists))
            {
                File.Delete(target);
            }
            moved.ForEach(name => Move(Path.Combine(Backup, name), Path.Combine(Application, name)));
            DeleteBackup();
            throw;
        }
        KeepNameLists(moved);
        DeleteBackup();
    }

    /// <summary>The lists of names are text files, so someone may have added names to them.</summary>
    private void KeepNameLists(IEnumerable<string> moved)
    {
        foreach (var name in moved.Where(name => Path.GetExtension(name) == ".txt"))
        {
            var before = Path.Combine(Backup, name);
            var now = Path.Combine(Application, name);
            if (!File.ReadAllBytes(before).AsSpan().SequenceEqual(File.ReadAllBytes(now)))
            {
                File.Move(before, now + KeptEnding, overwrite: true);
            }
        }
    }

    private void DeleteBackup()
    {
        if (Directory.Exists(Backup))
        {
            Directory.Delete(Backup, recursive: true);
        }
    }

    /// <summary>Windows needs a moment until it lets go of the files of a program that was closed.</summary>
    private static void Move(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, target);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < Tries)
            {
                Thread.Sleep(Pause);
            }
        }
    }

    /// <summary>A version without its last numbers is the same as one with zeros there.</summary>
    public static bool AreSame(Version first, Version second) => Fill(first) == Fill(second);

    public static bool IsNewer(Version version, Version than) => Fill(version) > Fill(than);

    private static Version Fill(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
}
