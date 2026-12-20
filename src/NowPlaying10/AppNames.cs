using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NowPlaying10;

/// <summary>Turns a media session's app id into the name shown above the title.</summary>
internal static class AppNames
{
    private const string WebView2Exe = "msedgewebview2.exe";

    public static bool IsWebView2(string aumid) =>
        ExeName(aumid).Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase);

    public static string Resolve(string aumid)
    {
        try
        {
            // Packaged (Store) apps.
            var display = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(aumid)?.DisplayInfo?.DisplayName;
            if (!string.IsNullOrWhiteSpace(display)) return display!;
        }
        catch { }

        // Win32 apps report their exe name, e.g. "Spotify.exe" or "chrome.exe".
        string exe = ExeName(aumid);
        foreach (var p in SafeGetByName(exe))
        {
            using (p)
            {
                var desc = Describe(p);
                if (desc is not null) return desc;
            }
        }
        return exe.Length > 0 ? char.ToUpperInvariant(exe[0]) + exe[1..] : aumid;
    }

    /// <summary>
    /// The name of the app that owns the WebView2 that's playing. First choice: follow the
    /// WebView2 process that has an audio session (playing ones first) up to its owner.
    /// Otherwise, if only one app is using WebView2 at all, that one. Otherwise empty:
    /// better no label than a wrong one.
    /// </summary>
    public static string WebView2HostName()
    {
        try
        {
            var procs = Snapshot();

            foreach (int pid in SystemVolume.SessionProcessIds())
            {
                int host = WebView2Owner(procs, pid);
                if (host != 0) return NameOf(procs, host) ?? "";
            }

            var hosts = new HashSet<int>();
            foreach (var (pid, (parent, exe)) in procs)
            {
                if (!exe.Equals(WebView2Exe, StringComparison.OrdinalIgnoreCase)) continue;
                // The WebView2 browser process is the one whose parent isn't WebView2.
                if (!procs.TryGetValue(parent, out var host) || host.Exe.Equals(WebView2Exe, StringComparison.OrdinalIgnoreCase))
                    continue;
                hosts.Add(parent);
            }

            // Several processes of one app (e.g. two windows) still count as one app.
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int pid in hosts)
                if (NameOf(procs, pid) is { } n) names.Add(n);
            return names.Count == 1 ? names.First() : "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// If <paramref name="pid"/> is a WebView2 process, the pid of the app that owns it
    /// (the first ancestor that isn't WebView2); otherwise 0.
    /// </summary>
    private static int WebView2Owner(Dictionary<int, (int Parent, string Exe)> procs, int pid)
    {
        if (!procs.TryGetValue(pid, out var p) || !p.Exe.Equals(WebView2Exe, StringComparison.OrdinalIgnoreCase))
            return 0;
        for (int depth = 0; depth < 8; depth++)
        {
            if (!procs.TryGetValue(p.Parent, out var parent)) return 0; // owner already exited
            if (!parent.Exe.Equals(WebView2Exe, StringComparison.OrdinalIgnoreCase)) return p.Parent;
            p = parent;
        }
        return 0;
    }

    private static string? NameOf(Dictionary<int, (int Parent, string Exe)> procs, int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return Describe(p) ?? Path.GetFileNameWithoutExtension(procs[pid].Exe);
        }
        catch { return null; } // exited
    }

    private static string ExeName(string aumid)
    {
        string exe = aumid;
        int bang = exe.LastIndexOf('!');
        if (bang >= 0) exe = exe[(bang + 1)..];
        exe = Path.GetFileName(exe);
        if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = exe[..^4];
        return exe;
    }

    private static Process[] SafeGetByName(string name)
    {
        try { return Process.GetProcessesByName(name); }
        catch { return Array.Empty<Process>(); }
    }

    private static string? Describe(Process p)
    {
        try
        {
            var desc = p.MainModule?.FileVersionInfo.FileDescription;
            return string.IsNullOrWhiteSpace(desc) ? null : desc;
        }
        catch { return null; } // access denied (elevated process) etc.
    }

    /// <summary>pid → (parent pid, exe file name) for every running process.</summary>
    private static Dictionary<int, (int Parent, string Exe)> Snapshot()
    {
        var result = new Dictionary<int, (int, string)>();
        IntPtr snap = CreateToolhelp32Snapshot(2 /*TH32CS_SNAPPROCESS*/, 0);
        if (snap == new IntPtr(-1)) return result;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                result[(int)e.th32ProcessID] = ((int)e.th32ParentProcessID, e.szExeFile);
        }
        finally
        {
            CloseHandle(snap);
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
