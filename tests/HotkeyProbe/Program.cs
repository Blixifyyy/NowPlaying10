// Checks whether RegisterHotKey can claim the volume/media keys, and whether a
// claimed key still reaches the shell (which is what changes the volume and shows
// Windows' own flyout). Writes results to probe-results.txt; exit code 1 if a check fails.
using System.Diagnostics;
using System.Runtime.InteropServices;
using NowPlaying10;

internal static class Program
{
    static readonly List<string> Log = new();
    static void W(string s) { Log.Add(s); Console.WriteLine(s); }

    [STAThread]
    static int Main()
    {
        int failures = 0;
        var form = new ProbeForm();
        _ = form.Handle;
        W($"OS: {Environment.OSVersion} / {RuntimeInformation.OSDescription} / {RuntimeInformation.OSArchitecture}");
        W($"explorer running: {Process.GetProcessesByName("explorer").Length > 0}");
        W($"RegisterShellHookWindow: {RegisterShellHookWindow(form.Handle)}");
        W($"audio endpoint: {(SystemVolume.TryGet(out float v0, out bool m0) ? $"yes, volume {v0:P0}, muted {m0}" : "none")}");

        var keys = new (string Name, int Vk)[]
        {
            ("VolumeUp", 0xAF), ("VolumeDown", 0xAE), ("VolumeMute", 0xAD),
            ("PlayPause", 0xB3), ("Next", 0xB0), ("Prev", 0xB1), ("Stop", 0xB2),
        };

        foreach (var (name, vk) in keys)
        {
            // Control: nothing registered, the key should reach the shell.
            var control = Run(form, vk, register: false);
            // Claimed: RegisterHotKey with no modifiers.
            var claimed = Run(form, vk, register: true);

            W($"{name,-11} control: shellAppCmd={control.ShellAppCommands} keydown={control.KeyDowns} vol={control.VolumeDelta}" +
              $" | hotkey: registered={claimed.Registered} WM_HOTKEY={claimed.Hotkeys} shellAppCmd={claimed.ShellAppCommands} keydown={claimed.KeyDowns} vol={claimed.VolumeDelta}");

            if (!claimed.Registered) { W($"  FAIL {name}: RegisterHotKey failed (error {claimed.Error})"); failures++; }
            else if (claimed.Hotkeys == 0) { W($"  FAIL {name}: no WM_HOTKEY"); failures++; }
            if (claimed.ShellAppCommands > 0 || claimed.KeyDowns > 0 || claimed.VolumeDelta is not ("0" or "n/a")) { W($"  FAIL {name}: key leaked through while registered"); failures++; }
            if (control.ShellAppCommands == 0 && control.KeyDowns == 0 && control.VolumeDelta is "0" or "n/a")
                W($"  NOTE {name}: control saw nothing either, so the 'not leaked' result is inconclusive");
        }

        // Auto-repeat: holding a key sends repeated key-downs. Without MOD_NOREPEAT each should be a WM_HOTKEY.
        {
            bool ok = RegisterHotKey(form.Handle, 99, 0, 0xAF);
            form.Reset();
            for (int i = 0; i < 5; i++) Send(0xAF, up: false);
            Send(0xAF, up: true);
            Pump(400);
            UnregisterHotKey(form.Handle, 99);
            W($"Repeat: registered={ok} 5 key-downs -> WM_HOTKEY={form.Hotkeys}");
            if (form.Hotkeys < 5) { W("  FAIL repeat: holding the key would not repeat"); failures++; }
        }

        // Register/unregister on the fly (used to pass media keys through when nothing is playing).
        {
            RegisterHotKey(form.Handle, 98, 0, 0xB3);
            UnregisterHotKey(form.Handle, 98);
            var after = Run(form, 0xB3, register: false);
            W($"After unregister: shellAppCmd={after.ShellAppCommands} keydown={after.KeyDowns} (should match the PlayPause control)");
        }

        W(failures == 0 ? "RESULT: PASS" : $"RESULT: FAIL ({failures})");
        File.WriteAllLines("probe-results.txt", Log);
        return failures == 0 ? 0 : 1;
    }

    record Result(bool Registered, int Error, int Hotkeys, int ShellAppCommands, int KeyDowns, string VolumeDelta);

    static Result Run(ProbeForm form, int vk, bool register)
    {
        bool registered = false; int err = 0;
        if (register)
        {
            registered = RegisterHotKey(form.Handle, 1, 0, (uint)vk);
            if (!registered) err = Marshal.GetLastWin32Error();
        }
        bool hasVol = SystemVolume.TryGet(out float before, out bool muteBefore);
        form.Reset();
        Send(vk, up: false);
        Send(vk, up: true);
        Pump(600);
        string delta = "n/a";
        if (hasVol && SystemVolume.TryGet(out float after, out bool muteAfter))
            delta = (Math.Abs(after - before) > 0.001f || muteAfter != muteBefore) ? $"{before:P0}->{after:P0}{(muteAfter != muteBefore ? " mute" : "")}" : "0";
        if (registered) UnregisterHotKey(form.Handle, 1);
        // Undo any change made by the control run so each test starts from the same place.
        if (hasVol && delta != "0") { SystemVolume.Set(before); if (muteBefore) SystemVolume.ToggleMute(); }
        return new Result(registered, err, form.Hotkeys, form.ShellAppCommands, form.KeyDowns, delta);
    }

    static void Pump(int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(10); }
    }

    static void Send(int vk, bool up)
    {
        var input = new INPUT { type = 1 };
        input.u.ki = new KEYBDINPUT { wVk = (ushort)vk, dwFlags = 1u /*EXTENDEDKEY*/ | (up ? 2u : 0u) };
        uint n = SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        if (n != 1) W($"  SendInput failed: {Marshal.GetLastWin32Error()}");
    }

    sealed class ProbeForm : Form
    {
        static readonly int ShellHookMsg = RegisterWindowMessage("SHELLHOOK");
        public int Hotkeys, ShellAppCommands, KeyDowns;
        public void Reset() => Hotkeys = ShellAppCommands = KeyDowns = 0;
        public ProbeForm() { ShowInTaskbar = false; Text = "HotkeyProbe"; }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312) Hotkeys++;                                  // WM_HOTKEY
            else if (m.Msg == ShellHookMsg && (int)m.WParam == 12) ShellAppCommands++; // HSHELL_APPCOMMAND
            else if (m.Msg is 0x0100 or 0x0104) KeyDowns++;                  // only if we have focus
            base.WndProc(ref m);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] static extern bool RegisterShellHookWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
}
