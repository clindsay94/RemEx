# Building RemEx

This document outlines the commands used to build, package, and test various components of the RemEx application.

## Unified Build Script

The primary entry point for packaging is the `build-remex.ps1` script located at the repository root.

| Target Platform / Alias | Command | Description |
|-------------------------|---------|-------------|
| All targets (Release)   | `pwsh ./build-remex.ps1 -c release -t all` | Builds all platforms (Windows, Linux, Android) in Release mode. |
| Windows (Unified)       | `pwsh ./build-remex.ps1 -c release -t windows` | Publishes Windows binaries and builds the Inno Setup installer. |
| Windows Client Only     | `pwsh ./build-remex.ps1 -c release -t windows-client` | Publishes the client (`dotnet publish` step only) and skips the installer. |
| Windows Installer Only  | `pwsh ./build-remex.ps1 -c release -t installer` | Builds the installer. Add `-NoClean` to reuse an existing publish; without it the clean step deletes that publish first. |
| Android (Unified)       | `pwsh ./build-remex.ps1 -c release -t android` | Compiles the Android APK and AAB via the unified build pipeline. |
| Android APK (Alias)     | `pwsh ./build-remex.ps1 -c release -t apk` | Alias target that compiles the Android APK. |
| Linux Package           | `pwsh ./build-remex.ps1 -c release -t linux` | Compiles and packages the single `remex-agent` Linux package (through WSL on Windows). |

Add `-NoClean` for a faster incremental build. The script also offers to change the version before
building; the answer defaults to no.

## Development Commands

Use the standard .NET CLI to run or test local code during development.

| Task | Command |
|---|---|
| Run the PC app in dev mode | `dotnet run --project remex.agent` |
| Run entire test suite | `dotnet test Remex.sln` |
| Verify finished work (clean rebuild, tests, translations) | `pwsh ./scripts/verify.ps1` (`-Scope all` adds Android) |
| Run Linux host Doctor | `dotnet run --project remex.agent -- --doctor` |

> `remex.desktop` is a legacy folder — it is compiled into `remex.agent` as a library and has
> no runnable entry point of its own. Always run `remex.agent`.

## Android Development

For clean, standalone Android builds, use the provided helper script:

```powershell
# Compile release APK
.\scripts\android-fresh.ps1 -Configuration Release

# Compile debug APK
.\scripts\android-fresh.ps1 -Configuration Debug
```

## Service Management (Windows)

To set up or remove RemEx auto-start at sign-in (an elevated Task Scheduler logon task — **not** a Windows Service):

```powershell
# Set up auto-start at login (Run as Administrator)
.\scripts\autostart-remex.ps1 -Action Install

# Remove auto-start at login (Run as Administrator)
.\scripts\autostart-remex.ps1 -Action Uninstall
```

## FFmpeg

The phone window needs FFmpeg to show the phone's video. The Windows installer bundles it (LGPL build). On Linux
the agent uses the distro's `ffmpeg` package, so install it before running the agent (see `docs/LINUX_INSTALL.md`).

How the Windows bundle is built (RemEx-lycq5.5):
- **The pin** is `installer/ffmpeg-bundle.psd1`: one FFmpeg-Builds (formerly BtbN) release zip, its SHA-256, the
  FFmpeg version and commit, and the source links. Today that is `ffmpeg-n9.1-7-gb19b76de55-win64-lgpl-9.1.zip`
  from the month-end release `autobuild-2026-11-30-12-45`, LGPL v3 or later (`--enable-version3`, no
  `--enable-gpl`, no `--enable-nonfree`). FFmpeg-Builds keeps month-end releases for two years and daily ones for
  14 days, so only ever pin a month-end one. `FFmpegBundlePinTests` fails if the pin stops naming a dated
  `win64-lgpl` build.
- **The fetch** is `scripts/stage-bundled-ffmpeg.ps1 -PublishDir <win-x64 publish>`. It downloads the zip once into
  `artifacts/ffmpeg-cache/` (about 180 MB, needs internet the first time; a clean build keeps this folder), refuses
  it on a SHA-256 mismatch, and copies `ffmpeg.exe` beside `Remex.Agent.exe` plus `licenses/FFmpeg-NOTICE.txt`,
  `FFmpeg-LICENSE.txt` and `GPL-3.0.txt` (the LGPL v3 builds on the GPL v3 text, kept in `installer/licenses/`).
  `build-remex.ps1 -t windows`/`installer`/`windows-client`, `installer/build-installer.ps1` and
  `scripts/update-local-install.ps1` all run it, and `RemEx.iss` names each file, so an unstaged build does not compile.
- **The lookup**: the decoder uses the `ffmpeg.exe` beside the app before PATH and never searches PATH while that
  copy is there. The remote-desktop encoder keeps using PATH only, because the LGPL build has no libx264.
- **Moving to a newer build**: change every field of the pin together, run the fetch, check `ffmpeg -version` for
  the licence flags above, and decode a sample with the arguments in `FFmpegH264Decoder.BuildArgs`.
