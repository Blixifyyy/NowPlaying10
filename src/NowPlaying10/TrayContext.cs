using System.Diagnostics;
using System.Drawing.Text;
using Microsoft.Win32;

namespace NowPlaying10;

/// <summary>Owns the tray icon, the media-key hotkeys, the media controller and the flyout.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly Settings _settings = Settings.Load();
    private readonly MediaController _media;
    private readonly FlyoutForm _flyout;
    private readonly NotifyIcon _tray;
    private readonly HotKeys _keys;
    private Icon? _icon;

    public TrayContext(bool justUpdated = false)
    {
        _media = new MediaController(SynchronizationContext.Current!);
        _flyout = new FlyoutForm(_media, _settings);
        _ = _flyout.Handle; // create the window up front so the first show is instant

        _media.TrackStarted += (_, _) =>
        {
            // With Spotify in front, the new song is already on screen.
            if (_settings.ShowOnNewTrack && !IsSpotifyInFront()) _flyout.ShowFlyout(volume: false);
        };

        _icon = CreateTrayIcon();
        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = "NowPlaying10",
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _flyout.ShowFlyout();
        };

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _keys = new HotKeys(OnKey);
        _media.Changed += (_, _) => UpdateKeys();
        UpdateKeys();

        _ = _media.InitializeAsync();

        _tray.BalloonTipClicked += (_, _) =>
        {
            if (_balloonOffersUpdate) _ = InstallUpdateAsync();
        };
        _updateTimer.Tick += (_, _) => _ = CheckForUpdatesAsync(manual: false);
        _updateTimer.Start();
        if (justUpdated)
            Notify($"Updated to version {Updater.Display(Updater.Current)}.", ToolTipIcon.Info);
        else
            _ = CheckForUpdatesAsync(manual: false, delayMs: 15000);
    }

    /// <summary>Redraws the tray icon when Windows switches between light and dark.</summary>
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        var old = _icon;
        _icon = CreateTrayIcon();
        _tray.Icon = _icon;
        old?.Dispose();
    }

    // ---- updates -----------------------------------------------------------

    // One automatic check a day while running, plus one shortly after starting.
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 24 * 60 * 60 * 1000 };
    private ToolStripMenuItem? _updateItem;
    private UpdateInfo? _update;
    private Version? _announced;
    private bool _updateBusy;
    private bool _balloonOffersUpdate;

    private void Notify(string text, ToolTipIcon icon, bool offersUpdate = false)
    {
        _balloonOffersUpdate = offersUpdate;
        _tray.ShowBalloonTip(5000, "NowPlaying10", text, icon);
    }

    private void RefreshUpdateItem()
    {
        if (_updateItem is null) return;
        _updateItem.Enabled = !_updateBusy;
        _updateItem.Text = _updateBusy ? "Working…"
            : _update is { } u ? $"Install version {Updater.Display(u.Version)}"
            : "Check for updates";
    }

    private void OnUpdateItemClick()
    {
        if (_update is null) _ = CheckForUpdatesAsync(manual: true);
        else _ = InstallUpdateAsync();
    }

    /// <summary>Automatic checks stay silent unless they find something new; manual ones always answer.</summary>
    private async Task CheckForUpdatesAsync(bool manual, int delayMs = 0)
    {
        if (delayMs > 0) await Task.Delay(delayMs);
        if (_updateBusy || (!manual && !_settings.CheckForUpdates)) return;

        _updateBusy = true;
        RefreshUpdateItem();
        try
        {
            _update = await Updater.CheckAsync();
            if (_update is { } u)
            {
                if (manual || _announced != u.Version)
                    Notify($"Version {Updater.Display(u.Version)} is available. Click here, or use the tray menu, to install it.",
                        ToolTipIcon.Info, offersUpdate: true);
                _announced = u.Version;
            }
            else if (manual)
            {
                Notify($"You have the latest version ({Updater.Display(Updater.Current)}).", ToolTipIcon.Info);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Update check failed: {ex.Message}");
            if (manual) Notify("Couldn't check for updates. Check your internet connection and try again.", ToolTipIcon.Warning);
        }
        finally
        {
            _updateBusy = false;
            RefreshUpdateItem();
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (_updateBusy || _update is not { } update) return;

        if (!Updater.CanWriteAppFolder())
        {
            // Installed somewhere that needs admin rights: hand over to the browser instead.
            Notify("NowPlaying10 can't write to its own folder, so the download page has been opened instead.", ToolTipIcon.Warning);
            try { Process.Start(new ProcessStartInfo(Updater.ReleasesPage) { UseShellExecute = true })?.Dispose(); } catch { }
            return;
        }

        _updateBusy = true;
        RefreshUpdateItem();
        try
        {
            string stage = await Updater.DownloadAsync(update);
            Updater.StartApply(stage);
            ExitThread(); // the downloaded copy takes over once this process is gone
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Update failed: {ex}");
            Notify($"The update couldn't be downloaded. {ex.Message}", ToolTipIcon.Warning);
            _updateBusy = false;
            RefreshUpdateItem();
        }
    }

    /// <summary>True if the window the user is working in belongs to the Spotify app.</summary>
    private static bool IsSpotifyInFront()
    {
        try
        {
            IntPtr window = Native.GetForegroundWindow();
            if (window == IntPtr.Zero) return false;
            Native.GetWindowThreadProcessId(window, out uint pid);
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.Equals("Spotify", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false; // the window went away in the meantime
        }
    }

    private static readonly int[] VolumeKeys = { Native.VK_VOLUME_UP, Native.VK_VOLUME_DOWN, Native.VK_VOLUME_MUTE };
    private static readonly int[] MediaKeys =
        { Native.VK_MEDIA_PLAY_PAUSE, Native.VK_MEDIA_NEXT_TRACK, Native.VK_MEDIA_PREV_TRACK, Native.VK_MEDIA_STOP };
    private bool _warnedKeysTaken;

    /// <summary>
    /// Claim the keys we handle. Media keys are only claimed while something is playing,
    /// so with no media session they keep working in apps that listen for them directly.
    /// </summary>
    private void UpdateKeys()
    {
        bool allClaimed = true;
        foreach (int vk in VolumeKeys)
            allClaimed &= _keys.Set(vk, _settings.HandleVolumeKeys);
        foreach (int vk in MediaKeys)
            allClaimed &= _keys.Set(vk, _settings.HandleMediaKeys && _media.HasSession);

        if (!allClaimed && !_warnedKeysTaken)
        {
            _warnedKeysTaken = true;
            Notify("Another app is already using some volume or media keys, so Windows handles those keys instead.", ToolTipIcon.Warning);
        }
    }

    private void OnKey(int vk)
    {
        switch (vk)
        {
            case Native.VK_VOLUME_MUTE: SystemVolume.ToggleMute(); break;
            case Native.VK_VOLUME_UP: SystemVolume.Step(_settings.VolumeStep); break;
            case Native.VK_VOLUME_DOWN: SystemVolume.Step(-_settings.VolumeStep); break;
            case Native.VK_MEDIA_PLAY_PAUSE: _media.PlayPause(); break;
            case Native.VK_MEDIA_NEXT_TRACK: _media.Next(); break;
            case Native.VK_MEDIA_PREV_TRACK: _media.Previous(); break;
            case Native.VK_MEDIA_STOP: _media.Stop(); break;
            default: return;
        }
        // Media keys show just Now Playing; the volume slider comes with the volume keys.
        _flyout.ShowFlyout(volume: Array.IndexOf(VolumeKeys, vk) >= 0);
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Show flyout", null, (_, _) => _flyout.ShowFlyout());
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(Toggle("Handle volume keys", () => _settings.HandleVolumeKeys, v => _settings.HandleVolumeKeys = v));
        menu.Items.Add(Toggle("Handle media keys", () => _settings.HandleMediaKeys, v => _settings.HandleMediaKeys = v));
        menu.Items.Add(Toggle("Show when a new song plays", () => _settings.ShowOnNewTrack, v => _settings.ShowOnNewTrack = v));

        var position = new ToolStripMenuItem("Position");
        foreach (var (label, value) in new[]
                 {
                     ("Top left (Windows 10)", FlyoutPosition.TopLeft),
                     ("Top center", FlyoutPosition.TopCenter),
                     ("Top right", FlyoutPosition.TopRight),
                     ("Bottom center", FlyoutPosition.BottomCenter),
                 })
        {
            position.DropDownItems.Add(Choice(label, () => _settings.Position == value, () => _settings.Position = value));
        }
        menu.Items.Add(position);

        var hide = new ToolStripMenuItem("Hide after");
        foreach (int ms in new[] { 2000, 3000, 5000, 8000 })
            hide.DropDownItems.Add(Choice($"{ms / 1000} seconds", () => _settings.HideAfterMs == ms, () => _settings.HideAfterMs = ms));
        menu.Items.Add(hide);

        var step = new ToolStripMenuItem("Volume step");
        foreach (int s in new[] { 1, 2, 5, 10 })
            step.DropDownItems.Add(Choice($"{s}%", () => _settings.VolumeStep == s, () => _settings.VolumeStep = s));
        menu.Items.Add(step);

        var startup = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
        startup.Click += (_, _) =>
        {
            try { Startup.IsEnabled = startup.Checked; }
            catch { startup.Checked = Startup.IsEnabled; }
        };
        menu.Items.Add(startup);

        menu.Items.Add(new ToolStripSeparator());
        _updateItem = new ToolStripMenuItem("Check for updates");
        _updateItem.Click += (_, _) => OnUpdateItemClick();
        menu.Items.Add(_updateItem);
        menu.Items.Add(Toggle("Check for updates automatically", () => _settings.CheckForUpdates, v => _settings.CheckForUpdates = v));

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        menu.Opening += (_, _) =>
        {
            startup.Checked = Startup.IsEnabled;
            RefreshChecks(menu.Items);
        };
        return menu;
    }

    private ToolStripMenuItem Toggle(string text, Func<bool> get, Action<bool> set)
    {
        var item = new ToolStripMenuItem(text) { Checked = get(), Tag = get };
        item.Click += (_, _) =>
        {
            set(!get());
            item.Checked = get();
            _settings.Save();
            UpdateKeys();
        };
        return item;
    }

    private ToolStripMenuItem Choice(string text, Func<bool> isSelected, Action select)
    {
        var item = new ToolStripMenuItem(text) { Checked = isSelected(), Tag = isSelected };
        item.Click += (_, _) =>
        {
            select();
            _settings.Save();
            if (_flyout.Visible) _flyout.ShowFlyout();
        };
        return item;
    }

    private static void RefreshChecks(ToolStripItemCollection items)
    {
        foreach (ToolStripItem i in items)
        {
            if (i is not ToolStripMenuItem mi) continue;
            if (mi.Tag is Func<bool> get) mi.Checked = get();
            if (mi.HasDropDownItems) RefreshChecks(mi.DropDownItems);
        }
    }

    /// <summary>Draws the tray icon from the system icon font, so no image assets ship with the app.</summary>
    private static Icon CreateTrayIcon()
    {
        var size = SystemInformation.SmallIconSize;
        bool lightTaskbar = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0) is int v && v != 0;

        using var bmp = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("Segoe MDL2 Assets", size.Height * 0.8f, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(lightTaskbar ? Color.Black : Color.White))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("\uE8D6", font, brush, new RectangleF(0, 0, size.Width, size.Height), fmt);
        }
        IntPtr h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        Native.DestroyIcon(h);
        return icon;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _keys.Dispose();
            _updateTimer.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _icon?.Dispose();
            _flyout.Dispose();
        }
        base.Dispose(disposing);
    }
}
