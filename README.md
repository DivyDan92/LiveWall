# LiveWall

A small Windows 11 wallpaper manager. Pick an image, GIF or video, preview it on a mock desktop, and set it as your wallpaper.

- **My Library**: your wallpapers as big cards. The banner shows what's on your desktop now, with Pause, Mute and Stop. Click a card for the preview panel (fit: Fill / Fit / Stretch / Centre, sound, Set, Show in Explorer, Remove). Drag files or .zip files in.
- **Gallery** (search first):
  - **Free sites**: one search across Wallhaven (images), Openverse (Creative Commons images) and Pixabay (videos; needs a free key in Settings). Results load as you scroll; hover to *Add to library* or *Add & set now*.
  - **Built-in browser**: MotionBGs, Wallsflow, MyLiveWallpapers, plus any site you add. Downloads go straight to My Library; a .zip is unpacked, its video kept and the rest deleted.
- **Settings**: pause rule, pause on battery saver, video sound, default fit, start with Windows, Pixabay key, and a troubleshooting switch for how the live wallpaper attaches to the desktop.
- **Tray**: left-click for a mini player (Pause, Mute, Stop); right-click for a menu.

## Download and install

Get `LiveWall.exe` from [Releases](https://github.com/DivyDan92/LiveWall/releases/latest) and run it.
It installs itself to `%LocalAppData%\Programs\LiveWall` (no admin needed), adds Desktop and Start menu
shortcuts and an entry in Settings › Apps › Installed apps, then opens. Nothing else to install: the exe carries .NET with it.
The live wallpaper engine and built-in browser use the WebView2 runtime that ships with Windows 11.

Command-line switches: `--install` (install quietly and exit), `--uninstall [--quiet]`, `--background` (start in the tray),
`--portable` (run without installing).

### Install on other PCs with PC Manager

Paste [`scripts/Install-LiveWall.ps1`](scripts/Install-LiveWall.ps1) into a device's **Run** tab (or save it as a script).
It downloads the latest release and installs it for the signed-in user. Set `$Open = $false` at the top to install without opening the app.
Running it again updates that PC to the latest version.

## Updates

LiveWall checks this repo's latest GitHub Release once a day (turn it off, or **Check now**, in Settings › Updates; the tray menu has it too).
If the release is newer, it asks, downloads `LiveWall.exe`, closes, replaces itself and reopens. Library and settings are kept.

To ship a new version:

1. Bump `<Version>` in `src/LiveWall/LiveWall.csproj` (e.g. `0.3.1`).
2. Write the release notes in `notes/v0.3.1.md` (they're shown in the update prompt).
3. Push to `main`. The Release workflow sees a version with no release yet, builds `LiveWall.exe` and publishes release `v0.3.1`.

The built-in Pixabay key comes from the repo secret `PIXABAY_KEY` at build time; it's never committed.

## Build

`dotnet publish src/LiveWall -c Release -o out` (builds on Windows, or on Linux thanks to `EnableWindowsTargeting`).
Produces a single self-contained `LiveWall.exe`. Debug builds don't install themselves.

## If a GIF or video doesn't appear on the desktop

Settings → Troubleshooting → **Live wallpaper method**: try method A, then B. It re-applies straight away.
**Open log** shows `%AppData%\LiveWall\wallpaper-log.txt`, which records the desktop windows LiveWall found.

## Data

Everything lives in `%AppData%\LiveWall` (Library, library.json, settings.json, logs, browser data).

## Limits

- Live wallpapers cover the primary monitor.
- `.webm`/`.mkv` need Windows codec extensions; `.mp4` always works.
- Gallery content belongs to its creators: personal use only. Openverse images are Creative Commons; credits are kept in each wallpaper's details.
