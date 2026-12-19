using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace NowPlaying10;

/// <summary>
/// The Windows 10 style volume + Now Playing flyout. Entirely owner-drawn (one
/// window, no child controls), never takes focus, and costs nothing while hidden.
/// </summary>
internal sealed class FlyoutForm : Form
{
    // Logical (96 DPI) layout, modelled on the Windows 10 flyout.
    private const int PanelHeight = 132;
    private const int VolumeWidth = 48;
    private const int MediaWidth = 324;
    private const int Pad = 14;
    private const int ArtSize = 84;
    private const int ButtonW = 44, ButtonH = 36;
    private const int ScreenMargin = 48;

    // Windows 10 dark flyout palette.
    private static readonly Color Background = Color.FromArgb(31, 31, 31);
    private static readonly Color Border = Color.FromArgb(70, 70, 70);
    private static readonly Color Separator = Color.FromArgb(52, 52, 52);
    private static readonly Color Primary = Color.White;
    private static readonly Color Secondary = Color.FromArgb(200, 200, 200);
    private static readonly Color Tertiary = Color.FromArgb(150, 150, 150);
    private static readonly Color Disabled = Color.FromArgb(90, 90, 90);
    private static readonly Color Hover = Color.FromArgb(56, 56, 56);
    private static readonly Color Pressed = Color.FromArgb(72, 72, 72);
    private static readonly Color Track = Color.FromArgb(120, 120, 120);

    private const string GlyphMute = "\uE74F", GlyphVol0 = "\uE992", GlyphVol1 = "\uE993",
        GlyphVol2 = "\uE994", GlyphVol3 = "\uE995", GlyphPrev = "\uE892", GlyphNext = "\uE893",
        GlyphPlay = "\uE768", GlyphPause = "\uE769", GlyphMusic = "\uE8D6";

    private enum Hit { None, VolumeTrack, Mute, Previous, PlayPause, Next }

    private readonly MediaController _media;
    private readonly Settings _settings;
    private readonly System.Windows.Forms.Timer _hideTimer = new();
    private readonly System.Windows.Forms.Timer _fadeTimer = new() { Interval = 15 };

    private float _scale = 1f;
    private Font? _titleFont, _textFont, _smallFont, _iconFont, _iconFontSmall;
    private Color _accent = Color.FromArgb(0, 120, 215);

    private float _volume;
    private bool _muted;
    private bool _dragging;
    private Hit _hover = Hit.None, _pressed = Hit.None;

    private Rectangle _mute, _track, _volText, _art, _app, _title, _artist, _prev, _play, _next;
    private int _trackTop, _trackBottom;

    public FlyoutForm(MediaController media, Settings settings)
    {
        _media = media;
        _settings = settings;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        TopMost = true;
        BackColor = Background;
        Text = "NowPlaying10";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        _hideTimer.Tick += (_, _) => OnHideTimer();
        _fadeTimer.Tick += (_, _) => OnFadeStep();
        _media.Changed += (_, _) =>
        {
            if (!Visible) return;
            UpdateLayoutAndSize();
            Invalidate();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_MOUSEACTIVATE)
        {
            m.Result = Native.MA_NOACTIVATE; // clicking the flyout never steals focus
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int square = Native.DWMWCP_DONOTROUND; // Windows 10 corners
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref square, sizeof(int));
        int dark = 1;
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    /// <summary>Show (or keep showing) the flyout and restart the auto-hide countdown.</summary>
    public void ShowFlyout()
    {
        RefreshVolume();
        _accent = ReadAccent();
        UpdateLayoutAndSize();
        PlaceOnScreen();

        _fadeTimer.Stop();
        Opacity = 1;
        if (!Visible)
            Show();
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        Invalidate();
        RestartHideTimer();
    }

    public void RefreshVolume()
    {
        if (SystemVolume.TryGet(out float level, out bool muted))
        {
            _volume = level;
            _muted = muted;
        }
        if (Visible) Invalidate();
    }

    // ---- show / hide -------------------------------------------------------

    private void RestartHideTimer()
    {
        _hideTimer.Stop();
        _hideTimer.Interval = Math.Max(500, _settings.HideAfterMs);
        _hideTimer.Start();
    }

    private void OnHideTimer()
    {
        if (_dragging || Bounds.Contains(Cursor.Position))
            return; // keep it open while the user is interacting; timer keeps ticking
        _hideTimer.Stop();
        _fadeTimer.Start();
    }

    private void OnFadeStep()
    {
        double next = Opacity - 0.1;
        if (next > 0.05)
        {
            Opacity = next;
            return;
        }
        _fadeTimer.Stop();
        Hide();
        Opacity = 1;
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        Native.EmptyWorkingSet(self.Handle); // hand memory back while idle
    }

    private void CancelFade()
    {
        if (!_fadeTimer.Enabled) return;
        _fadeTimer.Stop();
        Opacity = 1;
        RestartHideTimer();
    }

    // ---- layout ------------------------------------------------------------

    private int S(float v) => (int)Math.Round(v * _scale);

    private void UpdateLayoutAndSize()
    {
        float scale = DeviceDpi / 96f;
        if (Math.Abs(scale - _scale) > 0.001f || _titleFont is null)
        {
            _scale = scale;
            CreateFonts();
        }

        bool media = _media.Info.HasSession;
        int h = S(PanelHeight);
        int vw = S(VolumeWidth);

        // Volume column.
        _mute = new Rectangle(0, S(6), vw, S(36));
        _volText = new Rectangle(0, h - S(30), vw, S(22));
        _trackTop = S(52);
        _trackBottom = h - S(38);
        _track = new Rectangle(vw / 2 - S(14), _trackTop - S(6), S(28), _trackBottom - _trackTop + S(12));

        int width = vw;
        if (media)
        {
            int x0 = vw + 1;
            int mw = S(MediaWidth);
            _art = new Rectangle(x0 + mw - S(Pad) - S(ArtSize), S(Pad), S(ArtSize), S(ArtSize));
            int left = x0 + S(Pad);
            int textW = _art.Left - S(12) - left;
            _app = new Rectangle(left, S(Pad - 2), textW, S(18));
            _title = new Rectangle(left, S(Pad + 20), textW, S(26));
            _artist = new Rectangle(left, S(Pad + 46), textW, S(20));

            int by = h - S(Pad) - S(ButtonH) + S(6);
            int bx = left - S(10);
            _prev = new Rectangle(bx, by, S(ButtonW), S(ButtonH));
            _play = new Rectangle(_prev.Right + S(4), by, S(ButtonW), S(ButtonH));
            _next = new Rectangle(_play.Right + S(4), by, S(ButtonW), S(ButtonH));
            width = x0 + mw;
        }
        else
        {
            _art = _app = _title = _artist = _prev = _play = _next = Rectangle.Empty;
        }

        if (Width != width || Height != h)
            Size = new Size(width, h);
    }

    private void PlaceOnScreen()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        int m = S(ScreenMargin);
        var p = _settings.Position switch
        {
            FlyoutPosition.TopCenter => new Point(area.Left + (area.Width - Width) / 2, area.Top + m),
            FlyoutPosition.TopRight => new Point(area.Right - Width - m, area.Top + m),
            FlyoutPosition.BottomCenter => new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - m),
            _ => new Point(area.Left + m, area.Top + m),
        };
        Location = p;
    }

    private void CreateFonts()
    {
        _titleFont?.Dispose(); _textFont?.Dispose(); _smallFont?.Dispose();
        _iconFont?.Dispose(); _iconFontSmall?.Dispose();
        _titleFont = new Font("Segoe UI Semibold", S(17), GraphicsUnit.Pixel);
        _textFont = new Font("Segoe UI", S(14), GraphicsUnit.Pixel);
        _smallFont = new Font("Segoe UI", S(12), GraphicsUnit.Pixel);
        _iconFont = new Font("Segoe MDL2 Assets", S(16), GraphicsUnit.Pixel);
        _iconFontSmall = new Font("Segoe MDL2 Assets", S(14), GraphicsUnit.Pixel);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateLayoutAndSize();
        if (Visible) PlaceOnScreen();
    }

    // ---- painting ----------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Background);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        PaintVolume(g);

        var info = _media.Info;
        if (info.HasSession)
        {
            using (var sep = new Pen(Separator))
                g.DrawLine(sep, S(VolumeWidth), 0, S(VolumeWidth), Height);
            PaintMedia(g, info);
        }

        using var border = new Pen(Border);
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }

    private void PaintVolume(Graphics g)
    {
        string glyph = _muted ? GlyphMute
            : _volume <= 0.001f ? GlyphVol0
            : _volume < 0.34f ? GlyphVol1
            : _volume < 0.67f ? GlyphVol2
            : GlyphVol3;
        PaintButtonBackground(g, Rectangle.Inflate(_mute, -S(6), -S(2)), Hit.Mute);
        DrawText(g, glyph, _iconFont!, _mute, Primary);

        int cx = S(VolumeWidth) / 2;
        int fillTop = _trackBottom - (int)Math.Round((_trackBottom - _trackTop) * _volume);
        int lineW = Math.Max(2, S(2));
        bool hot = _hover == Hit.VolumeTrack || _dragging;

        using (var bg = new SolidBrush(Track))
            g.FillRectangle(bg, cx - lineW / 2, _trackTop, lineW, fillTop - _trackTop);
        using (var fill = new SolidBrush(_muted ? Tertiary : _accent))
            g.FillRectangle(fill, cx - lineW / 2, fillTop, lineW, _trackBottom - fillTop);

        // Thumb: a small pill, like the Windows 10 slider.
        var thumb = new Rectangle(cx - S(4), fillTop - S(11), S(8), S(22));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundedRect(thumb, S(4)))
        using (var tb = new SolidBrush(hot ? Lighten(_accent, 0.25f) : (_muted ? Tertiary : _accent)))
            g.FillPath(tb, path);
        g.SmoothingMode = SmoothingMode.None;

        DrawText(g, ((int)Math.Round(_volume * 100)).ToString(), _textFont!, _volText, Primary);
    }

    private void PaintMedia(Graphics g, MediaInfo info)
    {
        // Album art (or a placeholder note).
        if (info.Art is { } art)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(art, _art, CenterSquare(art.Size), GraphicsUnit.Pixel);
            g.InterpolationMode = InterpolationMode.Default;
            g.PixelOffsetMode = PixelOffsetMode.Default;
        }
        else
        {
            using var ph = new SolidBrush(Color.FromArgb(48, 48, 48));
            g.FillRectangle(ph, _art);
            using var big = new Font("Segoe MDL2 Assets", S(30), GraphicsUnit.Pixel);
            DrawText(g, GlyphMusic, big, _art, Tertiary);
        }

        DrawText(g, info.AppName, _smallFont!, _app, Tertiary, left: true);
        DrawText(g, string.IsNullOrEmpty(info.Title) ? "Unknown title" : info.Title, _titleFont!, _title, Primary, left: true);
        DrawText(g, info.Artist, _textFont!, _artist, Secondary, left: true);

        PaintButton(g, _prev, Hit.Previous, GlyphPrev, info.CanPrevious);
        PaintButton(g, _play, Hit.PlayPause, info.IsPlaying ? GlyphPause : GlyphPlay, info.CanPlayPause);
        PaintButton(g, _next, Hit.Next, GlyphNext, info.CanNext);
    }

    private void PaintButton(Graphics g, Rectangle r, Hit hit, string glyph, bool enabled)
    {
        if (enabled) PaintButtonBackground(g, r, hit);
        DrawText(g, glyph, _iconFontSmall!, r, enabled ? Primary : Disabled);
    }

    private void PaintButtonBackground(Graphics g, Rectangle r, Hit hit)
    {
        if (_hover != hit) return;
        using var b = new SolidBrush(_pressed == hit ? Pressed : Hover);
        g.FillRectangle(b, r);
    }

    private static void DrawText(Graphics g, string text, Font font, Rectangle r, Color color, bool left = false)
    {
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding |
                    (left ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, text, font, r, color, Background, flags);
    }

    private static Rectangle CenterSquare(Size s)
    {
        int side = Math.Min(s.Width, s.Height);
        return new Rectangle((s.Width - side) / 2, (s.Height - side) / 2, side, side);
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = Math.Max(1, radius * 2);
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static Color Lighten(Color c, float amount) => Color.FromArgb(
        c.R + (int)((255 - c.R) * amount), c.G + (int)((255 - c.G) * amount), c.B + (int)((255 - c.B) * amount));

    private static Color ReadAccent()
    {
        try
        {
            if (Native.DwmGetColorizationColor(out uint argb, out _) == 0)
                return Color.FromArgb(255, (int)((argb >> 16) & 0xFF), (int)((argb >> 8) & 0xFF), (int)(argb & 0xFF));
        }
        catch { }
        return Color.FromArgb(0, 120, 215);
    }

    // ---- input -------------------------------------------------------------

    private Hit HitTest(Point p)
    {
        if (_track.Contains(p)) return Hit.VolumeTrack;
        if (_mute.Contains(p)) return Hit.Mute;
        if (_media.Info.HasSession)
        {
            if (_prev.Contains(p) && _media.Info.CanPrevious) return Hit.Previous;
            if (_play.Contains(p) && _media.Info.CanPlayPause) return Hit.PlayPause;
            if (_next.Contains(p) && _media.Info.CanNext) return Hit.Next;
        }
        return Hit.None;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        CancelFade();
        if (_dragging)
        {
            SetVolumeFromY(e.Y);
            return;
        }
        var hit = HitTest(e.Location);
        if (hit != _hover)
        {
            _hover = hit;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover == Hit.None) return;
        _hover = Hit.None;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _pressed = HitTest(e.Location);
        if (_pressed == Hit.VolumeTrack)
        {
            _dragging = true;
            Capture = true;
            SetVolumeFromY(e.Y);
        }
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
        }
        else if (_pressed != Hit.None && _pressed == HitTest(e.Location))
        {
            switch (_pressed)
            {
                case Hit.Mute: SystemVolume.ToggleMute(); RefreshVolume(); break;
                case Hit.Previous: _media.Previous(); break;
                case Hit.PlayPause: _media.PlayPause(); break;
                case Hit.Next: _media.Next(); break;
            }
        }
        _pressed = Hit.None;
        RestartHideTimer();
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        SystemVolume.Step(e.Delta > 0 ? _settings.VolumeStep : -_settings.VolumeStep);
        RefreshVolume();
        RestartHideTimer();
    }

    private void SetVolumeFromY(int y)
    {
        float level = (_trackBottom - y) / (float)Math.Max(1, _trackBottom - _trackTop);
        SystemVolume.Set(Math.Clamp(level, 0f, 1f));
        RefreshVolume();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hideTimer.Dispose();
            _fadeTimer.Dispose();
            _titleFont?.Dispose(); _textFont?.Dispose(); _smallFont?.Dispose();
            _iconFont?.Dispose(); _iconFontSmall?.Dispose();
        }
        base.Dispose(disposing);
    }
}
