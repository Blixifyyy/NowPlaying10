using System.ComponentModel;
using System.Runtime.InteropServices;

namespace NowPlaying10;

/// <summary>
/// Global low-level keyboard hook. The handler returns true to swallow the key so
/// Windows 11 never sees it (and therefore never shows its own flyout).
/// Runs on the thread that created it, which must pump messages (the UI thread).
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    private readonly Native.LowLevelKeyboardProc _proc; // keep the delegate alive
    private readonly Func<int, bool, bool> _handler;
    private readonly HashSet<int> _swallowedDown = new();
    private IntPtr _hook;

    public KeyboardHook(Func<int, bool, bool> handler)
    {
        _handler = handler;
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            bool down = msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
            bool up = msg is Native.WM_KEYUP or Native.WM_SYSKEYUP;
            int vk = Marshal.ReadInt32(lParam); // KBDLLHOOKSTRUCT.vkCode

            if (IsInteresting(vk))
            {
                if (down)
                {
                    bool swallow = false;
                    try { swallow = _handler(vk, true); } catch { /* never let the hook die */ }
                    if (swallow)
                    {
                        _swallowedDown.Add(vk);
                        return 1;
                    }
                }
                else if (up && _swallowedDown.Remove(vk))
                {
                    return 1; // swallow the matching key-up too
                }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static bool IsInteresting(int vk) => vk is >= Native.VK_VOLUME_MUTE and <= Native.VK_MEDIA_PLAY_PAUSE;

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}
