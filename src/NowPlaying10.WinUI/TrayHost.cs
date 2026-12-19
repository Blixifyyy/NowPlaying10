using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NowPlaying10;

/// <summary>
/// A hidden Win32 window that owns the tray icon, its menu and the volume / media
/// hotkeys. WinUI has no tray icon of its own, and this keeps the WinUI side to the flyout.
/// </summary>
internal sealed class TrayHost : IDisposable
{
    private const int WM_APP_TRAY = 0x8001;
    private const int WM_HOTKEY = 0x0312;
    private const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
    private const uint MF_STRING = 0, MF_CHECKED = 8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;
    private const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 2, TPM_BOTTOMALIGN = 0x20;

    private readonly Settings _settings;
    private readonly Action<int> _onKey;
    private readonly Action _onShow, _onSettingsChanged, _onExit;
    private readonly WndProc _wndProc; // keep the delegate alive
    private readonly HashSet<int> _claimed = new();
    private readonly int _taskbarCreated;
    private readonly IntPtr _hwnd;
    private IntPtr _icon;

    public TrayHost(Settings settings, Action<int> onKey, Action onShow, Action onSettingsChanged, Action onExit)
    {
        _settings = settings;
        _onKey = onKey;
        _onShow = onShow;
        _onSettingsChanged = onSettingsChanged;
        _onExit = onExit;
        _wndProc = Proc;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = "NowPlaying10.TrayHost",
        };
        RegisterClassEx(ref wc);
        _hwnd = CreateWindowEx(0, wc.lpszClassName, "NowPlaying10", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        AddTrayIcon();
    }

    /// <summary>Claim or release one key. Returns false if another app already holds it.</summary>
    public bool SetHotKey(int vk, bool claim)
    {
        if (claim)
        {
            if (_claimed.Contains(vk)) return true;
            if (!RegisterHotKey(_hwnd, vk, 0, (uint)vk)) return false;
            _claimed.Add(vk);
        }
        else if (_claimed.Remove(vk))
        {
            UnregisterHotKey(_hwnd, vk);
        }
        return true;
    }

    public void Notify(string text)
    {
        var data = NewData(NIF_INFO);
        data.szInfo = text;
        data.szInfoTitle = "NowPlaying10";
        data.dwInfoFlags = 2; // NIIF_WARNING
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void AddTrayIcon()
    {
        if (_icon == IntPtr.Zero)
        {
            bool lightTaskbar = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0) is int v && v != 0;
            string file = Path.Combine(AppContext.BaseDirectory, "Assets", lightTaskbar ? "tray-black.ico" : "tray-white.ico");
            int size = GetSystemMetrics(49 /*SM_CXSMICON*/);
            _icon = LoadImage(IntPtr.Zero, file, 1 /*IMAGE_ICON*/, size, size, 0x10 /*LR_LOADFROMFILE*/);
        }
        var data = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        data.uCallbackMessage = WM_APP_TRAY;
        data.hIcon = _icon;
        data.szTip = "NowPlaying10";
        Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private NOTIFYICONDATA NewData(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        szTip = "", szInfo = "", szInfoTitle = "",
    };

    private IntPtr Proc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_HOTKEY)
            {
                _onKey((int)wParam);
                return IntPtr.Zero;
            }
            if (msg == WM_APP_TRAY)
            {
                int ev = (int)lParam & 0xFFFF;
                if (ev == WM_LBUTTONUP) _onShow();
                else if (ev is WM_RBUTTONUP or WM_CONTEXTMENU) ShowMenu();
                return IntPtr.Zero;
            }
            if (msg == _taskbarCreated)
            {
                AddTrayIcon(); // Explorer restarted
                return IntPtr.Zero;
            }
        }
        catch { /* never let an exception unwind into native code */ }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    // ---- menu --------------------------------------------------------------

    private void ShowMenu()
    {
        var actions = new Dictionary<int, Action>();
        int next = 1;
        IntPtr Item(IntPtr menu, string text, bool check, Action act)
        {
            int id = next++;
            actions[id] = act;
            AppendMenu(menu, MF_STRING | (check ? MF_CHECKED : 0), (IntPtr)id, text);
            return menu;
        }
        IntPtr Sub(IntPtr menu, string text, IntPtr sub)
        {
            AppendMenu(menu, MF_POPUP, sub, text);
            return menu;
        }

        var s = _settings;
        IntPtr root = CreatePopupMenu();
        Item(root, "Show flyout", false, _onShow);
        AppendMenu(root, MF_SEPARATOR, IntPtr.Zero, null);
        Item(root, "Handle volume keys", s.HandleVolumeKeys, () => s.HandleVolumeKeys = !s.HandleVolumeKeys);
        Item(root, "Handle media keys", s.HandleMediaKeys, () => s.HandleMediaKeys = !s.HandleMediaKeys);
        Item(root, "Show when the track changes", s.ShowOnTrackChange, () => s.ShowOnTrackChange = !s.ShowOnTrackChange);

        IntPtr pos = CreatePopupMenu();
        foreach (var (label, value) in new[]
                 {
                     ("Top left (Windows 10)", FlyoutPosition.TopLeft), ("Top center", FlyoutPosition.TopCenter),
                     ("Top right", FlyoutPosition.TopRight), ("Bottom center", FlyoutPosition.BottomCenter),
                 })
            Item(pos, label, s.Position == value, () => s.Position = value);
        Sub(root, "Position", pos);

        IntPtr hide = CreatePopupMenu();
        foreach (int ms in new[] { 2000, 3000, 5000, 8000 })
            Item(hide, $"{ms / 1000} seconds", s.HideAfterMs == ms, () => s.HideAfterMs = ms);
        Sub(root, "Hide after", hide);

        IntPtr step = CreatePopupMenu();
        foreach (int v in new[] { 1, 2, 5, 10 })
            Item(step, $"{v}%", s.VolumeStep == v, () => s.VolumeStep = v);
        Sub(root, "Volume step", step);

        bool startup = Startup.IsEnabled;
        int startupId = next;
        Item(root, "Start with Windows", startup, () => { try { Startup.IsEnabled = !startup; } catch { } });
        AppendMenu(root, MF_SEPARATOR, IntPtr.Zero, null);
        int exitId = next;
        Item(root, "Exit", false, _onExit);

        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd); // required so the menu closes when you click elsewhere
        int cmd = TrackPopupMenuEx(root, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.X, pt.Y, _hwnd, IntPtr.Zero);
        DestroyMenu(root); // also destroys the submenus

        if (cmd != 0 && actions.TryGetValue(cmd, out var action))
        {
            action();
            if (cmd != exitId && cmd != startupId && cmd != 1) _onSettingsChanged();
        }
    }

    public void Dispose()
    {
        foreach (int vk in _claimed) UnregisterHotKey(_hwnd, vk);
        _claimed.Clear();
        var data = NewData(0);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        DestroyWindow(_hwnd);
    }

    // ---- interop -----------------------------------------------------------

    private delegate IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize; public IntPtr hWnd; public uint uID, uFlags; public int uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint msg, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImage(IntPtr inst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, IntPtr id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
}
