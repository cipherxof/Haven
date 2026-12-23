using System;

namespace HavenStudio.Formats.Dds;

/// <summary>Builds DXT5 data for pictures that are white and only differ in how opaque they are.</summary>
public static class Dxt5Encoder
{
    private const int BlockSize = 16;

    /// <summary>The picture and all smaller versions of it, down to one pixel.</summary>
    /// <param name="alpha">One value for every pixel, from the top left.</param>
    public static DdsTextureData EncodeWhite(int width, int height, byte[] alpha)
    {
        ArgumentNullException.ThrowIfNull(alpha);
        ArgumentOutOfRangeException.ThrowIfNotEqual(alpha.Length, width * height);
        var main = EncodeLevel(width, height, alpha);
        var smaller = Array.Empty<byte>();
        var levels = 1;
        var (levelWidth, levelHeight) = (width, height);
        while (levelWidth > 1 || levelHeight > 1)
        {
            (alpha, levelWidth, levelHeight) = Halve(levelWidth, levelHeight, alpha);
            smaller = [.. smaller, .. EncodeLevel(levelWidth, levelHeight, alpha)];
            levels++;
        }
        return new DdsTextureData(width, height, "DXT5", levels, main, smaller);
    }

    private static (byte[] Alpha, int Width, int Height) Halve(int width, int height, byte[] alpha)
    {
        var (halfWidth, halfHeight) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
        var half = new byte[halfWidth * halfHeight];
        for (var y = 0; y < halfHeight; y++)
        {
            for (var x = 0; x < halfWidth; x++)
            {
                var (right, below) = (Math.Min(2 * x + 1, width - 1), Math.Min(2 * y + 1, height - 1));
                half[y * halfWidth + x] = (byte)((alpha[2 * y * width + 2 * x] + alpha[2 * y * width + right] +
                    alpha[below * width + 2 * x] + alpha[below * width + right] + 2) / 4);
            }
        }
        return (half, halfWidth, halfHeight);
    }

    private static byte[] EncodeLevel(int width, int height, byte[] alpha)
    {
        var (columns, rows) = ((width + 3) / 4, (height + 3) / 4);
        var data = new byte[columns * rows * BlockSize];
        Span<byte> pixels = stackalloc byte[16];
        for (var block = 0; block < columns * rows; block++)
        {
            for (var pixel = 0; pixel < pixels.Length; pixel++)
            {
                var x = Math.Min(block % columns * 4 + pixel % 4, width - 1);
                var y = Math.Min(block / columns * 4 + pixel / 4, height - 1);
                pixels[pixel] = alpha[y * width + x];
            }
            var target = data.AsSpan(block * BlockSize, BlockSize);
            EncodeAlpha(pixels, target[..8]);
            // Both colors of the block are white, so that the numbers of the pixels do not matter.
            target.Slice(8, 4).Fill(0xFF);
        }
        return data;
    }

    /// <summary>
    /// A block has two values and those between them. With the smaller one first there are four in between, and 0 and
    /// 255 besides. Otherwise there are six.
    /// </summary>
    private static void EncodeAlpha(ReadOnlySpan<byte> pixels, Span<byte> block)
    {
        byte lowest = 255, highest = 0, lowestInside = 255, highestInside = 0;
        foreach (var pixel in pixels)
        {
            (lowest, highest) = (Math.Min(lowest, pixel), Math.Max(highest, pixel));
            if (pixel is not (0 or 255))
            {
                (lowestInside, highestInside) = (Math.Min(lowestInside, pixel), Math.Max(highestInside, pixel));
            }
        }
        if (lowestInside > highestInside)
        {
            (lowestInside, highestInside) = (0, 255);
        }
        Span<byte> other = stackalloc byte[8];
        var error = Encode(pixels, lowestInside, highestInside, block);
        if (highest > lowest && Encode(pixels, highest, lowest, other) < error)
        {
            other.CopyTo(block);
        }
    }

    /// <returns>How far the block is from the pixels.</returns>
    private static int Encode(ReadOnlySpan<byte> pixels, byte first, byte second, Span<byte> block)
    {
        Span<int> values = stackalloc int[8];
        (values[0], values[1]) = (first, second);
        var steps = first > second ? 7 : 5;
        for (var step = 1; step < steps; step++)
        {
            values[step + 1] = ((steps - step) * first + step * second) / steps;
        }
        if (steps == 5)
        {
            (values[6], values[7]) = (0, 255);
        }

        var error = 0;
        var numbers = 0UL;
        for (var pixel = 0; pixel < pixels.Length; pixel++)
        {
            var best = 0;
            for (var value = 1; value < values.Length; value++)
            {
                if (Math.Abs(values[value] - pixels[pixel]) < Math.Abs(values[best] - pixels[pixel]))
                {
                    best = value;
                }
            }
            error += (values[best] - pixels[pixel]) * (values[best] - pixels[pixel]);
            numbers |= (ulong)best << (3 * pixel);
        }
        (block[0], block[1]) = (first, second);
        for (var index = 0; index < 6; index++)
        {
            block[index + 2] = (byte)(numbers >> (8 * index));
        }
        return error;
    }
}
