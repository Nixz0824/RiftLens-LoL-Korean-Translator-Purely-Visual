using System.Buffers;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RiftLens.Services;

/// <summary>
/// Conservative, local-only preflight for a large opaque obstruction covering
/// the selected crop. It runs before JPEG encoding or any Vision network call.
/// Ambiguous frames are allowed; only a dominant, contiguous flat surface is
/// blocked to avoid suppressing normal game backgrounds.
/// </summary>
public static class VisionUploadGuard
{
    private const int SampleWidth = 64;
    private const int SampleHeight = 32;
    private const int SampleCount = SampleWidth * SampleHeight;
    private const int TileColumns = 16;
    private const int TileRows = 8;
    private const int TileCount = TileColumns * TileRows;
    private const int QuantizedBins = 512; // 8 * 8 * 8

    public static VisionUploadDecision Evaluate(Bitmap source)
    {
        if (source.Width < 16 || source.Height < 12)
        {
            return new VisionUploadDecision(true, "capture_too_small", 1, 1);
        }

        Span<ushort> quantized = stackalloc ushort[SampleCount];
        Span<int> bins = stackalloc int[QuantizedBins];
        bins.Clear();
        SampleQuantizedPixels(source, quantized, bins);

        var dominantKey = 0;
        var dominantValue = 0;
        for (var bin = 0; bin < QuantizedBins; bin++)
        {
            var count = bins[bin];
            if (count > dominantValue)
            {
                dominantValue = count;
                dominantKey = bin;
            }
        }
        var dominantRatio = dominantValue / (double)SampleCount;

        Span<bool> flatTiles = stackalloc bool[TileCount];
        var tileWidth = SampleWidth / TileColumns;
        var tileHeight = SampleHeight / TileRows;
        var tilePixels = tileWidth * tileHeight;
        var flatThreshold = (int)Math.Ceiling(tilePixels * 0.48);
        for (var tileY = 0; tileY < TileRows; tileY++)
        {
            for (var tileX = 0; tileX < TileColumns; tileX++)
            {
                var matching = 0;
                var yEnd = (tileY + 1) * tileHeight;
                var xEnd = (tileX + 1) * tileWidth;
                for (var y = tileY * tileHeight; y < yEnd; y++)
                {
                    var rowOffset = y * SampleWidth;
                    for (var x = tileX * tileWidth; x < xEnd; x++)
                    {
                        if (quantized[rowOffset + x] == dominantKey)
                        {
                            matching++;
                        }
                    }
                }
                flatTiles[tileY * TileColumns + tileX] = matching >= flatThreshold;
            }
        }

        var largestComponent = LargestComponent(flatTiles);
        var componentRatio = largestComponent.Count / (double)TileCount;
        var wideEnough = largestComponent.Width >= Math.Ceiling(TileColumns * 0.58);
        var tallEnough = largestComponent.Height >= Math.Ceiling(TileRows * 0.50);
        var shouldBlock = dominantRatio >= 0.68
            && componentRatio >= 0.68
            && wideEnough
            && tallEnough;
        return new VisionUploadDecision(
            shouldBlock,
            shouldBlock ? "large_opaque_obstruction" : string.Empty,
            dominantRatio,
            componentRatio);
    }

    private static void SampleQuantizedPixels(
        Bitmap source,
        Span<ushort> quantized,
        Span<int> bins)
    {
        var width = source.Width;
        var height = source.Height;
        var pixelFormat = source.PixelFormat;
        var bytesPerPixel = pixelFormat switch
        {
            PixelFormat.Format24bppRgb => 3,
            PixelFormat.Format32bppRgb or PixelFormat.Format32bppArgb or PixelFormat.Format32bppPArgb => 4,
            _ => 0
        };

        using var converted = bytesPerPixel == 0
            ? source.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format24bppRgb)
            : null;
        var target = converted ?? source;
        if (bytesPerPixel == 0)
        {
            pixelFormat = PixelFormat.Format24bppRgb;
            bytesPerPixel = 3;
        }

        var data = target.LockBits(
            new Rectangle(Point.Empty, target.Size),
            ImageLockMode.ReadOnly,
            pixelFormat);
        var rowBytes = width * bytesPerPixel;
        var rowScratch = ArrayPool<byte>.Shared.Rent(rowBytes);
        try
        {
            var stride = data.Stride;
            var scan0 = data.Scan0;
            for (var sy = 0; sy < SampleHeight; sy++)
            {
                var srcY = Math.Min(height - 1, (int)(((sy + 0.5) * height) / SampleHeight));
                Marshal.Copy(IntPtr.Add(scan0, srcY * stride), rowScratch, 0, rowBytes);
                var dstRow = sy * SampleWidth;
                for (var sx = 0; sx < SampleWidth; sx++)
                {
                    var srcX = Math.Min(width - 1, (int)(((sx + 0.5) * width) / SampleWidth));
                    var offset = srcX * bytesPerPixel;
                    var bin = ((rowScratch[offset + 2] >> 5) << 6)
                        | ((rowScratch[offset + 1] >> 5) << 3)
                        | (rowScratch[offset] >> 5);
                    quantized[dstRow + sx] = (ushort)bin;
                    bins[bin]++;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rowScratch);
            target.UnlockBits(data);
        }
    }

    private static Component LargestComponent(ReadOnlySpan<bool> mask)
    {
        Span<bool> visited = stackalloc bool[TileCount];
        Span<int> queue = stackalloc int[TileCount];
        visited.Clear();
        var best = new Component(0, 0, 0);
        for (var start = 0; start < TileCount; start++)
        {
            if (!mask[start] || visited[start]) continue;
            var head = 0;
            var tail = 0;
            queue[tail++] = start;
            visited[start] = true;
            var count = 0;
            var minX = TileColumns;
            var maxX = 0;
            var minY = TileRows;
            var maxY = 0;
            while (head < tail)
            {
                var index = queue[head++];
                var x = index % TileColumns;
                var y = index / TileColumns;
                count++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                if (x > 0 && mask[index - 1] && !visited[index - 1])
                {
                    visited[index - 1] = true;
                    queue[tail++] = index - 1;
                }
                if (x + 1 < TileColumns && mask[index + 1] && !visited[index + 1])
                {
                    visited[index + 1] = true;
                    queue[tail++] = index + 1;
                }
                if (y > 0 && mask[index - TileColumns] && !visited[index - TileColumns])
                {
                    visited[index - TileColumns] = true;
                    queue[tail++] = index - TileColumns;
                }
                if (y + 1 < TileRows && mask[index + TileColumns] && !visited[index + TileColumns])
                {
                    visited[index + TileColumns] = true;
                    queue[tail++] = index + TileColumns;
                }
            }

            var component = new Component(count, maxX - minX + 1, maxY - minY + 1);
            if (component.Count > best.Count) best = component;
        }
        return best;
    }

    private readonly record struct Component(int Count, int Width, int Height);
}

public sealed record VisionUploadDecision(
    bool ShouldBlock,
    string Reason,
    double DominantColourRatio,
    double CoveredTileRatio);
