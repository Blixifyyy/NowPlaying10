# NowPlaying10

The Windows 10 volume / **Now Playing** flyout, brought back to Windows 11.

Press a volume or media key and you get the old flyout in the top-left corner: a vertical
volume slider and, when something is playing, the app name, title, artist, album art and
previous / play-pause / next buttons. Windows 11's own flyout doesn't appear.

```
┌────┬──────────────────────────────────────┐
│ 🔊 │ Spotify                    ┌───────┐ │
│ │  │ Song title                 │  art  │ │
│ │  │ Artist                     │       │ │
│ █  │  ⏮   ⏯   ⏭               └───────┘ │
│ 42 │                                      │
└────┴──────────────────────────────────────┘
```

## Lightweight by design

- **No polling.** It sleeps until a key is pressed or Windows reports a media change.
  Idle CPU is 0%.
- **One owner-drawn window**, created once and reused, with no child controls and no
  WebView, WPF or XAML.
- **Hands memory back** to the OS each time the flyout hides.
- **No installer, no service, no admin rights.** "Start with Windows" adds a per-user
  `Run` registry entry.
- Settings live in a small JSON file: `%APPDATA%\NowPlaying10\settings.json`.

## Install

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) if
   you don't already have it.
2. Download `NowPlaying10.exe` from Releases (or the latest CI build artifact) and run it.
3. Right-click the ♪ tray icon → **Start with Windows**.

## Usage

| Action | Result |
| --- | --- |
| Volume up / down / mute key | Changes volume and shows the flyout |
| Play-pause / next / previous / stop key | Controls the current media session and shows the flyout |
| Scroll the mouse wheel over the flyout | Changes volume |
| Drag the slider, click the speaker icon | Sets volume, toggles mute |
| Hover over the flyout | Keeps it open |
| Left-click the tray icon | Shows the flyout |

Tray menu options: turn volume or media key handling on and off, show the flyout on track
change, position (top left like Windows 10, top center, top right, bottom center), hide delay
and volume step.

## How it works

| Piece | API |
| --- | --- |
| Catching the keys | `RegisterHotKey` for just the 7 volume / media keys (no keyboard hook). A claimed key goes only to NowPlaying10, which is why Windows 11's flyout stays hidden. |
| Volume | Core Audio `IAudioEndpointVolume` on the default playback device (plain COM interop) |
| Now Playing | `GlobalSystemMediaTransportControlsSessionManager`, the same API the Windows 10 flyout used. Works with Spotify, browsers, Media Player, VLC (with SMTC) and others. |
| Window | Borderless `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` topmost form, GDI drawing, Segoe MDL2 glyphs, square Windows 10 corners via DWM |

Media keys are only claimed while an app has a media session; otherwise they pass through to Windows untouched. If you turn off
"Handle volume keys", Windows handles them again and its own flyout comes back.

## WinUI 3 version (experimental, `claude/winui` branch)

`src/NowPlaying10.WinUI` is the same app with the flyout rebuilt in WinUI 3: desktop acrylic
like Windows 10's, Fluent controls, and GPU composition animations (slides and fades in, fades
out). The tray icon and hotkeys go through a small Win32 window, and the volume, settings and
startup code is shared with the WinForms version.

It costs more. Measured on GitHub's Windows runners:

| | WinForms | WinUI 3 |
| --- | --- | --- |
| Download | 24 MB, 1 file | about 96 MB, 267 files (Windows App SDK included, no install needed) |
| Private memory, idle | about 15 MB | about 30 MB |
| CPU while idle | 0% | 0% |

Building it needs Windows, because the XAML compiler only runs there. The `winui` workflow
builds it for x64 and Arm64 and smoke-tests both versions against a fake media player
(`tests/FakePlayer`), taking screenshots frame by frame.

## Build

```bash
dotnet publish src/NowPlaying10 -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

It builds on Windows, macOS or Linux (`EnableWindowsTargeting` is set), but it only runs on
Windows 10 2004 or later.

## Known limitations

- The `.exe` is about 25 MB. Almost all of that is Microsoft's WinRT projection
  (`Microsoft.Windows.SDK.NET.dll`), which is memory-mapped, so only the parts actually used
  get loaded. A trimmed custom projection could shrink it.
- If another app has already claimed a volume or media key (some keyboard utilities do),
  Windows handles that key instead and the tray icon shows a notice.
- The flyout always appears on the primary monitor, like Windows 10's did.

## License

MIT
