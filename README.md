<div align="center">

<img src="docs/assets/remex-banner.svg" alt="RemEx 4.0: your PC from your phone, and your phone on your PC" width="100%" />

<br />

[![Get it on Google Play](https://img.shields.io/badge/Google_Play-Get_it_now-3DDC84?style=for-the-badge&logo=googleplay&logoColor=white)](https://play.google.com/store/apps/details?id=com.clindsay94.remex)
[![Download for Windows and Linux](https://img.shields.io/badge/PC_agent-Windows_%C2%B7_Linux-0078D4?style=for-the-badge&logo=windows11&logoColor=white)](https://github.com/clindsay94/RemEx/releases/latest)

[![Release](https://img.shields.io/github/v/release/clindsay94/RemEx?style=flat-square&color=f2b24c)](https://github.com/clindsay94/RemEx/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/clindsay94/RemEx/dotnet.yml?branch=main&style=flat-square)](https://github.com/clindsay94/RemEx/actions/workflows/dotnet.yml)
[![Downloads](https://img.shields.io/github/downloads/clindsay94/RemEx/total?style=flat-square&color=8fd694)](https://github.com/clindsay94/RemEx/releases)
[![Android 14+](https://img.shields.io/badge/Android-14%2B-3DDC84?style=flat-square&logo=android&logoColor=white)](docs/INSTALL-ANDROID.md)
[![Languages](https://img.shields.io/badge/languages-9-8fd694?style=flat-square)](#everything-it-does)
[![License](https://img.shields.io/github/license/clindsay94/RemEx?style=flat-square)](LICENSE)

**[Get started](#get-started-in-five-minutes)** &nbsp;·&nbsp; **[What's new in 4.0](#whats-new-in-40)** &nbsp;·&nbsp; **[How it works](#how-it-talks-to-your-pc)** &nbsp;·&nbsp; **[Build it](#building-from-source)** &nbsp;·&nbsp; **[Docs](#docs-index)**

</div>

<br />

RemEx runs your PC from your phone over plain LAN: no relay server, no account, no subscription. It's an Android app plus a Windows/Linux agent. Screen streaming, remote input, file transfer, clipboard sync, wake-on-LAN, power control, live sensors and routines, and now your phone's own screen in a window on your PC, with just the two devices talking directly to each other.

> **4.0 puts your phone on your PC.** Share your phone's screen to a floating, phone-shaped window and, if you turn it on, use the phone from the PC with the mouse and keyboard.

## What's new in 4.0

**4.0 adds the phone window.** Show your phone's screen in a floating window on your PC and, if you choose, control the phone from there. The connection still always goes from the phone to the PC.

<table>
<tr>
<td width="33%" valign="top">

### 📱 Your phone on your PC
A floating, phone-shaped window shows your phone's screen. Open it from the tray, the Remote desktop page, or **Ctrl+Alt+P**. It remembers its size and place for each phone, and **Show only the screen** hides everything but the picture.

</td>
<td width="33%" valign="top">

### 🖱️ Use the phone from the PC
Click to tap, drag to swipe (it follows the mouse as you drag), scroll with the wheel, and type, emoji included. Right click is a long press, the mouse buttons can be remapped, Back, Home and Recents sit under the screen, and **Ctrl+F** opens the phone's app list.

</td>
<td width="33%" valign="top">

### 🔒 Off until you say so
Control is **off by default**. It needs a one-time on-phone disclosure and Android's accessibility permission, only works while you share your whole screen, and a notification shows while your PC is in control. The accessibility service does not read your screen and collects nothing.

</td>
</tr>
<tr>
<td valign="top">

### 👋 Welcome back
After 10 minutes or more away, Home's PC card glows once and the phone buzzes. The PC shows a short "Welcome back" note when your phone returns. You can turn both off.

</td>
<td valign="top">

### 🧭 Pages in new places
The PC sidebar is grouped by task, and the phone's More lists Routines, Files, Sensors, PCs, Settings and Help &amp; diagnostics. Home's PC card has **Switch PC** and **Disconnect**.

</td>
<td valign="top">

### 🚫 No analytics, no crash reporting
Firebase is gone from the phone app. Crash reports come only from Play's Android vitals, and the build fails if a tracking SDK comes back.

</td>
</tr>
</table>

The full 4.0 write-up is in the [release notes](docs/RELEASE-NOTES-4.0.0.md). 4.0.1 is a [security fix for the PC app](docs/RELEASE-NOTES-4.0.1.md).

## What's new in 3.1

**3.1 redesigns file sharing on both apps.** The PC and the phone now show both devices in one folder tree, preview the file you pick, and show the SHA-256 fingerprint that proves a file arrived exactly as it was sent.

<table>
<tr>
<td width="33%" valign="top">

### 🗂️ One tree, both devices
The PC's File Transfer page and the phone's Files screen list **This PC** (or **This phone**) and the other device side by side. Open folders level by level; the tree follows you as you browse.

</td>
<td width="33%" valign="top">

### 👁️ Live preview
Pick a file to see it: photos at full quality with zoom, and text, code and logs in colour with line numbers. Turn on **Live** to follow a log as it grows.

</td>
<td width="33%" valign="top">

### 🔐 SHA-256 you can see
Transfers say **Verified** when the fingerprint really matched. Copy a file's fingerprint, compare it with one you paste, or check it against the copy on the other device.

</td>
</tr>
<tr>
<td valign="top">

### ↔️ Send between devices
**Send to PC** and **Save to phone** into any folder you pick, and on the PC drag files from one device to the other. Everything goes through the same verified transfer queue.

</td>
<td valign="top">

### 📁 Phone folders you choose
Add folders from your phone to browse them in RemEx. Your PC only sees one when you turn on **Share with PC**.

</td>
<td valign="top">

### 📷 Scan to get the phone app
The PC's Home page shows a QR code that opens RemEx on Google Play.

</td>
</tr>
</table>

The full 3.1 write-up is in the [release notes](docs/RELEASE-NOTES-3.1.0.md).

## What's new in 3.0

<table>
<tr>
<td width="33%" valign="top">

### ⚡ Routines
Your phone acts on its own. Start a routine when you **get home** (spotted from your Wi-Fi, so no location permission), **tap an NFC tag**, or when a **PC sensor passes a limit**. Put one on the home screen as a shortcut or a widget that shows its last result.

</td>
<td width="33%" valign="top">

### 🖥️ Routines on the PC
The PC can run a routine itself when it goes idle, or locks or unlocks, even with your phone away. It keeps a history, lets you pause everything or block a phone, and shut down, restart and sleep always show a countdown first.

</td>
<td width="33%" valign="top">

### 🎨 One look, two apps
A fresh install of either app starts on the same RemEx colours. Cards, page titles, fonts and page names (Sensors, Commands, Apps, Processes, Files) now match on the PC and the phone.

</td>
</tr>
<tr>
<td valign="top">

### 🚀 A new startup splash
**Live Handshake** is the new default: it plays RemEx actually starting and finding your PC. Three more scenes are one tap away. [See them below.](#the-splash)

</td>
<td valign="top">

### 📱 A new phone layout
Five tabs: **Home, Desktop, Apps, Control, More**. Sensors is a grid you can edit by holding a card: move, resize, remove, add, or pin to Home. Pick 2, 3 or 4 columns, or let Auto decide.

</td>
<td valign="top">

### 🔔 Alerts and logs
The sensor alert rules you set on the PC arrive as notifications on your phone. Critical alerts pop up, warnings arrive quietly. The PC's logs and health checks are a page away in More, with anything private hidden before it's sent.

</td>
</tr>
<tr>
<td valign="top">

### 🗂️ Browse your phone from the PC
The Files page has a Source picker: **This PC** or any connected phone. Browse the folders the phone shares, search them, see thumbnails, download. With one off-by-default switch on the phone, change files there too.

</td>
<td valign="top">

### ✨ Make it yours
App backgrounds (six textures and three slow animated styles), six more card shapes and seven Nerd Fonts bundled in the app. Screens slide in, readings roll when they change, and switches give a short haptic buzz. Everything respects Remove animations.

</td>
<td valign="top">

### 🔒 Tighter by default
Apps and links RemEx opens on your PC run with your normal permissions, not administrator. The phone only opens folders you share, and checks your current Access settings on every request.

</td>
</tr>
</table>

The full 3.0 write-up is in the [release notes](docs/RELEASE-NOTES-3.0.0.md), and every change is in the [changelog](docs/CHANGELOG.md).

### The splash

Every launch opens on one of four scenes. Pick yours in Personalize.

| Scene | What you see |
|---|---|
| **Live Handshake** *(default)* | RemEx starting up and finding your PC, beat by beat. |
| **Original Scan** | A command deck: perspective grid floor, falling data columns and scanlines, with shockwave sweeps on every beat. |
| **Cosmic Zoom** | Flying through a nebula, three star layers stretching into warp streaks as the mark assembles. |
| **Pong** | A phosphor CRT court with glowing rails, heating up through the rally until the mark lands. |

All four share one shader on Android and the PC, and Original Scan, Cosmic Zoom and Pong settle on a still frame when Reduced motion is on.

## Get started in five minutes

| | Step |
|---|---|
| **1** | **Install the Android app** from [**Google Play**](https://play.google.com/store/apps/details?id=com.clindsay94.remex) (package `com.clindsay94.remex`). Prefer to sideload? The APK is on [GitHub Releases](https://github.com/clindsay94/RemEx/releases/latest), see [sideloading on Samsung](#sideloading-on-android-samsung-notes). |
| **2** | **Install the PC agent** from [GitHub Releases](https://github.com/clindsay94/RemEx/releases/latest) (table below). |
| **3** | **Pair.** Open the agent on the PC and RemEx on the phone, on the same Wi-Fi. The PC shows a 6-digit PIN (it expires in 2 minutes), you type it into the phone, done. While no phone is connected, **Pair a phone** on the PC's Home screen opens Settings with the QR code and PIN ready. Full walkthrough in [docs/INSTALL-ANDROID.md](docs/INSTALL-ANDROID.md#first-pairing). |

| Platform | Download | Size |
|---|---|---|
| **Windows** | `RemEx-v4.0.1-Setup.exe` (Inno Setup, installs to run elevated for input and power control, includes FFmpeg) | 97 MB |
| **Android** | `RemEx-V4.0.0-release.apk` (sideload) | 43 MB |
| **Linux x64** | `remex-agent-v4.0.1-linux-x64.tar.gz`, see [Linux install](docs/LINUX_INSTALL.md); install your distro's `ffmpeg` package for the phone window | 71 MB |

**Requires:** Android 14 or newer on the phone, a Windows or Linux PC, and both on the same network. To reach your PC from elsewhere, run [Tailscale](https://tailscale.com) on both ends, because RemEx has no relay of its own.

```mermaid
sequenceDiagram
    participant Phone as Android (client)
    participant PC as remex.agent (host)
    Phone->>PC: discover on LAN
    Phone->>PC: ECDH P-256 key exchange
    Note over PC: PC displays a 6-digit PIN, expires in 2 minutes
    Phone->>PC: type PIN, confirm
    PC-->>Phone: SPKI certificate pin (stored for future connections)
    Phone->>PC: WSS /ws (control), WSS /ws/desktop (video), TCP+TLS :8338 (scripts)
```

### Upgrading from 3.1

Install the new PC app over the old one. Your settings, paired phones and layout stay, and nothing about pairing or certificates changed, so you don't pair again. Update the PC and the phone together: a phone from before 4.0 still works with the new PC app, but it isn't listed in the phone window.

## Everything it does

<details>
<summary>The full feature list</summary>

- Phone window: your phone's screen in a floating window on the PC, with optional mouse and keyboard control (off by default, whole-screen sharing only)
- Remote desktop screen streaming (H.264, on-demand keyframes, configurable and rate-limited fps), with remote input including stylus and two-finger scroll
- Routines: arrive or leave home, NFC tap, or PC sensor thresholds, run on the phone or on the PC itself
- Live sensors as an editable grid, pinned sensors shared between phone and PC, and alert rules that notify your phone
- One folder tree for phone and PC, previews, and SHA-256 fingerprints that show a file arrived intact
- File transfer both ways: whole folders, name-collision handling (Replace, Keep both, Skip, apply to all), speed and ETA, and browsing and optionally changing your phone's shared folders from the PC
- App launcher (allowlisted, no arbitrary or network paths) and a Processes page
- Power controls with a countdown, Wake-on-LAN without typing a MAC address
- Clipboard sync, phone to PC
- Welcome-back moments when your PC or phone reconnects, and an optional offer to lock the PC when your phone leaves
- Multi-monitor support, including monitors placed above or left of the origin
- The PC's logs and diagnostics, readable from the phone
- Personalize: seed-based colour palettes with a colour wheel and live preview, Material You dynamic colour, backgrounds, card shapes, Nerd Fonts, splash scenes (or a random one), motion and haptics
- Paired-device management: rename or unpair from Settings, tap to connect from the phone
- First-run tutorial on both apps and a Home-screen readiness check (admin rights, certificate, firewall, start at sign-in)
- Localized in 9 languages on the PC (en, es, fr, hi, id, pl, pt-BR, tr, uk); the phone app adds 40 more, machine-translated by Google Play
- No analytics or crash-reporting SDK in the phone app

</details>

## Sideloading on Android (Samsung notes)

If you install the APK from [GitHub Releases](https://github.com/clindsay94/RemEx/releases) instead of Google Play:

- Android will prompt once to allow installs from the source you opened the file with ("unknown sources"), as it does for any APK not installed through Play.
- Samsung phones also ship **Auto Blocker**, which can block sideloaded installs by default. If the install is silently refused, check Settings → Security and privacy → Auto Blocker and allow the install (or turn it off for the install).
- Sideloaded builds don't update themselves. Come back to Releases for the next version, or switch to Play.

See [docs/INSTALL-ANDROID.md](docs/INSTALL-ANDROID.md) for the full walkthrough.

## How it talks to your PC

```mermaid
flowchart LR
    A[Android app] -- "WSS /ws :5005<br/>telemetry, pairing, files" --> P[remex.agent]
    A -- "WSS /ws/desktop :5005<br/>H.264 / MJPEG" --> P
    S[external script] -- "TCP+TLS :8338<br/>paired clientId required" --> P
```

| Channel | Port | Carries |
|---|---|---|
| `WSS /ws` | 5005 | telemetry, power control, pairing, file transfer |
| `WSS /ws/desktop` | 5005 | remote desktop video (H.264/MJPEG) |
| `TCP+TLS` | 8338 | external script ingress, requires a paired client ID |

Pairing is ECDH P-256 key exchange plus a 6-digit PIN shown on the PC and typed on the phone, then SPKI certificate pinning for every connection after that, over TLS 1.3 (1.2 accepted). There's no cloud relay, no account, and no telemetry leaves your network. See [docs/SECURITY_EXPLAINED.md](docs/SECURITY_EXPLAINED.md) for how it works and [docs/SECURITY.md](docs/SECURITY.md) for the reporting policy.

## Building from source

```powershell
git clone https://github.com/clindsay94/RemEx.git
cd RemEx
./build-remex.ps1 -Target all -Config release   # PC + Android, one command
./scripts/verify.ps1                             # clean build + .NET test suite, writes a receipt
./scripts/verify.ps1 -Scope all                  # plus Android release tests and lintRelease
./scripts/verify.ps1 -Check                      # does the last receipt still match the code on disk?
```

<details>
<summary>Toolchain versions and project layout</summary>

- .NET SDK 10.0.x, Avalonia 12.1.1 (`remex.desktop`)
- Kotlin 2.3.21, AGP 9.2.1, Gradle 9.4.1, JDK 17, Compose UI 1.12.0-beta02 with Material3 1.5.0-alpha24 (`remex.android`)
- `remex.core`, shared protocol/models (`RemexMessage`, `DesktopMeta`, `TelemetryPayload`), targets `net10.0` and `net10.0-android`
- `remex.agent` / `remex.agent.windows` / `remex.agent.native.linux`, the PC host and its platform backends
- `remex.desktop`, Avalonia UI (Personalize, dashboard, tray)
- `remex.android`, the Kotlin/Compose client
- `remex.branding`, shared branding assets and the splash scenes
- `installer/`, Inno Setup (`RemEx.iss`) for Windows (bundles FFmpeg, LGPL, for the phone window's video), packaging scripts for Linux. On Linux the phone window needs your distro's `ffmpeg` package
- `*.tests` projects per component, plus `remex.desktop.render.tests` for UI screenshot/automation checks

Full build docs: [docs/BUILDING.md](docs/BUILDING.md). CI runs on GitHub Actions: `.github/workflows/dotnet.yml` builds and tests Windows + Linux on every PR to main, and `.github/workflows/localization-check.yml` checks all 9 languages for missing, stale, unused, or format-mismatched keys.

</details>

## Contributing

See [docs/CONTRIBUTING.md](docs/CONTRIBUTING.md) and [docs/CODE_OF_CONDUCT.md](docs/CODE_OF_CONDUCT.md). This repo is developed with Claude Code; [.claude/CLAUDE.md](.claude/CLAUDE.md) has the project rules (architecture invariants, the verification gate, coding conventions) if you're pairing an agent with it.

> [!WARNING]
> Read [docs/REGRESSION-GUARDS.md](docs/REGRESSION-GUARDS.md) before touching capture, the remote-desktop stream/pacing, the Android H.264 decoder, SurfaceView zoom/pan, pairing/trust, or the session guard. Every rule in there exists because breaking it reintroduced a real failure that showed up as silence, a black screen, a dead stream, a bricked pairing, with no log line pointing back at the cause.

## Reporting a security issue

Please don't open a public issue for a vulnerability. See [docs/SECURITY.md](docs/SECURITY.md) for how to report privately.

## Docs index

| Doc | What's in it |
|---|---|
| [docs/RELEASE-NOTES-4.0.0.md](docs/RELEASE-NOTES-4.0.0.md) | Readable summary of everything in 4.0 |
| [docs/RELEASE-NOTES-3.1.0.md](docs/RELEASE-NOTES-3.1.0.md) | Readable summary of everything in 3.1 |
| [docs/RELEASE-NOTES-3.0.0.md](docs/RELEASE-NOTES-3.0.0.md) | Readable summary of everything in 3.0 |
| [docs/CHANGELOG.md](docs/CHANGELOG.md) | Full changelog, all versions |
| [docs/INSTALL-ANDROID.md](docs/INSTALL-ANDROID.md) | Google Play, sideloading, Auto Blocker, first pairing |
| [docs/ANDROID_SETUP.md](docs/ANDROID_SETUP.md) | Android dev environment / SDK setup |
| [docs/LINUX_INSTALL.md](docs/LINUX_INSTALL.md) | Linux agent install and dependencies |
| [docs/BUILDING.md](docs/BUILDING.md) | Full build instructions, all platforms |
| [docs/ARCHITECTURE-HOST.md](docs/ARCHITECTURE-HOST.md) | PC agent architecture |
| [docs/API_CONTRACTS.md](docs/API_CONTRACTS.md) | Message/protocol contracts between client and host |
| [docs/FILE_SHARING.md](docs/FILE_SHARING.md) | File transfer design |
| [docs/SECURITY.md](docs/SECURITY.md) | Vulnerability reporting policy |
| [docs/SECURITY_EXPLAINED.md](docs/SECURITY_EXPLAINED.md) | How pairing, pinning, and the channels work |
| [docs/CONTRIBUTING.md](docs/CONTRIBUTING.md) | How to contribute |
| [docs/CODE_OF_CONDUCT.md](docs/CODE_OF_CONDUCT.md) | Code of conduct |
| [docs/REGRESSION-GUARDS.md](docs/REGRESSION-GUARDS.md) | Guards against known silent-failure regressions |
| [docs/FAQ-PARITY.md](docs/FAQ-PARITY.md) | Developer doc: the 22 FAQ questions both apps must answer, and the parity rule |
| [docs/ASYNC_GUIDELINES.md](docs/ASYNC_GUIDELINES.md) | Async coding conventions |
| [docs/NULL_SAFETY_GUIDELINES.md](docs/NULL_SAFETY_GUIDELINES.md) | Null-safety conventions |
| [docs/VALIDATION_GUIDELINES.md](docs/VALIDATION_GUIDELINES.md) | Input validation conventions |
| [.claude/CLAUDE.md](.claude/CLAUDE.md) | Project rules for coding agents |

## License

MIT. See [LICENSE](LICENSE).
