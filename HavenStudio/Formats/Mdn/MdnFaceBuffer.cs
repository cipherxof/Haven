using System.Collections.Generic;
using HavenStudio.Extensions;

namespace HavenStudio.Formats.Mdn;

public sealed class MdnFaceBuffer
{
    /// <summary>
    /// The bytes in front of each face. The models of the game have none, but some of SaveMGO start every face at a round
    /// offset.
    /// </summary>
    private readonly List<byte[]> _gaps = new();

    public List<short> Indices { get; } = new();

    /// <param name="start">Where the faces of the model start. Their offsets count from here.</param>
    /// <param name="end">The first byte after all faces.</param>
    public static MdnFaceBuffer ReadFrom(
        EndianBinaryReader r, IReadOnlyList<MdnFace> faces, MdnVertexIndex vi, long start, long end)
    {
        var fb = new MdnFaceBuffer();

        for (int j = 0; j < vi.FaceSectionCount; j++)
        {
            var face = faces[vi.FaceSectionStart + j];
            var gap = start + face.Offset - r.BaseStream.Position;
            var isInside = start + face.Offset + (long)face.Count * sizeof(short) <= end;
            fb._gaps.Add(gap > 0 && isInside ? r.ReadBytes((int)gap) : []);
            for (int k = 0; k < (face.Count / 3); k++)
            {
                fb.Indices.Add(r.ReadInt16());
                fb.Indices.Add(r.ReadInt16());
                fb.Indices.Add(r.ReadInt16());
            }
        }

        return fb;
    }

    public void WriteTo(EndianBinaryWriter w, IReadOnlyList<MdnFace> faces, MdnVertexIndex vi)
    {
        int idx = 0;

        for (int j = 0; j < vi.FaceSectionCount; j++)
        {
            var face = faces[vi.FaceSectionStart + j];
            if (j < _gaps.Count)
            {
                w.Write(_gaps[j]);
            }
            for (int k = 0; k < (face.Count / 3); k++)
            {
                w.WriteInt16(Indices[idx++]);
                w.WriteInt16(Indices[idx++]);
                w.WriteInt16(Indices[idx++]);
            }
        }
    }
}