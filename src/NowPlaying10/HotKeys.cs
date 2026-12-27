using System.Runtime.InteropServices;

namespace NowPlaying10;

/// <summary>
/// Claims volume / media keys with RegisterHotKey. A claimed key goes only to us, so
/// Windows doesn't change the volume or show its own flyout. Releasing a key hands it
/// straight back to Windows. Unlike a keyboard hook, this never sees any other key.
/// </summary>
internal sealed class HotKeys : NativeWindow, IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private readonly Action<int> _onKey;
    private readonly HashSet<int> _claimed = new();

    public HotKeys(Action<int> onKey)
    {
        _onKey = onKey;
        CreateHandle(new CreateParams { Caption = "NowPlaying10.HotKeys" });
    }

    /// <summary>Claim or release one key. Returns false if another app already holds it.</summary>
    public bool Set(int vk, bool claim)
    {
        if (claim)
        {
            if (_claimed.Contains(vk)) return true;
            // Holding a volume key keeps stepping; holding any other key acts once.
            uint modifiers = vk is Native.VK_VOLUME_UP or Native.VK_VOLUME_DOWN ? 0 : MOD_NOREPEAT;
            if (!RegisterHotKey(Handle, vk, modifiers, (uint)vk)) return false; // id = vk
            _claimed.Add(vk);
        }
        else if (_claimed.Remove(vk))
        {
            UnregisterHotKey(Handle, vk);
        }
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
            _onKey((int)m.WParam);
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (int vk in _claimed) UnregisterHotKey(Handle, vk);
        _claimed.Clear();
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
