using System.IO;
using HavenStudio.Formats.Nv2;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.Navigation;

public sealed class Nv2DocumentSession : NavigationDocumentSession<Nv2File>
{
    private Nv2DocumentSession(IWorkspaceCatalog workspace, WorkspacePath path, byte[] bytes)
        : base(workspace, path, bytes, Read(bytes)) { }
    public static Nv2DocumentSession Load(IWorkspaceCatalog workspace, WorkspacePath path) =>
        new(workspace, path, workspace.ReadAllBytes(path));
    private static Nv2File Read(byte[] bytes) => Nv2File.Read(new MemoryStream(bytes, writable: false));
    protected override Nv2File Parse(byte[] bytes) => Read(bytes);
    public string EditCapability => "Inspection and lossless save supported. NV2 authoring awaits route/safety dependency verification.";
}
