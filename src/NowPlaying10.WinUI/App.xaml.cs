using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace NowPlaying10;

public partial class App : Application
{
    private Mutex? _mutex;
    private Settings _settings = new();
    private MediaController? _media;
    private FlyoutWindow? _flyout;
    private TrayHost? _host;
    private bool _warnedKeysTaken;

    private static readonly int[] VolumeKeys = { Vk.VolumeUp, Vk.VolumeDown, Vk.VolumeMute };
    private static readonly int[] MediaKeys = { Vk.PlayPause, Vk.Next, Vk.Previous, Vk.Stop };

    public App()
    {
        InitializeComponent();
        // A tray app: hiding the flyout must not end the process.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _mutex = new Mutex(true, @"Local\NowPlaying10.SingleInstance", out bool first);
        if (!first)
        {
            Exit();
            return;
        }

        _settings = Settings.Load();
        _media = new MediaController(DispatcherQueue.GetForCurrentThread());
        _flyout = new FlyoutWindow(_media, _settings);
        _host = new TrayHost(_settings, OnKey, () => _flyout.ShowFlyout(), OnSettingsChanged, Quit);

        _media.Changed += (_, _) => UpdateKeys();
        _media.TrackChanged += (_, _) =>
        {
            if (_settings.ShowOnTrackChange) _flyout.ShowFlyout();
        };
        UpdateKeys();
        _ = _media.InitializeAsync();
    }

    private void OnSettingsChanged()
    {
        _settings.Save();
        UpdateKeys();
        if (_flyout!.IsShowing) _flyout.ShowFlyout();
    }

    /// <summary>Media keys are only claimed while something is playing; otherwise Windows keeps them.</summary>
    private void UpdateKeys()
    {
        bool all = true;
        foreach (int vk in VolumeKeys) all &= _host!.SetHotKey(vk, _settings.HandleVolumeKeys);
        foreach (int vk in MediaKeys) all &= _host!.SetHotKey(vk, _settings.HandleMediaKeys && _media!.HasSession);
        if (!all && !_warnedKeysTaken)
        {
            _warnedKeysTaken = true;
            _host!.Notify("Another app is already using some volume or media keys, so Windows handles those keys instead.");
        }
    }

    private void OnKey(int vk)
    {
        switch (vk)
        {
            case Vk.VolumeMute: SystemVolume.ToggleMute(); break;
            case Vk.VolumeUp: SystemVolume.Step(_settings.VolumeStep); break;
            case Vk.VolumeDown: SystemVolume.Step(-_settings.VolumeStep); break;
            case Vk.PlayPause: _media!.PlayPause(); break;
            case Vk.Next: _media!.Next(); break;
            case Vk.Previous: _media!.Previous(); break;
            case Vk.Stop: _media!.Stop(); break;
            default: return;
        }
        _flyout!.ShowFlyout();
    }

    private void Quit()
    {
        _host?.Dispose();
        _flyout?.Close();
        Exit();
    }
}

internal static class Vk
{
    public const int VolumeMute = 0xAD, VolumeDown = 0xAE, VolumeUp = 0xAF;
    public const int Next = 0xB0, Previous = 0xB1, Stop = 0xB2, PlayPause = 0xB3;
}
