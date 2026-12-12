using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using RiftLens.Models;

namespace RiftLens.Services;

public sealed class ScreenCaptureService
{
    private const uint PwClientOnly = 0x00000001;
    private const uint PwRenderFullContent = 0x00000002;
    private static readonly TimeSpan WindowCaptureCooldown = TimeSpan.FromSeconds(15);

    private IntPtr _suppressedWindowHandle;
    private long _suppressUntilTicks;

    public Bitmap Capture(ScreenRegion region)
    {
        if (!region.IsValid)
        {
            throw new InvalidOperationException("请先框选一个有效的屏幕识别区域。");
        }

        var requested = region.Resolve();
        var available = Rectangle.Intersect(requested, SystemInformation.VirtualScreen);
        if (available.Width < 16 || available.Height < 12)
        {
            throw new InvalidOperationException("识别区域不在当前可用显示器范围内。");
        }

        // When anchored to a game window, prefer DWM-composed window capture so
        // overlapping windows/overlays do not obscure the chat box. Automatically
        // fall back to desktop capture if the target window returns a blank frame
        // (for example, exclusive fullscreen DXGI surfaces).
        if (region.HasRelative
            && GameWindowLocator.TryGetWindowAndClientBounds(region.AnchorProcess, out var hwnd, out var clientBounds)
            && hwnd != IntPtr.Zero
            && !IsWindowCaptureSuppressed(hwnd)
            && TryCaptureWindowSubRegion(hwnd, clientBounds, available, out var windowBitmap))
        {
            return windowBitmap;
        }

        // Capture directly as 24bpp RGB so PaddleOcrEngine avoids an extra 32->24bpp conversion pass.
        var bitmap = new Bitmap(available.Width, available.Height, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(available.Location, Point.Empty, available.Size, CopyPixelOperation.SourceCopy);
        return bitmap;
    }

    private bool IsWindowCaptureSuppressed(IntPtr hwnd) =>
        hwnd == _suppressedWindowHandle && Environment.TickCount64 < _suppressUntilTicks;

    private bool TryCaptureWindowSubRegion(
        IntPtr hwnd,
        Rectangle clientBounds,
        Rectangle screenRegion,
        out Bitmap result)
    {
        result = null!;
        var relX = screenRegion.X - clientBounds.X;
        var relY = screenRegion.Y - clientBounds.Y;
        if (relX < 0
            || relY < 0
            || relX + screenRegion.Width > clientBounds.Width
            || relY + screenRegion.Height > clientBounds.Height)
        {
            return false;
        }

        try
        {
            using var fullClient = new Bitmap(clientBounds.Width, clientBounds.Height, PixelFormat.Format24bppRgb);
            var printed = false;
            using (var g = Graphics.FromImage(fullClient))
            {
                var hdc = g.GetHdc();
                try
                {
                    printed = PrintWindow(hwnd, hdc, PwClientOnly | PwRenderFullContent);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            if (!printed)
            {
                SuppressWindow(hwnd);
                return false;
            }

            var crop = fullClient.Clone(
                new Rectangle(relX, relY, screenRegion.Width, screenRegion.Height),
                PixelFormat.Format24bppRgb);
            if (IsCompletelyBlank(crop))
            {
                crop.Dispose();
                SuppressWindow(hwnd);
                return false;
            }

            result = crop;
            return true;
        }
        catch
        {
            SuppressWindow(hwnd);
            return false;
        }
    }

    private void SuppressWindow(IntPtr hwnd)
    {
        _suppressedWindowHandle = hwnd;
        _suppressUntilTicks = Environment.TickCount64 + (long)WindowCaptureCooldown.TotalMilliseconds;
    }

    private static bool IsCompletelyBlank(Bitmap bitmap)
    {
        var data = bitmap.LockBits(
            new Rectangle(Point.Empty, bitmap.Size),
            ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            var stride = data.Stride;
            var scan0 = data.Scan0;
            var width = bitmap.Width;
            var height = bitmap.Height;
            var rowStep = Math.Max(1, height / 12);
            var colStep = Math.Max(1, width / 16);
            var rowBytes = width * 3;
            var row = new byte[rowBytes];
            for (var y = 0; y < height; y += rowStep)
            {
                Marshal.Copy(IntPtr.Add(scan0, y * stride), row, 0, rowBytes);
                for (var x = 0; x < width; x += colStep)
                {
                    var off = x * 3;
                    if (row[off] > 4 || row[off + 1] > 4 || row[off + 2] > 4)
                    {
                        return false;
                    }
                }
            }
            return true;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint flags);
}
