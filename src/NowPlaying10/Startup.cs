using Microsoft.Win32;

namespace NowPlaying10;

/// <summary>"Start with Windows" via the per-user Run key (no admin, no scheduled task).</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NowPlaying10";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NowPlaying10";

    /// <summary>
    /// After the app has updated itself, keeps the version Windows lists under "Installed apps"
    /// in step. Does nothing for a copy that wasn't put there by the installer.
    /// </summary>
    public static void RefreshInstalledVersion(string version)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
            if (key?.GetValue("InstallLocation") is not string installed) return;
            if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(installed)),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)),
                    StringComparison.OrdinalIgnoreCase))
                return;
            key.SetValue("DisplayVersion", version);
        }
        catch { /* cosmetic */ }
    }

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
                key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
            else
                key.DeleteValue(ValueName, false);
        }
    }
}
