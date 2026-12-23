using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace NowPlaying10;

internal sealed record UpdateInfo(Version Version, string DownloadUrl, string? Sha256);

/// <summary>
/// Updates the app from its GitHub releases. A check is one HTTPS request. Installing
/// downloads the release zip to the temp folder, then the new version's own exe runs
/// from there, waits for this process to exit, copies itself over the app folder and
/// starts it again. No installer, no service, no admin rights.
/// </summary>
internal static class Updater
{
    private const string Repo = "Blixifyyy/NowPlaying10";
    private const string ExeName = "NowPlaying10.exe";
    private const string AssetName = "NowPlaying10-win-x64.zip";
    private const string LatestUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
    private const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
    private const string StagePrefix = "NowPlaying10-update-";
    private const long MaxDownloadBytes = 200L * 1024 * 1024;

    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
    public const string ApplyArg = "--apply-update";
    public const string UpdatedArg = "--updated";

    public static Version Current { get; } = Normalize(typeof(Updater).Assembly.GetName().Version);

    public static string Display(Version v) => v.ToString(3);

    // ---- checking ----------------------------------------------------------

    /// <summary>The newest release if it is newer than this build, otherwise null. Throws if the check fails.</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        using var http = CreateClient(TimeSpan.FromSeconds(20));
        string json = await http.GetStringAsync(LatestUrl);
        return ParseLatest(json, Current);
    }

    public static UpdateInfo? ParseLatest(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!TryParseTag(root.GetProperty("tag_name").GetString(), out var version) || version <= current)
            return null;
        if (!root.TryGetProperty("assets", out var assets))
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName) continue;
            string? url = asset.GetProperty("browser_download_url").GetString();
            if (url is null || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) return null;

            string? sha = null;
            if (asset.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String &&
                digest.GetString() is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha = d["sha256:".Length..];
            return new UpdateInfo(version, url, sha);
        }
        return null; // the release has no build attached (yet)
    }

    public static bool TryParseTag(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrEmpty(tag) || (tag[0] != 'v' && tag[0] != 'V')) return false;
        if (!Version.TryParse(tag[1..], out var parsed)) return false;
        version = Normalize(parsed);
        return true;
    }

    private static Version Normalize(Version? v) =>
        v is null ? new Version(0, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NowPlaying10/" + Display(Current));
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    // ---- installing --------------------------------------------------------

    /// <summary>True if the app folder can be written to without admin rights.</summary>
    public static bool CanWriteAppFolder()
    {
        try
        {
            string probe = Path.Combine(AppContext.BaseDirectory, ".update-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Downloads and unpacks the update into a new temp folder and returns that folder.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo update)
    {
        string stage = Path.Combine(Path.GetTempPath(), StagePrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            string zip = Path.Combine(stage, "update.zip");
            using (var http = CreateClient(TimeSpan.FromMinutes(10)))
            using (var response = await http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxDownloadBytes)
                    throw new InvalidDataException("The download is unexpectedly large.");
                await using var file = File.Create(zip);
                await response.Content.CopyToAsync(file);
            }

            if (new FileInfo(zip).Length > MaxDownloadBytes)
                throw new InvalidDataException("The download is unexpectedly large.");
            if (update.Sha256 is { } expected)
            {
                await using var file = File.OpenRead(zip);
                string actual = Convert.ToHexString(await SHA256.HashDataAsync(file));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download doesn't match the checksum GitHub lists for it.");
            }

            ZipFile.ExtractToDirectory(zip, Path.Combine(stage, "app"));
            File.Delete(zip);
            if (FindExe(stage) is null)
                throw new InvalidDataException("The download doesn't contain " + ExeName + ".");
            return stage;
        }
        catch
        {
            TryDeleteDirectory(stage);
            throw;
        }
    }

    /// <summary>Starts the downloaded version in apply mode. The caller must exit right after.</summary>
    public static void StartApply(string stage)
    {
        var info = new ProcessStartInfo(FindExe(stage)!) { UseShellExecute = false };
        info.ArgumentList.Add(ApplyArg);
        info.ArgumentList.Add(AppContext.BaseDirectory);
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add(stage);
        Process.Start(info)?.Dispose();
    }

    /// <summary>
    /// Runs in the downloaded copy: waits for the old version to exit, copies this copy's
    /// folder over the app folder and starts the app. If copying fails the app folder is
    /// put back as it was, the old version is started again and the error is rethrown.
    /// </summary>
    public static void Apply(string appDir, int oldProcessId, string stage)
    {
        try
        {
            using var old = Process.GetProcessById(oldProcessId);
            if (!old.WaitForExit(20000))
                throw new IOException("The running version didn't close.");
        }
        catch (ArgumentException) { /* already gone */ }

        try
        {
            CopyOver(AppContext.BaseDirectory, appDir);
        }
        catch
        {
            StartApp(appDir, null);
            throw;
        }
        StartApp(appDir, stage);
    }

    private static void StartApp(string appDir, string? updatedFrom)
    {
        var info = new ProcessStartInfo(Path.Combine(appDir, ExeName)) { UseShellExecute = false, WorkingDirectory = appDir };
        if (updatedFrom is not null)
        {
            info.ArgumentList.Add(UpdatedArg);
            info.ArgumentList.Add(updatedFrom);
        }
        Process.Start(info)?.Dispose();
    }

    /// <summary>
    /// Copies every file under <paramref name="sourceDir"/> into <paramref name="destDir"/>.
    /// Files being replaced are kept as ".old" until everything has been copied, so a
    /// failure part-way restores the folder exactly.
    /// </summary>
    public static void CopyOver(string sourceDir, string destDir)
    {
        var done = new List<(string Dest, string? Backup)>();
        try
        {
            foreach (string source in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string dest = Path.Combine(destDir, Path.GetRelativePath(sourceDir, source));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

                string? backup = null;
                if (File.Exists(dest))
                {
                    backup = dest + ".old";
                    string b = backup;
                    Retry(() => File.Move(dest, b, overwrite: true));
                }
                done.Add((dest, backup));
                Retry(() => File.Copy(source, dest, overwrite: true));
            }
        }
        catch
        {
            for (int i = done.Count - 1; i >= 0; i--)
            {
                try
                {
                    File.Delete(done[i].Dest);
                    if (done[i].Backup is { } backup) File.Move(backup, done[i].Dest);
                }
                catch { /* keep restoring the rest */ }
            }
            throw;
        }

        foreach (var (_, backup) in done)
        {
            if (backup is null) continue;
            try { File.Delete(backup); } catch { /* harmless leftover */ }
        }
    }

    /// <summary>A file can stay locked for a moment after its process exits (antivirus, indexing).</summary>
    private static void Retry(Action action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
    }

    /// <summary>Removes a download folder once the update is in place. Ignores anything that isn't one of ours.</summary>
    public static void CleanUp(string stage)
    {
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stage));
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!string.Equals(Path.GetDirectoryName(full), temp, StringComparison.OrdinalIgnoreCase)) return;
            if (!Path.GetFileName(full).StartsWith(StagePrefix, StringComparison.Ordinal)) return;

            // The copy that applied the update is still closing; give it a moment.
            for (int attempt = 0; attempt < 10 && !TryDeleteDirectory(full); attempt++)
                Thread.Sleep(500);
        }
        catch { /* a leftover temp folder is harmless */ }
    }

    private static bool TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindExe(string stage) =>
        Directory.EnumerateFiles(Path.Combine(stage, "app"), ExeName, SearchOption.AllDirectories).FirstOrDefault();
}
