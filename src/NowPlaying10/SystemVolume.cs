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
            int percent = (int)Math.Round(cur * 100, MidpointRounding.AwayFromZero);
            int target = NextStep(percent, step, up: stepPercent > 0);
            v.SetMasterVolumeLevelScalar(target / 100f, ref _context);
            v.SetMute(false, ref _context); // volume keys unmute, same as Windows
            return true;
        });
    }

    /// <summary>The next multiple of <paramref name="step"/> above or below <paramref name="percent"/>, within 0 to 100.</summary>
    public static int NextStep(int percent, int step, bool up)
    {
        int target = up ? (percent / step + 1) * step : (percent + step - 1) / step * step - step;
        return Math.Clamp(target, 0, 100);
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

    /// <summary>
    /// Process ids of the audio sessions on the default playback device. Sessions that
    /// are playing right now come first.
    /// </summary>
    public static List<int> SessionProcessIds()
    {
        var active = new List<int>();
        var idle = new List<int>();
        WithInterface<IAudioSessionManager2>(mgr =>
        {
            if (mgr.GetSessionEnumerator(out var list) < 0 || list is null) return false;
            try
            {
                list.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    if (list.GetSession(i, out var session) < 0 || session is null) continue;
                    try
                    {
                        if (session.GetProcessId(out uint pid) < 0 || pid == 0) continue;
                        session.GetState(out int state);
                        (state == 1 /*AudioSessionStateActive*/ ? active : idle).Add((int)pid);
                    }
                    finally { Marshal.ReleaseComObject(session); }
                }
            }
            finally { Marshal.ReleaseComObject(list); }
            return true;
        });
        active.AddRange(idle);
        return active;
    }

    // The default device can change at any time (headphones, HDMI...), so resolve it per call.
    // This costs well under a millisecond.
    private static bool With(Func<IAudioEndpointVolume, bool> action) => WithInterface(action);

    private static bool WithInterface<T>(Func<T, bool> action) where T : class
    {
        IMMDevice? device = null;
        object? vol = null;
        try
        {
            _enumerator ??= (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (_enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out device) < 0 || device is null)
                return false;
            Guid iid = typeof(T).GUID;
            if (device.Activate(ref iid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out vol) < 0 || vol is null)
                return false;
            return action((T)vol);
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

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(IntPtr param, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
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
