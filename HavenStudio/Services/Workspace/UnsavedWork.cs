using System.Collections.Generic;

namespace HavenStudio.Services.Workspace;

/// <summary>A file of a stage with changes that are not on the disk yet.</summary>
/// <param name="Data">What saving writes. Null when the file is deleted.</param>
/// <param name="SavedHash">The SHA-256 of the contents that the changes were made to. Null when there was no file.</param>
public sealed record UnsavedFile(WorkspacePath Path, byte[]? Data, byte[]? SavedHash);

/// <summary>Text of a script that is not compiled into its file yet, because it has an error or was typed just now.</summary>
/// <param name="IsConflict">The script was changed on the map or as bytes, too, so the user has to choose.</param>
public sealed record UnsavedScript(WorkspacePath Path, string Script, string Resources, bool IsConflict);

/// <summary>Everything that would be lost if Haven ended now.</summary>
/// <param name="Files">In the order in which the files have to be changed.</param>
public sealed record UnsavedWork(IReadOnlyList<UnsavedFile> Files, UnsavedScript? Script)
{
    public bool IsEmpty => Files.Count == 0 && Script == null;
}
