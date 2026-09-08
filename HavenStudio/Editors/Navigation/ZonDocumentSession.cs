using System;
using System.IO;
using System.Linq;
using HavenStudio.Formats.Zon;
using HavenStudio.Services;
using HavenStudio.Services.Workspace;

namespace HavenStudio.Editors.Navigation;

public sealed class ZonDocumentSession : NavigationDocumentSession<ZonFile>
{
    private ZonDocumentSession(IWorkspaceCatalog workspace, WorkspacePath path, byte[] bytes)
        : base(workspace, path, bytes, Read(bytes)) { }
    public static ZonDocumentSession Load(IWorkspaceCatalog workspace, WorkspacePath path) =>
        new(workspace, path, workspace.ReadAllBytes(path));
    private static ZonFile Read(byte[] bytes) => ZonFile.Read(new MemoryStream(bytes, writable: false));
    protected override ZonFile Parse(byte[] bytes) => Read(bytes);

    /// <summary>Position edits explicitly preserve authored weights; no Euclidean policy is inferred.</summary>
    public void EditNode(int zoneIndex, int nodeIndex, ZonVector position, ZonVector size, EditHistory history)
    {
        if (!Finite(position) || !Finite(size) || size.X < 0 || size.Y < 0 || size.Z < 0)
            throw new InvalidDataException("Position and size must be finite; size must be nonnegative.");
        var file = Document;
        var zones = file.Zones.ToArray();
        var nodes = zones[zoneIndex].Nodes.ToArray();
        nodes[nodeIndex] = nodes[nodeIndex] with { Position = position, Size = size };
        zones[zoneIndex] = zones[zoneIndex] with { Nodes = nodes };
        Commit("edit navigation node (preserve authored weights)", ZonWriter.Write(file, zones), history);
    }

    public void SetLink(int zoneIndex, int source, int destination, int? distance, bool reciprocal, EditHistory history)
    {
        var file = Document;
        var zones = file.Zones.ToArray();
        var zone = zones[zoneIndex];
        if (source < 0 || destination < 0 || source >= zone.Nodes.Count || destination >= zone.Nodes.Count || source == destination || destination > 255 || source > 255)
            throw new InvalidDataException("Choose two distinct nodes in the selected movement graph (IDs 0–255).");
        if (distance is <= 0) throw new InvalidDataException("Use an explicit positive authored distance.");
        var nodes = zone.Nodes.ToArray();
        void Change(int from, int to)
        {
            var node = nodes[from];
            if (node.LinkCount > 12) throw new InvalidDataException("Source link count exceeds capacity.");
            var slots = node.Links.ToArray();
            int found = Array.FindIndex(slots, 0, node.LinkCount, link => link.LinkId == to);
            int count = node.LinkCount;
            if (distance is { } weight)
            {
                if (found < 0)
                {
                    if (count == 12) throw new InvalidDataException($"Node {from} already has twelve links.");
                    found = count++;
                    // Reusing an inactive slot makes its target/flags/distance authored; padding survives.
                    slots[found] = slots[found] with { LinkId = (byte)to, Flags = 0, Distance = weight };
                }
                else slots[found] = slots[found] with { Distance = weight };
            }
            else if (found >= 0)
            {
                // Preserve the vacated slot's raw data; the active count controls membership.
                for (int i = found; i < count - 1; i++) slots[i] = slots[i + 1];
                count--;
            }
            nodes[from] = node with { LinkCount = (byte)count, Links = slots };
        }
        Change(source, destination);
        if (reciprocal) Change(destination, source);
        zone = zone with { Nodes = nodes };
        zones[zoneIndex] = zone; // The writer regenerates every affected cost before serialization.
        Commit(distance == null ? "disconnect navigation links" : "connect / weight navigation links", ZonWriter.Write(file, zones), history);
    }

    private static bool Finite(ZonVector p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
}
