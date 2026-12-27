using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace NowPlaying10;

/// <summary>
/// The volume + Now Playing flyout. Entirely owner-drawn (one
/// window, no child controls), never takes focus, and costs nothing while hidden.
/// </summary>
internal sealed class FlyoutForm : Form
{
    // Logical (96 DPI) layout.
    private const int PanelHeight = 136;
    private const int VolumeWidth = 52;
    private const int MediaWidth = 360;
    private const int Pad = 14;
    private const int ArtSize = PanelHeight - 2 * Pad;
    private const int ButtonW = 40, ButtonH = 36;
    private const int ScreenMargin = 48;

    // Show / hide animation.
    private const int ShowMs = 150, HideMs = 140, SlideDistance = 10;
    // Never quite 1: WinForms drops the layered style at exactly 1, which flickers mid-animation.
    private const double Opaque = 0.999;

    // Dark flyout palette.
    private static readonly Color Background = Color.FromArgb(32, 32, 32);
    private static readonly Color Border = Color.FromArgb(70, 70, 70);
    private static readonly Color Separator = Color.FromArgb(54, 54, 54);
    private static readonly Color Primary = Color.White;
    private static readonly Color Secondary = Color.FromArgb(200, 200, 200);
    private static readonly Color Tertiary = Color.FromArgb(150, 150, 150);
    private static readonly Color Disabled = Color.FromArgb(90, 90, 90);
    private static readonly Color Hover = Color.FromArgb(56, 56, 56);
    private static readonly Color Pressed = Color.FromArgb(72, 72, 72);
    private static readonly Color Track = Color.FromArgb(110, 110, 110);
    private static readonly Color ThumbRing = Color.FromArgb(69, 69, 69);
    private static readonly Color ArtPlaceholder = Color.FromArgb(46, 46, 46);

    private const string GlyphMute = "\uE74F", GlyphVol0 = "\uE992", GlyphVol1 = "\uE993",
        GlyphVol2 = "\uE994", GlyphVol3 = "\uE995", GlyphPrev = "\uE892", GlyphNext = "\uE893",
        GlyphPlay = "\uE768", GlyphPause = "\uE769", GlyphMusic = "\uE8D6";

    // Windows 11's icon font where it exists, the Windows 10 one otherwise (same code points).
    private static readonly string IconFamily = PickIconFamily();

    private enum Hit { None, VolumeTrack, Mute, Previous, PlayPause, Next }
    private enum Anim { None, In, Out }

    private readonly MediaController _media;
    private readonly Settings _settings;
    private readonly System.Windows.Forms.Timer _hideTimer = new();
    private readonly System.Windows.Forms.Timer _animTimer = new() { Interval = 15 };

    private float _scale = 1f;
    private Font? _titleFont, _textFont, _smallFont, _iconFont, _iconFontSmall, _iconFontLarge;
    private Color _accent = Color.FromArgb(0, 120, 215);
    private bool _squareCorners;

    private float _volume;
    private bool _muted;
    private bool _dragging;
    private int _wheel; // scroll distance not yet turned into a volume step
    private Hit _hover = Hit.None, _pressed = Hit.None;

    /// <summary>Whether this showing of the flyout was asked to include the volume slider.</summary>
    private bool _wantVolume = true;

    private Anim _anim = Anim.None;
    private long _animStart;
    private double _animFrom;
    private Point _home;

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
        _animTimer.Tick += (_, _) => OnAnimStep();
        _media.Changed += (_, _) =>
        {
            if (!Visible) return;
            UpdateLayoutAndSize();
            _home = HomeLocation();
            if (_anim == Anim.None) Location = _home;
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
        // Rounded corners and a DWM-drawn border on Windows 11; Windows 10 refuses and stays square.
        int round = Native.DWMWCP_ROUND;
        _squareCorners = Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int)) != 0;
        int border = Border.R | (Border.G << 8) | (Border.B << 16); // COLORREF
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_BORDER_COLOR, ref border, sizeof(int));
        int dark = 1;
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    /// <summary>
    /// Show (or keep showing) the flyout and restart the auto-hide countdown.
    /// With <paramref name="volume"/> false only the Now Playing part is shown, unless the
    /// volume slider is already on screen; if nothing is playing either, nothing is shown.
    /// </summary>
    public void ShowFlyout(bool volume = true)
    {
        if (!volume && !_media.Info.HasSession) return;

        bool shown = Visible && _anim != Anim.Out;
        _wantVolume = volume || (shown && _wantVolume);

        RefreshVolume();
        _accent = ReadAccent();
        UpdateLayoutAndSize();
        _home = HomeLocation();

        if (shown)
        {
            if (_anim == Anim.None) Location = _home;
        }
        else
        {
            // Fade and slide in, picking up from wherever a fade-out had got to.
            _animFrom = Visible ? Opacity : 0;
            _anim = Anim.In;
            _animStart = Environment.TickCount64;
            ApplyShowProgress(_animFrom);
            if (!Visible) Show();
            _animTimer.Start();
        }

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
        _anim = Anim.Out;
        _animStart = Environment.TickCount64;
        _animTimer.Start();
    }

    private void OnAnimStep()
    {
        double t = (Environment.TickCount64 - _animStart) / (double)(_anim == Anim.In ? ShowMs : HideMs);
        t = Math.Clamp(t, 0, 1);

        if (_anim == Anim.In)
        {
            double eased = 1 - Math.Pow(1 - t, 3);
            ApplyShowProgress(_animFrom + (1 - _animFrom) * eased);
            if (t < 1) return;
            _anim = Anim.None;
            _animTimer.Stop();
        }
        else if (_anim == Anim.Out)
        {
            Opacity = Opaque * (1 - t);
            if (t < 1) return;
            _anim = Anim.None;
            _animTimer.Stop();
            Hide();
        }
        else
        {
            _animTimer.Stop();
        }
    }

    /// <summary>0 = invisible and slid off towards the screen edge, 1 = fully shown at its place.</summary>
    private void ApplyShowProgress(double k)
    {
        int offset = (int)Math.Round(S(SlideDistance) * (1 - k));
        if (_settings.Position != FlyoutPosition.BottomCenter) offset = -offset;
        Opacity = Math.Min(Opaque, k);
        Location = new Point(_home.X, _home.Y + offset);
    }

    private void CancelFade()
    {
        if (_anim != Anim.Out) return;
        _anim = Anim.None;
        _animTimer.Stop();
        Opacity = Opaque;
        Location = _home;
        RestartHideTimer();
    }

    // ---- layout ------------------------------------------------------------

    private int S(float v) => (int)Math.Round(v * _scale);

    /// <summary>The volume slider is left out only when asked and there is media to show instead.</summary>
    private bool VolumeShown => _wantVolume || !_media.Info.HasSession;

    private void UpdateLayoutAndSize()
    {
        float scale = DeviceDpi / 96f;
        if (Math.Abs(scale - _scale) > 0.001f || _titleFont is null)
        {
            _scale = scale;
            CreateFonts();
        }

        bool media = _media.Info.HasSession;
        bool volume = VolumeShown;
        int h = S(PanelHeight);
        int vw = S(VolumeWidth);
        int width = 0;

        if (volume)
        {
            _mute = new Rectangle(S(8), S(8), vw - S(16), S(32));
            _volText = new Rectangle(0, h - S(30), vw, S(22));
            _trackTop = S(52);
            _trackBottom = h - S(40);
            _track = new Rectangle(vw / 2 - S(14), _trackTop - S(10), S(28), _trackBottom - _trackTop + S(20));
            width = vw;
        }
        else
        {
            _mute = _volText = _track = Rectangle.Empty;
        }

        if (media)
        {
            int x0 = volume ? vw + 1 : 0;
            _art = new Rectangle(x0 + S(Pad), S(Pad), S(ArtSize), S(ArtSize));
            int left = _art.Right + S(Pad);
            int textW = x0 + S(MediaWidth) - S(Pad) - left;
            _app = new Rectangle(left, S(Pad), textW, S(16));
            _title = new Rectangle(left, S(Pad + 20), textW, S(24));
            _artist = new Rectangle(left, S(Pad + 44), textW, S(20));

            int by = _art.Bottom - S(ButtonH); // buttons sit on the art's bottom edge
            int bx = left - S(11); // lines the first glyph up with the text above
            _prev = new Rectangle(bx, by, S(ButtonW), S(ButtonH));
            _play = new Rectangle(_prev.Right + S(4), by, S(ButtonW), S(ButtonH));
            _next = new Rectangle(_play.Right + S(4), by, S(ButtonW), S(ButtonH));
            width = x0 + S(MediaWidth);
        }
        else
        {
            _art = _app = _title = _artist = _prev = _play = _next = Rectangle.Empty;
        }

        if (Width != width || Height != h)
            Size = new Size(width, h);
    }

    /// <summary>Where the flyout rests on screen at its current size.</summary>
    private Point HomeLocation()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        int m = S(ScreenMargin);
        return _settings.Position switch
        {
            FlyoutPosition.TopCenter => new Point(area.Left + (area.Width - Width) / 2, area.Top + m),
            FlyoutPosition.TopRight => new Point(area.Right - Width - m, area.Top + m),
            FlyoutPosition.BottomCenter => new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - m),
            _ => new Point(area.Left + m, area.Top + m),
        };
    }

    private void CreateFonts()
    {
        _titleFont?.Dispose(); _textFont?.Dispose(); _smallFont?.Dispose();
        _iconFont?.Dispose(); _iconFontSmall?.Dispose(); _iconFontLarge?.Dispose();
        _titleFont = new Font("Segoe UI Semibold", S(17), GraphicsUnit.Pixel);
        _textFont = new Font("Segoe UI", S(14), GraphicsUnit.Pixel);
        _smallFont = new Font("Segoe UI", S(12), GraphicsUnit.Pixel);
        _iconFont = new Font(IconFamily, S(16), GraphicsUnit.Pixel);
        _iconFontSmall = new Font(IconFamily, S(14), GraphicsUnit.Pixel);
        _iconFontLarge = new Font(IconFamily, S(34), GraphicsUnit.Pixel);
    }

    private static string PickIconFamily()
    {
        const string fluent = "Segoe Fluent Icons";
        using var probe = new Font(fluent, 12, GraphicsUnit.Pixel);
        return probe.Name == fluent ? fluent : "Segoe MDL2 Assets";
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateLayoutAndSize();
        _home = HomeLocation();
        if (Visible && _anim == Anim.None) Location = _home;
    }

    // ---- painting ----------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Background);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        bool volume = VolumeShown;
        if (volume) PaintVolume(g);

        var info = _media.Info;
        if (info.HasSession)
        {
            if (volume)
            {
                using var sep = new Pen(Separator);
                g.DrawLine(sep, S(VolumeWidth), S(Pad), S(VolumeWidth), Height - S(Pad) - 1);
            }
            PaintMedia(g, info);
        }

        if (_squareCorners)
        {
            using var border = new Pen(Border);
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }
    }

    private void PaintVolume(Graphics g)
    {
        string glyph = _muted ? GlyphMute
            : _volume <= 0.001f ? GlyphVol0
            : _volume < 0.34f ? GlyphVol1
            : _volume < 0.67f ? GlyphVol2
            : GlyphVol3;
        Color muteBack = PaintButtonBackground(g, _mute, Hit.Mute);
        DrawText(g, glyph, _iconFont!, _mute, Primary, muteBack);

        int cx = S(VolumeWidth) / 2;
        int fillTop = _trackBottom - (int)Math.Round((_trackBottom - _trackTop) * _volume);
        int lineW = Math.Max(2, S(4));
        bool hot = _hover == Hit.VolumeTrack || _dragging;
        Color fillColor = _muted ? Tertiary : _accent;

        Smooth(g, true);
        var line = new Rectangle(cx - lineW / 2, _trackTop, lineW, _trackBottom - _trackTop);
        FillRounded(g, line, lineW / 2, Track);
        if (_trackBottom - fillTop >= lineW)
            FillRounded(g, new Rectangle(line.X, fillTop, lineW, _trackBottom - fillTop), lineW / 2, fillColor);

        // Thumb: a dark disc with an accent dot that grows under the mouse, like Windows 11's sliders.
        int outer = S(18), inner = S(hot ? 12 : 10);
        using (var ring = new SolidBrush(ThumbRing))
            g.FillEllipse(ring, cx - outer / 2f, fillTop - outer / 2f, outer, outer);
        using (var dot = new SolidBrush(hot ? Lighten(fillColor, 0.2f) : fillColor))
            g.FillEllipse(dot, cx - inner / 2f, fillTop - inner / 2f, inner, inner);
        Smooth(g, false);

        DrawText(g, ((int)Math.Round(_volume * 100)).ToString(), _textFont!, _volText, _muted ? Tertiary : Primary, Background);
    }

    private void PaintMedia(Graphics g, MediaInfo info)
    {
        // Album art (or a placeholder note), with rounded corners.
        if (info.Art is { } art)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(art, _art, CenterSquare(art.Size), GraphicsUnit.Pixel);
            g.InterpolationMode = InterpolationMode.Default;
            g.PixelOffsetMode = PixelOffsetMode.Default;

            // Paint the background back over the four corners.
            Smooth(g, true);
            using var corners = new GraphicsPath(FillMode.Alternate);
            using var rounded = RoundedRect(_art, S(6));
            corners.AddRectangle(Rectangle.Inflate(_art, 1, 1));
            corners.AddPath(rounded, false);
            using var bg = new SolidBrush(Background);
            g.FillPath(bg, corners);
            Smooth(g, false);
        }
        else
        {
            Smooth(g, true);
            FillRounded(g, _art, S(6), ArtPlaceholder);
            Smooth(g, false);
            DrawText(g, GlyphMusic, _iconFontLarge!, _art, Tertiary, ArtPlaceholder);
        }

        DrawText(g, info.AppName, _smallFont!, _app, Tertiary, Background, left: true);
        DrawText(g, string.IsNullOrEmpty(info.Title) ? "Unknown title" : info.Title, _titleFont!, _title, Primary, Background, left: true);
        DrawText(g, info.Artist, _textFont!, _artist, Secondary, Background, left: true);

        PaintButton(g, _prev, Hit.Previous, GlyphPrev, info.CanPrevious);
        PaintButton(g, _play, Hit.PlayPause, info.IsPlaying ? GlyphPause : GlyphPlay, info.CanPlayPause);
        PaintButton(g, _next, Hit.Next, GlyphNext, info.CanNext);
    }

    private void PaintButton(Graphics g, Rectangle r, Hit hit, string glyph, bool enabled)
    {
        Color back = enabled ? PaintButtonBackground(g, r, hit) : Background;
        DrawText(g, glyph, _iconFontSmall!, r, enabled ? Primary : Disabled, back);
    }

    /// <summary>Draws the hover / pressed highlight if the button has one. Returns the colour now behind the glyph.</summary>
    private Color PaintButtonBackground(Graphics g, Rectangle r, Hit hit)
    {
        if (_hover != hit) return Background;
        Color c = _pressed == hit ? Pressed : Hover;
        Smooth(g, true);
        FillRounded(g, r, S(5), c);
        Smooth(g, false);
        return c;
    }

    private static void Smooth(Graphics g, bool on)
    {
        g.SmoothingMode = on ? SmoothingMode.AntiAlias : SmoothingMode.None;
        g.PixelOffsetMode = on ? PixelOffsetMode.Half : PixelOffsetMode.Default;
    }

    private static void FillRounded(Graphics g, Rectangle r, int radius, Color color)
    {
        using var path = RoundedRect(r, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    private static void DrawText(Graphics g, string text, Font font, Rectangle r, Color color, Color back, bool left = false)
    {
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding |
                    (left ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, text, font, r, color, back, flags);
    }

    private static Rectangle CenterSquare(Size s)
    {
        int side = Math.Min(s.Width, s.Height);
        return new Rectangle((s.Width - side) / 2, (s.Height - side) / 2, side, side);
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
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
        // A mouse notch is 120; touchpads send many much smaller amounts.
        _wheel += e.Delta;
        int notches = _wheel / SystemInformation.MouseWheelScrollDelta;
        _wheel -= notches * SystemInformation.MouseWheelScrollDelta;
        for (int i = 0; i < Math.Abs(notches); i++)
            SystemVolume.Step(Math.Sign(notches) * _settings.VolumeStep);
        ShowFlyout(); // brings the slider in if only Now Playing was showing
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        // The mouse can be taken away mid-drag (lock screen, admin prompt) with no button-up.
        if (_dragging && !Capture)
        {
            _dragging = false;
            _pressed = Hit.None;
            Invalidate();
        }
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
            _animTimer.Dispose();
            _titleFont?.Dispose(); _textFont?.Dispose(); _smallFont?.Dispose();
            _iconFont?.Dispose(); _iconFontSmall?.Dispose(); _iconFontLarge?.Dispose();
        }
        base.Dispose(disposing);
    }
}
