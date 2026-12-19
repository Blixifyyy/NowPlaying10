using System.Drawing.Text;
using Microsoft.Win32;

namespace NowPlaying10;

/// <summary>Owns the tray icon, the keyboard hook, the media controller and the flyout.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly Settings _settings = Settings.Load();
    private readonly MediaController _media;
    private readonly FlyoutForm _flyout;
    private readonly NotifyIcon _tray;
    private readonly KeyboardHook? _hook;
    private Icon? _icon;

    public TrayContext()
    {
        _media = new MediaController(SynchronizationContext.Current!);
        _flyout = new FlyoutForm(_media, _settings);
        _ = _flyout.Handle; // create the window up front so the first show is instant

        _media.TrackChanged += (_, _) =>
        {
            if (_settings.ShowOnTrackChange) _flyout.ShowFlyout();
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

        try
        {
            _hook = new KeyboardHook(OnKey);
        }
        catch (Exception ex)
        {
            _tray.ShowBalloonTip(5000, "NowPlaying10", $"Couldn't hook media keys: {ex.Message}", ToolTipIcon.Error);
        }

        _ = _media.InitializeAsync();
    }

    /// <summary>Called from the low-level hook. Must be quick. Return true to swallow the key.</summary>
    private bool OnKey(int vk, bool down)
    {
        switch (vk)
        {
            case Native.VK_VOLUME_UP or Native.VK_VOLUME_DOWN or Native.VK_VOLUME_MUTE:
                if (!_settings.HandleVolumeKeys) return false;
                if (vk == Native.VK_VOLUME_MUTE) SystemVolume.ToggleMute();
                else SystemVolume.Step(vk == Native.VK_VOLUME_UP ? _settings.VolumeStep : -_settings.VolumeStep);
                ShowSoon();
                return true;

            case Native.VK_MEDIA_PLAY_PAUSE or Native.VK_MEDIA_NEXT_TRACK or Native.VK_MEDIA_PREV_TRACK or Native.VK_MEDIA_STOP:
                // With no media session, let Windows handle the key (some apps listen for it directly).
                if (!_settings.HandleMediaKeys || !_media.HasSession) return false;
                switch (vk)
                {
                    case Native.VK_MEDIA_PLAY_PAUSE: _media.PlayPause(); break;
                    case Native.VK_MEDIA_NEXT_TRACK: _media.Next(); break;
                    case Native.VK_MEDIA_PREV_TRACK: _media.Previous(); break;
                    case Native.VK_MEDIA_STOP: _media.Stop(); break;
                }
                ShowSoon();
                return true;
        }
        return false;
    }

    // Return from the hook first, paint afterwards: Windows unhooks callbacks that take too long.
    private void ShowSoon() => _flyout.BeginInvoke(_flyout.ShowFlyout);

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Show flyout", null, (_, _) => _flyout.ShowFlyout());
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(Toggle("Handle volume keys", () => _settings.HandleVolumeKeys, v => _settings.HandleVolumeKeys = v));
        menu.Items.Add(Toggle("Handle media keys", () => _settings.HandleMediaKeys, v => _settings.HandleMediaKeys = v));
        menu.Items.Add(Toggle("Show when the track changes", () => _settings.ShowOnTrackChange, v => _settings.ShowOnTrackChange = v));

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
            _hook?.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _icon?.Dispose();
            _flyout.Dispose();
        }
        base.Dispose(disposing);
    }
}
