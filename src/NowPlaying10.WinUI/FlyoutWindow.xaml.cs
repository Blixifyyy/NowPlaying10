using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Storage.Streams;
using WinRT;
using WinRT.Interop;

namespace NowPlaying10;

/// <summary>
/// The flyout as a WinUI 3 window: desktop acrylic like Windows 10's, real Fluent
/// controls, and composition (GPU) animations for showing and hiding.
/// </summary>
public sealed partial class FlyoutWindow : Window
{
    private const int VolumeWidth = 48, MediaWidth = 324, PanelHeight = 132, ScreenMargin = 48;

    private readonly MediaController _media;
    private readonly Settings _settings;
    private readonly IntPtr _hwnd;
    private readonly DispatcherQueueTimer _hideTimer;
    private readonly Visual _rootVisual;
    private readonly Compositor _compositor;
    private DesktopAcrylicController? _acrylic;
    private SystemBackdropConfiguration? _backdropConfig;

    private bool _pointerInside, _settingSlider, _hiding;
    private byte[]? _shownArt;

    internal bool IsShowing => AppWindow.IsVisible && !_hiding;

    internal FlyoutWindow(MediaController media, Settings settings)
    {
        _media = media;
        _settings = settings;
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        ConfigureWindow();

        _rootVisual = ElementCompositionPreview.GetElementVisual(Root);
        _compositor = _rootVisual.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(Root, true);

        _hideTimer = DispatcherQueue.CreateTimer();
        _hideTimer.Tick += (_, _) => OnHideTimer();

        _media.Changed += (_, _) =>
        {
            if (AppWindow.IsVisible && !_prewarming) UpdateMedia();
        };

        Prewarm();
    }

    private bool _prewarming;

    /// <summary>
    /// Show the window once off-screen so XAML and the backdrop have drawn a frame.
    /// Without this the very first real show can flash an empty black window.
    /// </summary>
    private void Prewarm()
    {
        _prewarming = true;
        UpdateMedia();
        AppWindow.Move(new PointInt32(-32000, -32000));
        _rootVisual.Opacity = 0;
        AppWindow.Show(false);
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(400);
        t.IsRepeating = false;
        t.Tick += (_, _) =>
        {
            if (_prewarming)
            {
                _prewarming = false;
                AppWindow.Hide();
            }
        };
        t.Start();
    }

    private void ConfigureWindow()
    {
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(false, false);
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }

        // Tool window that never takes focus, with square Windows 10 corners.
        int ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST);
        int square = 1; // DWMWCP_DONOTROUND
        DwmSetWindowAttribute(_hwnd, 33 /*DWMWA_WINDOW_CORNER_PREFERENCE*/, ref square, sizeof(int));
        int noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE: no Windows 11 window outline
        DwmSetWindowAttribute(_hwnd, 34 /*DWMWA_BORDER_COLOR*/, ref noBorder, sizeof(int));

        // Desktop acrylic, kept in its "active" look even though the window never activates.
        if (DesktopAcrylicController.IsSupported())
        {
            _backdropConfig = new SystemBackdropConfiguration { IsInputActive = true, Theme = SystemBackdropTheme.Dark };
            _acrylic = new DesktopAcrylicController
            {
                TintColor = Windows.UI.Color.FromArgb(255, 31, 31, 31),
                TintOpacity = 0.75f,
                LuminosityOpacity = 0.9f,
                FallbackColor = Windows.UI.Color.FromArgb(255, 31, 31, 31),
            };
            _acrylic.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>());
            _acrylic.SetSystemBackdropConfiguration(_backdropConfig);
        }
        else
        {
            Root.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 31, 31, 31));
        }

        Closed += (_, _) => _acrylic?.Dispose();
    }

    // ---- show / hide -------------------------------------------------------

    internal void ShowFlyout()
    {
        if (_prewarming)
        {
            _prewarming = false;
            AppWindow.Hide(); // a key arrived during startup: show it for real below
        }
        RefreshVolume();
        UpdateMedia();
        PlaceOnScreen();

        bool wasHidden = !AppWindow.IsVisible || _hiding;
        _hiding = false;
        if (!AppWindow.IsVisible)
            AppWindow.Show(false); // show without activating
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

        if (wasHidden) AnimateIn();
        RestartHideTimer();
    }

    private void AnimateIn()
    {
        // Windows 10's flyout drops in from just above and fades in.
        var easing = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));
        var slide = _compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(0, -16, 0));
        slide.InsertKeyFrame(1f, Vector3.Zero, easing);
        slide.Duration = TimeSpan.FromMilliseconds(250);
        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, easing);
        fade.Duration = TimeSpan.FromMilliseconds(167);
        _rootVisual.StartAnimation("Translation", slide);
        _rootVisual.StartAnimation("Opacity", fade);
    }

    private void AnimateOutAndHide()
    {
        _hiding = true;
        var easing = _compositor.CreateCubicBezierEasingFunction(new Vector2(0.7f, 0f), new Vector2(1f, 0.5f));
        var batch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, 0f, easing);
        fade.Duration = TimeSpan.FromMilliseconds(200);
        var slide = _compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(1f, new Vector3(0, -8, 0), easing);
        slide.Duration = TimeSpan.FromMilliseconds(200);
        _rootVisual.StartAnimation("Opacity", fade);
        _rootVisual.StartAnimation("Translation", slide);
        batch.End();
        batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_hiding) return; // shown again mid-fade
            _hiding = false;
            AppWindow.Hide();
        });
    }

    private void RestartHideTimer()
    {
        _hideTimer.Stop();
        _hideTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, _settings.HideAfterMs));
        _hideTimer.Start();
    }

    private void OnHideTimer()
    {
        if (_pointerInside) return; // keep it open while hovered; the timer keeps ticking
        _hideTimer.Stop();
        AnimateOutAndHide();
    }

    // ---- content -----------------------------------------------------------

    private void RefreshVolume()
    {
        if (!SystemVolume.TryGet(out float level, out bool muted)) return;
        int pct = (int)Math.Round(level * 100);
        _settingSlider = true;
        VolumeSlider.Value = pct;
        _settingSlider = false;
        VolumeText.Text = pct.ToString();
        VolumeIcon.Glyph = muted ? "\uE74F" : pct == 0 ? "\uE992" : pct < 34 ? "\uE993" : pct < 67 ? "\uE994" : "\uE995";
        VolumeSlider.Opacity = muted ? 0.5 : 1;
    }

    private void UpdateMedia()
    {
        var info = _media.Info;
        MediaPanel.Visibility = info.HasSession ? Visibility.Visible : Visibility.Collapsed;
        if (info.HasSession)
        {
            AppText.Text = info.AppName;
            TitleText.Text = string.IsNullOrEmpty(info.Title) ? "Unknown title" : info.Title;
            ArtistText.Text = info.Artist;
            PlayIcon.Glyph = info.IsPlaying ? "\uE769" : "\uE768";
            PrevButton.IsEnabled = info.CanPrevious;
            PlayButton.IsEnabled = info.CanPlayPause;
            NextButton.IsEnabled = info.CanNext;
            if (!ReferenceEquals(info.Art, _shownArt))
            {
                _shownArt = info.Art;
                _ = SetArtAsync(info.Art);
            }
        }
        ResizeToContent(info.HasSession);
    }

    private async Task SetArtAsync(byte[]? bytes)
    {
        if (bytes is null)
        {
            ArtImage.Source = null;
            ArtPlaceholder.Visibility = Visibility.Visible;
            return;
        }
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage { DecodePixelWidth = 168 };
            await bitmap.SetSourceAsync(stream);
            if (!ReferenceEquals(bytes, _shownArt)) return;
            ArtImage.Source = bitmap;
            ArtPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch
        {
            ArtImage.Source = null;
            ArtPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private double Scale => GetDpiForWindow(_hwnd) / 96.0;

    private void ResizeToContent(bool media)
    {
        double s = Scale;
        int w = (int)Math.Round((VolumeWidth + (media ? MediaWidth + 1 : 0) + 2) * s);
        int h = (int)Math.Round((PanelHeight + 2) * s);
        if (AppWindow.Size.Width != w || AppWindow.Size.Height != h)
            AppWindow.Resize(new SizeInt32(w, h));
    }

    private void PlaceOnScreen()
    {
        var area = DisplayArea.Primary.WorkArea;
        int m = (int)Math.Round(ScreenMargin * Scale);
        var size = AppWindow.Size;
        var p = _settings.Position switch
        {
            FlyoutPosition.TopCenter => new PointInt32(area.X + (area.Width - size.Width) / 2, area.Y + m),
            FlyoutPosition.TopRight => new PointInt32(area.X + area.Width - size.Width - m, area.Y + m),
            FlyoutPosition.BottomCenter => new PointInt32(area.X + (area.Width - size.Width) / 2, area.Y + area.Height - size.Height - m),
            _ => new PointInt32(area.X + m, area.Y + m),
        };
        AppWindow.Move(p);
    }

    // ---- input -------------------------------------------------------------

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_settingSlider) return;
        SystemVolume.Set((float)(e.NewValue / 100.0));
        RefreshVolume();
        RestartHideTimer();
    }

    private void Root_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(Root).Properties.MouseWheelDelta;
        SystemVolume.Step(delta > 0 ? _settings.VolumeStep : -_settings.VolumeStep);
        RefreshVolume();
        RestartHideTimer();
        e.Handled = true;
    }

    private void Root_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerInside = true;
        if (_hiding) ShowFlyout(); // caught it mid-fade
    }

    private void Root_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerInside = false;
        RestartHideTimer();
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e) { SystemVolume.ToggleMute(); RefreshVolume(); RestartHideTimer(); }
    private void PrevButton_Click(object sender, RoutedEventArgs e) { _media.Previous(); RestartHideTimer(); }
    private void PlayButton_Click(object sender, RoutedEventArgs e) { _media.PlayPause(); RestartHideTimer(); }
    private void NextButton_Click(object sender, RoutedEventArgs e) { _media.Next(); RestartHideTimer(); }

    // ---- interop -----------------------------------------------------------

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
