# NowPlaying10

The Windows 10 volume / **Now Playing** flyout, brought back to Windows 11.

Press a volume key and you get the flyout in the top-left corner: a vertical volume slider
and, when something is playing, the album art, app name, title, artist and previous /
play-pause / next buttons. Media keys show the same thing without the slider. Windows 11's
own flyout doesn't appear.

```
┌────┬──────────────────────────────────────┐
│ 🔊 │ ┌───────┐  Spotify                   │
│ │  │ │       │  Song title                │
│ ●  │ │  art  │  Artist                    │
│ │  │ │       │                            │
│ 42 │ └───────┘  ⏮   ⏯   ⏭                │
└────┴──────────────────────────────────────┘
```

## Lightweight by design

- **No polling.** It sleeps until a key is pressed or Windows reports a media change.
  Idle CPU is 0%. The only timer is the update check: one request to GitHub a day.
- **One owner-drawn window**, created once and reused, with no child controls and no
  WebView, WPF or XAML.
- **About 15 MB of private memory**, and nothing packed or obfuscated: a plain .NET app in a
  folder, so antivirus has nothing odd to object to.
- **No service, no admin rights.** The installer is optional and per-user, and
  "Start with Windows" adds a per-user `Run` registry entry.
- Settings live in a small JSON file: `%APPDATA%\NowPlaying10\settings.json`.

## Install

NowPlaying10 needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
(x64).

**Installer:** download `NowPlaying10-Setup.exe` from Releases and run it. It installs for
your user only, into `%LOCALAPPDATA%\Programs\NowPlaying10`, with no admin prompt, and can add
a Start menu shortcut and start the app with Windows. It tells you if the .NET runtime is
missing. Uninstall it from Windows' **Installed apps**. `NowPlaying10-Setup.exe /S` installs
silently.

**Portable:** download `NowPlaying10-win-x64.zip` instead, unzip it anywhere, and run
`NowPlaying10.exe` from the folder (keep the files together). Right-click the ♪ tray icon →
**Start with Windows** if you want that.

Either way the app keeps itself up to date (see [Updates](#updates)).

## Usage

| Action | Result |
| --- | --- |
| Volume up / down / mute key | Changes volume and shows the flyout |
| Play-pause / next / previous / stop key | Controls the current media session and shows Now Playing, without the volume slider |
| Scroll the mouse wheel over the flyout | Changes volume |
| Drag the slider, click the speaker icon | Sets volume, toggles mute |
| Hover over the flyout | Keeps it open |
| Left-click the tray icon | Shows the flyout |

When a new song starts, the flyout shows it for a moment, also without the volume slider.
It stays hidden if Spotify is the window you're using, since the song is already on screen.

Tray menu options: turn volume or media key handling on and off, show the flyout when a new
song plays, position (top left like Windows 10, top center, top right, bottom center), hide
delay, volume step and updates.

## Updates

NowPlaying10 checks this repository's releases shortly after it starts and once a day after
that. When a newer version is out, the tray icon says so; click the notification or
**Install version x.y.z** in the tray menu and it downloads the release, replaces its own
files and restarts. **Check for updates** in the tray menu checks on demand, and
**Check for updates automatically** turns the background check off.

Nothing is installed without that click. The download is checked against the SHA-256 that
GitHub lists for the release file, and if the copy fails part-way the previous version is
put back. If the app folder needs admin rights to write to, the download page opens instead.

## How it works

| Piece | API |
| --- | --- |
| Catching the keys | `RegisterHotKey` for just the 7 volume / media keys (no keyboard hook). A claimed key goes only to NowPlaying10, which is why Windows 11's flyout stays hidden. |
| Volume | Core Audio `IAudioEndpointVolume` on the default playback device (plain COM interop) |
| Now Playing | `GlobalSystemMediaTransportControlsSessionManager`, the same API the Windows 10 flyout used. Works with Spotify, browsers, Media Player, VLC (with SMTC) and others. |
| Updates | GitHub's releases API over HTTPS. The downloaded version's own exe waits for the running one to exit, copies itself over the app folder and starts it again. |
| Window | Borderless `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` topmost form, GDI drawing, Segoe Fluent / MDL2 glyphs, rounded corners via DWM, a short fade-and-slide when it appears |

Media keys are only claimed while an app has a media session; otherwise they pass through to Windows untouched. If you turn off
"Handle volume keys", Windows handles them again and its own flyout comes back.

## Build

```bash
dotnet publish src/NowPlaying10 -c Release -r win-x64 --self-contained false -o publish/NowPlaying10
```

It builds on Windows, macOS or Linux (`EnableWindowsTargeting` is set), but it only runs on
Windows 10 2004 or later.

## Known limitations

- The folder is about 25 MB. Almost all of that is Microsoft's WinRT projection
  (`Microsoft.Windows.SDK.NET.dll`), which is memory-mapped, so only the parts actually used
  get loaded. A trimmed custom projection could shrink it.
- If another app has already claimed a volume or media key (some keyboard utilities do),
  Windows handles that key instead and the tray icon shows a notice.
- The flyout always appears on the primary monitor, like Windows 10's did.

## License

MIT
