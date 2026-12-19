using System.Diagnostics;
using Windows.Foundation;
using Windows.Media.Control;
using WinSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using WinManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace NowPlaying10;

internal sealed record MediaInfo(
    bool HasSession,
    string AppName,
    string Title,
    string Artist,
    Image? Art,
    bool IsPlaying,
    bool CanPrevious,
    bool CanNext,
    bool CanPlayPause)
{
    public static readonly MediaInfo Empty = new(false, "", "", "", null, false, false, false, false);
}

/// <summary>
/// Wraps Windows' Global System Media Transport Controls: the same API the
/// Windows 10 flyout used. Event driven, no polling. All events are raised on the UI thread.
/// </summary>
internal sealed class MediaController
{
    private readonly SynchronizationContext _ui;
    private readonly Dictionary<string, string> _appNames = new();
    private WinManager? _manager;
    private WinSession? _session;
    private int _version;

    public MediaInfo Info { get; private set; } = MediaInfo.Empty;
    public bool HasSession => _session is not null;

    public event EventHandler? Changed;
    public event EventHandler? TrackChanged;

    public MediaController(SynchronizationContext ui) => _ui = ui;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await WinManager.RequestAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"GSMTC unavailable: {ex}");
            return;
        }
        _manager.CurrentSessionChanged += (_, _) => Post(AttachCurrent);
        _manager.SessionsChanged += (_, _) => Post(AttachCurrent);
        AttachCurrent();
    }

    public void PlayPause() => Fire(s => s.TryTogglePlayPauseAsync());
    public void Next() => Fire(s => s.TrySkipNextAsync());
    public void Previous() => Fire(s => s.TrySkipPreviousAsync());
    public void Stop() => Fire(s => s.TryStopAsync());

    private void Fire(Func<WinSession, IAsyncOperation<bool>> command)
    {
        var s = _session;
        if (s is null) return;
        _ = Run();
        async Task Run()
        {
            try { await command(s); } catch { /* app went away */ }
        }
    }

    private void Post(Action a) => _ui.Post(_ => a(), null);

    private void AttachCurrent()
    {
        WinSession? next = null;
        try { next = _manager?.GetCurrentSession(); } catch { }

        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
        }
        _session = next;
        if (_session is not null)
        {
            _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
        }
        _ = RefreshAsync(includeProperties: true);
    }

    private void OnMediaPropertiesChanged(WinSession sender, MediaPropertiesChangedEventArgs args) =>
        Post(() => _ = RefreshAsync(includeProperties: true));

    private void OnPlaybackInfoChanged(WinSession sender, PlaybackInfoChangedEventArgs args) =>
        Post(() => _ = RefreshAsync(includeProperties: false));

    private async Task RefreshAsync(bool includeProperties)
    {
        int version = ++_version;
        var session = _session;
        var old = Info;

        if (session is null)
        {
            SetInfo(MediaInfo.Empty, old);
            return;
        }

        try
        {
            var playback = session.GetPlaybackInfo();
            var controls = playback?.Controls;
            bool playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            string title = old.Title, artist = old.Artist;
            Image? art = old.Art;
            string app = ResolveAppName(session.SourceAppUserModelId);

            if (includeProperties || !old.HasSession)
            {
                var props = await session.TryGetMediaPropertiesAsync();
                if (version != _version) return;
                title = props?.Title ?? "";
                artist = props?.Artist ?? "";
                if (string.IsNullOrEmpty(artist)) artist = props?.AlbumArtist ?? "";

                art = null;
                if (props?.Thumbnail is { } thumb)
                {
                    art = await LoadImageAsync(thumb);
                    if (version != _version) { art?.Dispose(); return; }
                }
            }

            var info = new MediaInfo(
                HasSession: true,
                AppName: app,
                Title: title,
                Artist: artist,
                Art: art,
                IsPlaying: playing,
                CanPrevious: controls?.IsPreviousEnabled ?? true,
                CanNext: controls?.IsNextEnabled ?? true,
                CanPlayPause: (controls?.IsPlayPauseToggleEnabled ?? true) || (controls?.IsPlayEnabled ?? false) || (controls?.IsPauseEnabled ?? false));

            SetInfo(info, old);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Media refresh failed: {ex.Message}");
        }
    }

    private void SetInfo(MediaInfo info, MediaInfo old)
    {
        if (!ReferenceEquals(old.Art, info.Art))
            old.Art?.Dispose();

        Info = info;
        Changed?.Invoke(this, EventArgs.Empty);

        bool newTrack = info.HasSession && !string.IsNullOrEmpty(info.Title) &&
                        (info.Title != old.Title || info.Artist != old.Artist);
        if (newTrack)
            TrackChanged?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<Image?> LoadImageAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var winStream = await reference.OpenReadAsync();
            using var stream = winStream.AsStreamForRead();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;
            using var decoded = Image.FromStream(ms);
            return new Bitmap(decoded); // detach from the stream
        }
        catch
        {
            return null;
        }
    }

    private string ResolveAppName(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return "";
        if (_appNames.TryGetValue(aumid, out var cached)) return cached;

        string name = "";
        try
        {
            // Packaged (Store) apps.
            name = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(aumid)?.DisplayInfo?.DisplayName ?? "";
        }
        catch { }

        if (string.IsNullOrWhiteSpace(name))
        {
            // Win32 apps report their exe name, e.g. "Spotify.exe" or "chrome.exe".
            string exe = aumid;
            int bang = exe.LastIndexOf('!');
            if (bang >= 0) exe = exe[(bang + 1)..];
            if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = exe[..^4];

            try
            {
                foreach (var p in Process.GetProcessesByName(exe))
                {
                    using (p)
                    {
                        var desc = p.MainModule?.FileVersionInfo.FileDescription;
                        if (!string.IsNullOrWhiteSpace(desc)) { name = desc!; break; }
                    }
                }
            }
            catch { /* access denied etc. */ }

            if (string.IsNullOrWhiteSpace(name))
                name = exe.Length > 0 ? char.ToUpperInvariant(exe[0]) + exe[1..] : aumid;
        }

        _appNames[aumid] = name;
        return name;
    }
}
