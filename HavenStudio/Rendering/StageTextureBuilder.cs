using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Formats.Dld;
using HavenStudio.Formats.Txn;
using Avalonia3DControl.Materials;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <summary>Makes textures with all their sizes and sides from the files of a stage.</summary>
public static class StageTextureBuilder
{
    private const uint InfoRepeats = 0x2;
    private const uint InfoCube = 0x10;
    private const int CubeSides = 6;

    /// <summary>The records of a texture, in the order of their sizes: the largest, up to two more, then the rest.</summary>
    private static readonly DldPriority[] RecordOrder = [DldPriority.Main, (DldPriority)1, (DldPriority)2, DldPriority.Mipmaps];

    /// <param name="index">The place of the texture in the file.</param>
    public static StageTexture? Build(TxnFile txn, int index, IReadOnlyList<DldFile> containers)
    {
        ArgumentNullException.ThrowIfNull(txn);
        ArgumentNullException.ThrowIfNull(containers);
        var info = txn.ImageInfo[index];
        var sides = (info.Flag & InfoCube) != 0 && index + CubeSides <= txn.ImageInfo.Count ? CubeSides : 1;
        var faces = new List<ReadOnlyMemory<byte>[]>(sides);
        var (width, height) = (0, 0);
        ushort format = 0;
        for (var side = 0; side < sides; side++)
        {
            var sideInfo = txn.ImageInfo[index + side];
            var imageIndex = txn.GetIndex(sideInfo);
            if (imageIndex < 0 || imageIndex >= txn.Images.Count)
            {
                return null;
            }
            var image = txn.Images[imageIndex];
            var records = RecordOrder
                .Select(priority => containers
                    .Select(container => container.FindTexture(sideInfo.TriId, index + side, priority))
                    .FirstOrDefault(record => record != null))
                .OfType<DldTexture>()
                .Select(record => (ReadOnlyMemory<byte>)record.Data)
                .ToArray();
            var sizes = SplitSizes(image.Width, image.Height, image.FourCC, records, out var sideWidth, out var sideHeight);
            if (sizes.Length == 0 || side > 0 && (sideWidth != width || sideHeight != height || image.FourCC != format))
            {
                return null;
            }
            (width, height, format) = (sideWidth, sideHeight, image.FourCC);
            faces.Add(sizes);
        }

        return new StageTexture
        {
            Width = width,
            Height = height,
            FourCc = format,
            Faces = faces,
            Repeats = (info.Flag & InfoRepeats) != 0,
            Area = new Vector4(info.ScaleU, info.ScaleV, info.OffsetU, info.OffsetV)
        };
    }

    /// <summary>
    /// Finds the sizes of a picture in its records. The largest ones can be missing, so the first size that is there
    /// is the one with which the most bytes fit.
    /// </summary>
    public static ReadOnlyMemory<byte>[] SplitSizes(
        int fullWidth,
        int fullHeight,
        ushort format,
        IReadOnlyList<ReadOnlyMemory<byte>> records,
        out int width,
        out int height)
    {
        var best = new List<ReadOnlyMemory<byte>>();
        var bestBytes = 0;
        (width, height) = (0, 0);
        for (var (tryWidth, tryHeight) = (fullWidth, fullHeight); tryWidth > 0 && tryHeight > 0; tryWidth /= 2, tryHeight /= 2)
        {
            var sizes = Split(tryWidth, tryHeight, format, records);
            var bytes = sizes.Sum(size => size.Length);
            if (bytes > bestBytes)
            {
                (best, bestBytes, width, height) = (sizes, bytes, tryWidth, tryHeight);
            }
        }
        return best.ToArray();
    }

    private static List<ReadOnlyMemory<byte>> Split(
        int width,
        int height,
        ushort format,
        IReadOnlyList<ReadOnlyMemory<byte>> records)
    {
        var sizes = new List<ReadOnlyMemory<byte>>();
        var record = 0;
        var offset = 0;
        while (true)
        {
            var length = GetLength(width, height, format);
            while (record < records.Count && records[record].Length == offset)
            {
                record++;
                offset = 0;
            }
            if (length == 0 || record >= records.Count || records[record].Length - offset < length)
            {
                return sizes;
            }
            sizes.Add(records[record].Slice(offset, length));
            offset += length;
            if (width == 1 && height == 1)
            {
                return sizes;
            }
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
    }

    private static int GetLength(int width, int height, ushort format)
    {
        var blockSize = format switch
        {
            9 => 8,
            10 or 11 => 16,
            _ => 0
        };
        return (width + 3) / 4 * ((height + 3) / 4) * blockSize;
    }
}
