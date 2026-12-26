using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Services.Workspace;
using Serilog;

namespace HavenStudio.Services.Game;

/// <summary>
/// Copies a stage to a folder with another name. The stage is only read. The two folders of a stage of MGO2 become one
/// with the files that the game uses, because the list of the updates does not name the new stage.
/// </summary>
public static class StageCopier
{
    private const string StagesFolder = "stage";
    /// <summary>The copy is made in here and gets its place when it is complete.</summary>
    private const string UnfinishedPrefix = ".haven-new-";

    private static readonly ILogger Log = Serilog.Log.ForContext(typeof(StageCopier));

    /// <param name="folder">The folder that gets the folder of the new stage.</param>
    /// <returns>Why the stage cannot be copied there, or null.</returns>
    public static string? FindError(string source, string folder, string name)
    {
        if (name.Length == 0)
        {
            return "Type a name for the map.";
        }
        if (!name.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '_' or '-'))
        {
            return "The name can only have the letters A to Z, digits, _ and -.";
        }
        if (name.Equals(StagesFolder, StringComparison.OrdinalIgnoreCase))
        {
            return $"\"{name}\" is the name of the folder with all stages. Choose another one.";
        }
        if (string.IsNullOrWhiteSpace(folder))
        {
            return "Choose the folder to put the map into.";
        }
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            return $"The folder {folder} does not exist.";
        }
        var target = GetTarget(folder, name);
        // A stage can have files in the folder of the updates alone. They would hide those of the new one.
        if (StageFolders.Find(target).All.FirstOrDefault(Path.Exists) is { } existing)
        {
            return $"{existing} exists already. Choose another name or folder.";
        }
        if (StageFolders.Find(source).Contains(target))
        {
            return "Choose a folder outside the stage that you copy.";
        }
        return StageFolders.ToReleased(target) is var released && released != target
            ? $"The game ignores new stages in the folder of its updates. Choose {Path.GetDirectoryName(released)} instead."
            : null;
    }

    /// <param name="change">Changes the copy, whose folder it gets, before it is put in its place.</param>
    /// <returns>The folder of the new stage. When something fails or is cancelled, nothing is left of it.</returns>
    /// <exception cref="InvalidOperationException">See <see cref="FindError"/>.</exception>
    public static async Task<string> CopyAsync(
        string source,
        string folder,
        string name,
        Func<string, Task> change,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (FindError(source, folder, name) is { } error)
        {
            throw new InvalidOperationException(error);
        }
        var target = GetTarget(folder, name);
        var unfinished = Path.Combine(folder, UnfinishedPrefix + Guid.NewGuid().ToString("N"));
        // The name of the folder is part of the key of encrypted files, so the copy needs it from the start.
        var copy = Path.Combine(unfinished, name);
        try
        {
            await Task.Run(() => CopyFiles(StageFolders.Find(source), copy, name, progress, cancellationToken), cancellationToken);
            await change(copy);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(copy, target);
            return target;
        }
        finally
        {
            await Task.Run(() => Delete(unfinished), CancellationToken.None);
        }
    }

    private static string GetTarget(string folder, string name) => Path.Combine(Path.GetFullPath(folder), name);

    private static void CopyFiles(
        StageFolders source, string copy, string name, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var files = new StageFiles();
        var crypto = new CryptoService();
        Directory.CreateDirectory(copy);
        foreach (var (path, relativePath) in FindFiles(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Copying {relativePath}…");
            var stored = File.ReadAllBytes(path);
            var data = files.Decode(path, stored);
            var target = Path.Combine(copy, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // MGO2 encrypts the files of a stage with its name. A file that is not encrypted comes back as it is.
            File.WriteAllBytes(target, ReferenceEquals(data, stored) ? stored : crypto.Encrypt(data, $"{StagesFolder}/{name}"));
        }
    }

    private static IEnumerable<(string Path, string RelativePath)> FindFiles(StageFolders source) => source.All
        .Where(Directory.Exists)
        .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        .Select(path => (path, source.GetRelativePath(path)))
        .Where(file => source.GetCopies(file.Item2).FirstOrDefault(File.Exists) == file.path);

    private static void Delete(string unfinished)
    {
        if (!Directory.Exists(unfinished))
        {
            return;
        }
        try
        {
            Directory.Delete(unfinished, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // What failed before is what the user has to know.
            Log.Error(exception, "Failed to delete the unfinished copy {Folder}", unfinished);
        }
    }
}
