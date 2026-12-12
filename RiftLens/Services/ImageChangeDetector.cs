using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RiftLens.Services;

public sealed class ImageChangeDetector
{
    private const int SignatureWidth = 64;
    private const int SignatureHeight = 24;
    private const int SignatureLength = SignatureWidth * SignatureHeight;

    private byte[] _previous = new byte[SignatureLength];
    private byte[] _current = new byte[SignatureLength];
    private byte[] _rowScratch = Array.Empty<byte>();
    private bool _hasPrevious;

    public bool HasMeaningfulChange(Bitmap bitmap, double threshold)
    {
        FillSignature(bitmap, _current);
        if (!_hasPrevious)
        {
            SwapBuffers();
            _hasPrevious = true;
            return true;
        }

        if (threshold <= 0)
        {
            SwapBuffers();
            return true;
        }

        var changed = 0;
        var current = _current;
        var previous = _previous;
        for (var index = 0; index < SignatureLength; index++)
        {
            var diff = current[index] - previous[index];
            if (diff >= 18 || diff <= -18)
            {
                changed++;
            }
        }

        SwapBuffers();
        return changed / (double)SignatureLength >= Math.Clamp(threshold, 0.005, 0.5);
    }

    public void Reset() => _hasPrevious = false;

    private void SwapBuffers() => (_previous, _current) = (_current, _previous);

    private void FillSignature(Bitmap source, byte[] destination)
    {
        var width = source.Width;
        var height = source.Height;
        if (width <= 0 || height <= 0)
        {
            Array.Clear(destination);
            return;
        }

        var pixelFormat = source.PixelFormat;
        var bytesPerPixel = pixelFormat switch
        {
            PixelFormat.Format24bppRgb => 3,
            PixelFormat.Format32bppRgb or PixelFormat.Format32bppArgb or PixelFormat.Format32bppPArgb => 4,
            _ => 0
        };

        using var converted = bytesPerPixel == 0
            ? source.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format32bppArgb)
            : null;
        var target = converted ?? source;
        if (bytesPerPixel == 0)
        {
            pixelFormat = PixelFormat.Format32bppArgb;
            bytesPerPixel = 4;
        }

        var bounds = new Rectangle(0, 0, width, height);
        var data = target.LockBits(bounds, ImageLockMode.ReadOnly, pixelFormat);
        try
        {
            var stride = data.Stride;
            var absStride = Math.Abs(stride);
            var rowBytes = width * bytesPerPixel;
            if (_rowScratch.Length < rowBytes)
            {
                _rowScratch = new byte[Math.Max(rowBytes, absStride)];
            }

            var rowScratch = _rowScratch;
            var scan0 = data.Scan0;
            for (var sy = 0; sy < SignatureHeight; sy++)
            {
                var srcY = Math.Min(height - 1, (int)(((sy + 0.5) * height) / SignatureHeight));
                var rowPtr = IntPtr.Add(scan0, srcY * stride);
                Marshal.Copy(rowPtr, rowScratch, 0, rowBytes);

                var dstRow = sy * SignatureWidth;
                for (var sx = 0; sx < SignatureWidth; sx++)
                {
                    var srcX = Math.Min(width - 1, (int)(((sx + 0.5) * width) / SignatureWidth));
                    var offset = srcX * bytesPerPixel;
                    var blue = rowScratch[offset];
                    var green = rowScratch[offset + 1];
                    var red = rowScratch[offset + 2];
                    var luminance = (red * 54 + green * 183 + blue * 19) >> 8;
                    destination[dstRow + sx] = (byte)(luminance & ~7);
                }
            }
        }
        finally
        {
            target.UnlockBits(data);
        }
    }
}
