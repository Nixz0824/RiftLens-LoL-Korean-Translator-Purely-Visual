using System.Runtime.InteropServices;

namespace RiftLens.Services;

/// <summary>
/// Registers lightweight Win32 global hotkeys so players can pause/resume
/// listening or mute/unmute speech without leaving the game window.
/// Registration failures (e.g. another app owns the shortcut) degrade silently.
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    public const int WmHotkey = 0x0312;
    public const int HotkeyTogglePauseId = 0x524C01;
    public const int HotkeyToggleMuteId = 0x524C02;

    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkP = 0x50;
    private const uint VkM = 0x4D;

    private IntPtr _windowHandle;
    private bool _pauseRegistered;
    private bool _muteRegistered;
    private bool _disposed;

    public bool IsPauseHotkeyActive => _pauseRegistered;
    public bool IsMuteHotkeyActive => _muteRegistered;

    public void UpdateRegistration(IntPtr windowHandle, bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        UnregisterAll();
        _windowHandle = windowHandle;
        if (!enabled || windowHandle == IntPtr.Zero)
        {
            return;
        }

        const uint modifiers = ModControl | ModShift | ModNoRepeat;
        _pauseRegistered = TryRegister(windowHandle, HotkeyTogglePauseId, modifiers, VkP);
        _muteRegistered = TryRegister(windowHandle, HotkeyToggleMuteId, modifiers, VkM);
    }

    public static GlobalHotkeyAction? TryMatchMessage(int message, IntPtr wParam)
    {
        if (message != WmHotkey)
        {
            return null;
        }

        var id = wParam.ToInt32();
        return id switch
        {
            HotkeyTogglePauseId => GlobalHotkeyAction.TogglePause,
            HotkeyToggleMuteId => GlobalHotkeyAction.ToggleMute,
            _ => null
        };
    }

    public void UnregisterAll()
    {
        if (_windowHandle == IntPtr.Zero)
        {
            _pauseRegistered = false;
            _muteRegistered = false;
            return;
        }

        if (_pauseRegistered)
        {
            try { UnregisterHotKey(_windowHandle, HotkeyTogglePauseId); } catch { }
            _pauseRegistered = false;
        }
        if (_muteRegistered)
        {
            try { UnregisterHotKey(_windowHandle, HotkeyToggleMuteId); } catch { }
            _muteRegistered = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        UnregisterAll();
        _windowHandle = IntPtr.Zero;
    }

    private static bool TryRegister(IntPtr hwnd, int id, uint modifiers, uint virtualKey)
    {
        try
        {
            return RegisterHotKey(hwnd, id, modifiers, virtualKey);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

public enum GlobalHotkeyAction
{
    TogglePause,
    ToggleMute
}
