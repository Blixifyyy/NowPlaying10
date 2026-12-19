using System.Runtime.InteropServices;

namespace NowPlaying10;

/// <summary>Minimal Core Audio wrapper for the default playback device.</summary>
internal static class SystemVolume
{
    private static IMMDeviceEnumerator? _enumerator;
    private static Guid _context = Guid.Empty;

    public static bool TryGet(out float level, out bool muted)
    {
        float l = 0; bool m = false;
        bool ok = With(v => v.GetMasterVolumeLevelScalar(out l) >= 0 & v.GetMute(out m) >= 0);
        level = l; muted = m;
        return ok;
    }

    /// <summary>Change volume by <paramref name="stepPercent"/>, snapping to the step grid like Windows does.</summary>
    public static void Step(int stepPercent)
    {
        With(v =>
        {
            if (v.GetMasterVolumeLevelScalar(out float cur) < 0) return false;
            int step = Math.Max(1, Math.Abs(stepPercent));
            double target = Math.Round((cur * 100 + stepPercent) / step, MidpointRounding.AwayFromZero) * step;
            target = Math.Clamp(target, 0, 100);
            v.SetMasterVolumeLevelScalar((float)(target / 100.0), ref _context);
            v.SetMute(false, ref _context); // volume keys unmute, same as Windows
            return true;
        });
    }

    public static void Set(float level)
    {
        With(v =>
        {
            v.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref _context);
            v.SetMute(false, ref _context);
            return true;
        });
    }

    public static void ToggleMute()
    {
        With(v => v.GetMute(out bool m) >= 0 && v.SetMute(!m, ref _context) >= 0);
    }

    // The default device can change at any time (headphones, HDMI...), so resolve it per call.
    // This costs well under a millisecond.
    private static bool With(Func<IAudioEndpointVolume, bool> action)
    {
        IMMDevice? device = null;
        object? vol = null;
        try
        {
            _enumerator ??= (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (_enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out device) < 0 || device is null)
                return false;
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref iid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out vol) < 0 || vol is null)
                return false;
            return action((IAudioEndpointVolume)vol);
        }
        catch
        {
            _enumerator = null;
            return false;
        }
        finally
        {
            if (vol is not null) Marshal.ReleaseComObject(vol);
            if (device is not null) Marshal.ReleaseComObject(device);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
