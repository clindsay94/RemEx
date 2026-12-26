# Host Architecture (PC side)

> **Status: current (2026-12, RemEx 4.0).** The PC side is **one process** —
> `remex.agent` — that contains both the dashboard UI and the embedded host. It runs **inside the
> signed-in user's interactive desktop session, always elevated**. There is **no Windows Service, no
> systemd unit, no Session 0, and no named-pipe IPC**. The `remex.desktop` folder is a legacy library
> compiled into `remex.agent`, not a separate client. A short history of the previous two-plane design
> is preserved at the end of this document.

## One process, elevated, in your session

`remex.agent` is the entire PC side. It hosts the ASP.NET Minimal-API + WebSocket + mDNS server,
performs screen capture and input injection, gathers telemetry, and renders the Avalonia dashboard —
all in a single process.

| Platform | How it starts | Privilege | Config location |
|---|---|---|---|
| **Windows** | Task Scheduler **logon task** `RemEx` (`LogonType=InteractiveToken`, `RunLevel=Highest`), registered by `scripts/autostart-remex.ps1` (a uiAccess-signed host is started through `rundll32`, because Windows refuses to start it directly). Manifest declares `requestedExecutionLevel=requireAdministrator`. | Elevated (high integrity), no UAC prompt at sign-in | Machine-wide `ProgramData` + `HKLM` for security-sensitive state (`cert.pfx`, `paired_clients.json`, `CaptureBackendPreference`) |
| **Linux** | XDG **autostart** entry `~/.config/autostart/remex-agent.desktop` (`Exec=… --minimized`), installed by `installer/linux/agent-install.sh` to `~/.local/share/remex-agent`. | Per-user session, not elevated | Per-user `~/.local/share/Remex/` (`cert.pfx`, `paired_clients.json`) |

### Why one elevated in-session process

Two Windows facts force this shape, and merging the old planes resolved both root causes of the
"host won't stream / cursor unusable in an elevated window" bugs:

- **Capture needs an interactive session.** DXGI Desktop Duplication and Windows.Graphics.Capture
  (WGC) both require a real interactive session — a Session-0 service structurally *cannot* capture or
  inject into the interactive desktop.
- **Input needs to out-rank the target window.** Windows UIPI silently drops input from a
  lower-integrity process aimed at a higher-integrity window. Running elevated (HIGH integrity) via the
  user's linked full-admin token lets `SendInput` reach even "Run as administrator" windows.

Because the UI and host share one process, they talk through **in-process dependency injection**
(`EmbeddedHostServiceLocator`) — there is no `RemExLocalIPC` / `RemExHostControl` pipe or
`LocalIpcServerService` to secure anymore. That whole cross-process attack surface is gone.

### Why elevation is load-bearing (never weaken it)

The machine-wide `cert.pfx` and `paired_clients.json` are protected by an ACL granting **FullControl to
LocalSystem + Administrators only, with inheritance disabled**. An elevated token retains that access,
so **existing pairings survive across restarts with no re-pair**. A medium-integrity (non-elevated)
start would get Administrators as *deny-only*, fail to read `cert.pfx`, and brick every SPKI-pinned
pairing. `CertificateService` includes a brick canary: it logs `Critical` and refuses to regenerate
when an existing `cert.pfx` is present but unreadable.

### What RemEx's children inherit (RemEx-pp4cm.2)

RemEx stays elevated, but the apps, links and folders it opens for the user do not. Every user-facing
launch (the app launcher from the phone, the Apps page or a routine; the Home/About links; the logs
folder) goes through `UserLauncher.Launch` (`remex.desktop/Services/Launching/`), which asks
`IUnelevatedLauncher` first. On Windows that is `WindowsUnelevatedLauncher`
(`remex.agent/Services/Launching/`):

- **Programs** (`.exe`, and `.lnk` shortcuts that point at one) start with `CreateProcessWithTokenW`
  and a copy of the desktop shell's (Explorer's) normal, medium-integrity token.
- **Everything else** (web links, documents, folders) is handed to the running shell through
  `IShellWindows` → desktop `IShellView` → `IShellDispatch2.ShellExecute`, so it opens inside Explorer.

Before either route, the shell's own token is checked: an elevated Explorer or one in another session
is not a normal-permission source. The fallback to the old elevated shell-execute launch is narrow:
only when the target asks for administrator rights (the program's manifest or compatibility setting
gives `ERROR_ELEVATION_REQUIRED`, or the shortcut has "Run as administrator" ticked), when no shell
exists at all (`GetShellWindow` is null), or when a launcher-list PROGRAM can't take the token route
(command line over 1024 characters, Secondary Logon unavailable, unusable shell token). A link,
document or folder NEVER falls back: if Explorer doesn't answer it is retried once, then opened as
`explorer.exe "<target>"` with the shell's token, and if that fails too the user sees "Couldn't open
it" (`UserLaunchFailedException`, `UserLauncher.LaunchOrNotify`) instead of an administrator browser. Validation (the launcher allowlist and the network-path
guard in `AppLauncherService`) runs first and is unchanged. Linux registers a pass-through and launches
exactly as before. Internal helper processes (schtasks, netsh, PowerShell, ffmpeg) are not
user-facing and still start directly.

## What the host serves

One Kestrel listener (HTTPS, TLS 1.2/1.3, port 5005 by default) plus a separate TCP listener. The
phone opens every connection; the PC never dials out. Wiring is in `remex.agent/HostBootstrapper.cs`.

| Surface | Used for |
|---|---|
| `/ws` | Control channel: pairing, telemetry, power, file requests, phone window control messages |
| `/ws/desktop` | Remote desktop: the PC's screen to the phone, input back |
| `/ws/files` | File transfer data |
| `/ws/phone-screen` | Phone window: the phone's screen to the PC, control input back |
| `GET /`, `GET /pairing-qr` | Unauthenticated health check; host ID, port and certificate pin for pairing |
| TCP + TLS 8338 (`Remex:CommandPort`) | External scripts, gated by a paired `clientId` |

Message shapes and admission rules are in [API_CONTRACTS.md](API_CONTRACTS.md).

Besides capture, input and telemetry, the same process runs routines (`Services/Routines/`), sensor
alerts and read-only diagnostics for phones (`Services/Alerts/`, `Services/Diagnostics/`), browsing a
paired phone's files (`PhoneFileRelay`), the record of who is viewing the screen, with **Stop**
(`DesktopSessionRegistry`), and an opt-in, Windows-only keep-awake while a phone is connected
(`Services/Session/`).

## The phone window

The reverse of remote desktop: the phone's screen in its own window on the PC. It starts from the card
on the PC's Remote Desktop page, or from the phone offering to share.

1. The PC sends `phone_screen_request` down the phone's `/ws` session with a single-use token, and the
   phone's owner accepts or declines on the phone.
2. The phone opens `/ws/phone-screen`. There is no loopback bypass: the host checks for a paired
   `clientId`, proof of the pairing secret, then the token.
3. The phone sends H.264. `PhoneScreenSessionService` (`remex.agent/Services/PhoneScreen/`) reads it
   and decodes it through an `ffmpeg` process (`Services/Video/FFmpegH264Decoder.cs`; see
   [BUILDING.md](BUILDING.md#ffmpeg)).
4. `PhoneWindow` (`remex.desktop/Views/`) draws the frames. It reaches the session in-process through
   `IPhoneScreenService`.

Mouse and keyboard control travels back as `phone_screen_input` on the same uplink. It works only if
the phone's owner has turned on **Let your PC control this phone**, which uses an Android
accessibility service. There is one phone screen session per PC.

## Discovery and port binding

`HostBootstrapper` writes the actually-bound port into `Host:Port`; `MdnsAdvertisingService`
advertises that real port over `_remex._tcp`; and the Android `NsdDiscoveryManager` reads
`service.port` from the NSD resolve callback rather than assuming `5005`. This keeps discovery correct
even if the default port is already in use.

---

## History: the former two-plane design (superseded)

> Kept so the *reasons* the split existed are not lost.

**Decision (2026-06, since superseded):** originally RemEx ran a headless `remex.agent` **Windows
service / systemd unit** (the "command plane" — power commands, telemetry, WOL, pairing, available
from boot / pre-login) **plus** an embedded host inside a separate `remex.desktop` client (the
"interactive plane" — remote desktop streaming and input, available after login). The two were kept
separate because a user-session process cannot run before login, while a Session-0 service cannot
stream or inject into the interactive desktop.

**Why it was merged (RemEx-aep):** the split's only unique capability was **pre-login power control**,
which was reclassified as a non-goal on both platforms. Removing it collapsed the two planes into one
elevated in-session process, which simultaneously fixed the capture-in-Session-0 and UIPI-input
failures above and deleted an entire class of cross-session IPC bugs. The former Session-0 service, its
`RemExLocalIPC` / `RemExHostControl` pipes, `AgentCoordinator`, `HostControlServer/Client`,
`InteractiveDesktopHostLauncher`, `SessionBridgingCommandService`, and `WindowsActiveSession` were all
removed. On upgrade, the installer uninstalls any leftover `RemexHost` service / `remex-host.service`
and migrates the certificate into the new store SPKI-intact.
