namespace HavenStudio.Services.Workspace;

/// <param name="Revision">Changes with every edit that is not on the disk yet. Zero without one.</param>
public sealed record WorkspaceFile(
    WorkspacePath Path,
    string RelativePath,
    long Length,
    int Revision = 0)
{
    public string Name => Path.FileName;
    public string Extension => Path.Extension;
    public bool IsArchiveEntry => Path.IsArchiveEntry;
    public bool IsArchiveContainer => !Path.IsArchiveEntry && Extension is ".qar" or ".dar";
}
