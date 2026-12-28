# Gabe's Wallpaper

Live wallpapers for Windows 10 and 11. Plays images, GIFs, videos and web pages behind your desktop
icons, and stops when a game or a maximised window covers them. No account, no ads, no telemetry.

## Install

Download the setup from [Releases](https://github.com/prsuvolt1/gabes-wallpaper/releases/latest) and run it.
It installs for your user only, so no admin prompt.

The installer isn't signed, so SmartScreen will probably say **Windows protected your PC**. Click
**More info**, then **Run anyway**.

If the WebView2 runtime is missing the installer gets it from Microsoft, which needs internet. Without
it everything works except web page wallpapers.

To upgrade, run the newer setup over the old one. Your library and settings stay. Uninstalling asks
whether to keep your wallpapers.

## Use

1. **Import**, or drop files on the window. Give it a name.
2. Click the wallpaper, then **Apply**. Double-click works too.

It takes jpg, png, webp, bmp, gif, mp4, webm, mkv, mov, avi and HTML, either one file or a folder with
its own scripts and assets. The app keeps its own copy in `%LOCALAPPDATA%\GabesWallpaper\Library`, so you
can delete the original.

Closing the window leaves the wallpaper running. Pause, mute, next and quit are in the tray icon.

**Web pages** run sandboxed: no files outside their own folder, no popups or downloads, and no internet
unless you turn it on for that wallpaper. Even then they can't reach your own PC or network. The frame
rate limit only slows things the page draws from script, not CSS animations or video.

**Get Wallpapers** is a list of links. Add your own in the app or edit `links.json` in
`%LOCALAPPDATA%\GabesWallpaper`.

| Key | |
| --- | --- |
| Ctrl+I | Import |
| Ctrl+F | Search |
| Arrows, Space | Move around, open settings |
| Enter | Apply |
| F2 / Delete | Rename / remove |
| Esc | Close the panel or dialog |

### Good to know

- It shows on the main display only.
- Animated WebP files show as a still picture.
- Another wallpaper app running at the same time draws in the same place. Close one of them.
- If something breaks, look in `%LOCALAPPDATA%\GabesWallpaper\Logs`.

## Build

You need Windows and the .NET 11 SDK.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

That runs the tests, publishes the app and leaves the installer in `dist`. The first run downloads Inno
Setup and Microsoft's WebView2 setup into `tools`; nothing gets installed on your PC. `-SkipTests` skips
the tests.

If the repo is in OneDrive, set `GW_ARTIFACTS` to a folder outside it first or it will try to sync the
build output.

For a new version, change `Version` in `Directory.Build.props`.

## Code

- `src/GabesWallpaper.Core`: import, library, settings, pause rules. No UI.
- `src/GabesWallpaper.Engine`: everything that touches Windows, mpv or WebView2.
- `src/GabesWallpaper`: the WPF window and the entry point.
- `installer`: the setup wizard.

One exe runs as up to three processes. The background one has the tray icon and decides when to pause.
It starts a player for the active wallpaper and a separate process for the window, so closing the window
gives its memory back. If the background process dies the player notices and restores the desktop.

## Licences

See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) and `licenses`. Video uses an LGPL build of
[libmpv](https://mpv.io) with FFmpeg, shipped as its own DLL so it can be replaced.
