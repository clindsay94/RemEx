# SPEC: Phone window, the phone's screen on the PC with control (RemEx-lycq5)

Status: design approved by Connor 2026-12-09. Nothing is built. This revision replaces the 2026-10-20 text; the
transport, capture and threat model carry over, the PC surface and the feature set are new. Sibling: RemEx-dffoc
(PC-to-PC remote desktop) shares the PC-side H.264 decoder in §7.

## Decisions

Connor, 2026-12-09:
- **The phone's screen lives in its own floating window**, not inside the main RemEx window. The Remote desktop page
  only carries a card that opens it and holds its settings. This supersedes the "Phone segment of a hub" decision.
- **Uses, all four in scope:** chat and type, use phone-only apps, keep an eye on the phone, move things across.
- **Screenshots: yes, on click only.** A button copies the current frame to the PC clipboard and can save a PNG.
  Nothing is written unless the button is clicked. Supersedes old D13.
- **Whole-screen capture by default, one tap.** RemEx names the asking PC, then Android's dialog shows only Start.
  A phone setting brings the single-app picker back for view-only sessions. Control always needs the whole screen.
  Supersedes old D9.

- **One Android build, control included on Play.** The accessibility service ships in every build and is declared
  to Google Play properly (Play Console declaration, in-app disclosure with consent, the review video). Supersedes
  the 2026-10-20 "Play view-only, sideload control" split. Google's review is discretionary, so §8.1 keeps a build
  switch that drops the service if Play refuses it.

Connor, 2026-10-20, still binding:
- **FFmpeg ships in the Windows installer** as an LGPL build. Linux uses the distro package.
- A second phone-opened socket carries the stream. Stop on keyguard, not configurable. One stream per PC at a time.

Defaults chosen in this revision (say so if any is wrong):
- Summon hotkey Ctrl+Alt+P, changeable, Windows first (§6.3).
- Idle rules in §9.
- The window is excluded from RemEx's own PC screen capture only if that turns out to be needed (§6.5).

## 1. Summary

A paired phone's screen shows live in a floating "phone window" on the PC. Once the phone's owner turns control on,
the PC's mouse and keyboard drive the phone: taps, swipes, Back/Home/Recents and real key-by-key typing. Files dropped on the window go
to the phone, text copies both ways, and a button grabs a screenshot.

The direction rule is unchanged: the phone opens every socket. The PC only sends requests down a phone's existing,
proven, non-loopback `/ws` session. The phone's owner consents on the phone for every session. Nothing here adds a
PC-side client, a loopback client, or a change to pairing or the envelope.

Approaches rejected: ADB/scrcpy-style control (needs debugging enabled, the PC opens the connection, unusable for
normal users) and WebRTC (a heavy native dependency on both sides that nothing else in RemEx uses).

## 2. What Android will not allow (state these in the UI, do not work around them)

- **Consent every session.** On Android 14+ the system "start sharing" dialog is single-use and cannot be
  remembered. `minSdk` is 34 (`remex.android/app/build.gradle.kts:138`), so this applies to every device.
- **Stops on lock.** Android 15 QPR1+ stops projection itself when the phone locks; RemEx stops on keyguard on
  every version. The PC can never unlock the phone, and input is refused while it is locked.
- **The phone's screen stays on** while it is mirrored.
- **Hidden content.** Android 15+ hides notification text and password fields from the stream, and hides apps that
  post a one-time-code notification. `FLAG_SECURE` windows (banking, password managers) are black. Taps still land.
- **Control needs an accessibility service.** Play allows that for apps that are not accessibility tools, but only
  with a declaration, an in-app disclosure and a review Google can refuse (§8.1).

## 3. Transport: a second phone-opened socket, `/ws/phone-screen`

Precedent is `/ws/files` (`remex.agent/HostBootstrapper.cs:945`, auth `EvaluateFilesAuth` `:1126`), not
`/ws/desktop`. Phone side: the pinned OkHttp client in `remex.android/.../service/FileTransferChannelClient.kt`
(`ChannelTarget` `:92`, `ensureConnected` `:387`, SPKI check `:687`).

Not on `/ws`: it is a JSON text channel shared by telemetry, power, pairing and file control; 30 fps of base64
video would contend with all of them. Not on `/ws/desktop`: every guard on it assumes the PC produces frames and
the phone consumes them (REGRESSION-GUARDS: `PrecisionPacer`, `StreamSerial`, "Keyframe throttle cooldown"), and
`EvaluateDesktopAuth` (`HostBootstrapper.cs:1055`) has a loopback bypass that is wrong for an uplink. A new endpoint
leaves those guards untouched.

Pacing: the phone's encoder emits one access unit per captured frame. The PC does not pace. It decodes as frames
arrive, keeps a bounded backlog (6, drop-oldest, the `MAX_INPUT_BACKLOG` pattern in
`ui/screens/H264StreamDecoder.kt:16`), and asks for a keyframe on overflow or decoder restart.

### 3.1 Uplink admission (all four, in this order)
1. Non-loopback only, no bypass. A loopback attempt gets 403 and a log line.
2. The `clientId` query parameter is paired (`PairedClientRegistry.IsClientPaired`).
3. Proof-of-possession challenge, the same helper `/ws/files` uses.
4. The `token` query parameter matches a pending offer for that clientId in a new `PhoneScreenOfferRegistry`:
   32 random bytes base64url, single use, 90 s expiry, one pending offer per clientId.

### 3.2 Starting a session
- **PC asks.** PC sends `phone_screen_request` (carrying a fresh token) down `/ws`; the phone answers
  `phone_screen_response`.
- **Phone offers** (Quick Settings tile or the Home card). Phone sends `phone_screen_offer {offerId}` up `/ws`; the
  PC replies with a normal `phone_screen_request` whose `inReplyTo` is that offerId, and the flow continues as above.
  The token is still minted by the PC, so admission is identical. The PC opens the phone window when it accepts.

### 3.3 Messages (every new type carries the `phone_screen_` prefix)

On `/ws`, PC to phone, relayed only to a session with `IdentityProven`
(`remex.agent/Services/ClientSessionRegistry.cs:76`) that is not loopback, via `TrySendAsync` (`:308`):
- `phone_screen_request` `{requestId, inReplyTo?, streamToken, pcName, wantsControl, maxFps, maxLongEdge, bitrateKbps}`
- `phone_screen_stop` `{sessionId}`

On `/ws`, phone to PC, counted only when the `PhoneFileRelay.TryDeliverReply` checks pass
(`remex.agent/Services/FileTransfer/PhoneFileRelay.cs:167`: sender proven, non-loopback, still paired, and the
requestId was sent to this sender):
- `phone_screen_offer` `{offerId}` (the one type that is not a reply; rate limited to one per 5 s per phone)
- `phone_screen_response` `{requestId, accepted, reason, capabilities: {control, typing, apps, copy}}`; `reason` is
  `declined`, `busy`, `unsupported`, `locked`, `battery` or `thermal`
- `phone_screen_state` `{sessionId, state: started|stopped, reason}`

On `/ws/phone-screen`:
- Text, phone to PC, before the first frame and on every change: `phone_screen_meta`
  `{sessionId, streamSerial, width, height, rotation, fps, bitrateKbps, encoderName, capturedScope: screen|app}`
- Binary, phone to PC: `PhoneFrameEnvelope` header + one Annex B access unit. The header copies
  `DesktopFrameEnvelope` (`remex.core/Models/DesktopFrameEnvelope.cs:18`) with magic `"RPXF"`. `"RDXF"` and `"RDXC"`
  are never reused.
- Text, PC to phone: `phone_screen_keyframe {sessionId}`, `phone_screen_tune {sessionId, fps, bitrateKbps}` (§6.4);
  phase 2 adds `phone_screen_input` (§8.2); phase 3 adds `phone_screen_apps_request`, `phone_screen_launch`.
- Text, phone to PC, phase 3: `phone_screen_apps`, `phone_screen_clip`.

The envelope stays `RemexMessage` with `protocolVersion: 2`. No bump: additive and capability-gated
(REGRESSION-GUARDS: "`protocolVersion` bumps must be coordinated").

### 3.4 Routing to Kotlin (hard guard)
REGRESSION-GUARDS "A new client-bound message type MUST be routed to the phone": a client-bound type is silently
dropped unless `AndroidNativeExports.OnNativeMessageReceived` (`remex.core/Native/AndroidNativeExports.cs:2119`)
forwards it. Add a `phone_screen_` prefix forward beside `file_` (`:2139`), `clipboard_` (`:2155`) and `routine_`
(`:2173`), a matching `onPhoneScreenMessage` callback in `RemexCoreClient.kt` (beside `:49-82`), and register the
types in `MessageAudience.HostToClient` (`remex.core/Messages/MessageAudience.cs:70`). Unit tests cannot prove
delivery; phase 1 acceptance includes a real-device round trip.

## 4. Capture on the phone (MediaProjection)

No MediaProjection or encoder code exists in the app today.

- New `service/ScreenMirrorService`, `foregroundServiceType="mediaProjection"` with
  `FOREGROUND_SERVICE_MEDIA_PROJECTION`, separate from `RemexConnectionService` (`AndroidManifest.xml:347`) so
  stopping the mirror never touches the connection. It must be in the foreground before `getMediaProjection`.
- Consent: `createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay())` by default, so the
  system dialog shows only Start. With the phone setting "Let me pick one app" on and `wantsControl` false, use
  `createConfigForUserChoice()` instead. `capturedScope` in meta tells the PC which it got; the PC disables control
  for `app`.
- The RemEx step in front of the system dialog names the asking PC and states the residual risk (§10) in one
  sentence. Today's consent is an in-app dialog only (`FileConsentDialogHost`, `MainActivity.kt:143`), so a request
  that arrives while RemEx is in the background posts a notification "<PC name> wants to see your screen" that
  opens `MainActivity` on a new open-request (the `RoutineOpenRequests` pattern, `MainActivity.kt:152-157`).
- `MediaProjection.registerCallback` before `createVirtualDisplay`. `onStop` (the system chip's Stop, or any system
  stop) is a clean end: send `phone_screen_state stopped`, close the uplink, stop the service. On
  `onCapturedContentResize` send a new meta; on `onCapturedContentVisibilityChanged(false)` pause frames.
- One stop path: Stop from the notification, the system chip, the PC, the Home card, the tile, a disconnect, the
  keyguard, thermal or battery all call `ScreenMirrorController.stop(reason)`.
- Keyguard: stop on `ACTION_SCREEN_OFF` and whenever `KeyguardManager.isKeyguardLocked`. No resume without a new
  request.
- Start from the phone: a Quick Settings tile "Show on PC" (the app already ships eight tile services,
  `AndroidManifest.xml:82-159`) and a button on the Home PC card (`ui/screens/HomeScreen.kt:534`). Both send
  `phone_screen_offer`. While active the Home card shows "Sharing screen" with Stop beside the peek thumbnail
  (`:615`).

## 5. Encoding on the phone (MediaCodec H.264)

- `video/avc` with `createInputSurface()`; the VirtualDisplay renders into it. Prefer a hardware encoder, fall back
  to `c2.android.avc.encoder` at half bitrate.
- `COLOR_FormatSurface`, VBR, `KEY_I_FRAME_INTERVAL = 2`, no B-frames, `KEY_LATENCY = 0`, realtime priority,
  Baseline or Main profile. SPS/PPS repeat on every keyframe. `phone_screen_keyframe` maps to
  `PARAMETER_KEY_REQUEST_SYNC_FRAME`.
- Presets: Sharp 1920/60/8000, Balanced 1280/30/4000 (default), Battery 960/15/2000 (long edge / fps / kbps).
  Dimensions keep the display aspect and round to multiples of 16.
- Rotation: bump `streamSerial`, send meta, recreate the VirtualDisplay and encoder at the new size, start with an
  IDR. The PC drops frames whose serial is older than the last meta.
- Backpressure: bounded output queue (6). An overflow clears the whole queue, so no delta is left without its
  reference frame; a keyframe that overflows is queued alone, a delta holds until the next keyframe and asks for one
  (RemEx-lycq5.8). Three overflows in 5 s step down one preset and say so in meta.
- `phone_screen_tune`: bitrate changes at once through `PARAMETER_KEY_VIDEO_BITRATE`. The fps cap may need an
  encoder restart; the plan picks the cheapest way that returns to full rate within 300 ms.

## 6. The phone window on the PC

### 6.1 Window
New `remex.desktop/Views/PhoneWindow.axaml` and `ViewModels/PhoneWindowViewModel.cs`. Unlike the watching pill and
border (`WatchingPillWindow.axaml.cs:28`, `WatchingBorderWindow.axaml.cs:27`), this is a normal focusable window
with a taskbar entry, because it takes keyboard input. Phone-shaped, resizable with the stream's aspect locked,
custom chrome with a slim toolbar: Back, Home, Recents, pin (always on top), screenshot, quality, Stop. Bounds and
pin state are remembered per phone in a small store modelled on `TrayFlyoutLayoutStore`
(`remex.desktop/Services/TrayFlyoutLayoutStore.cs:22`). A saved position that is off every current monitor falls
back to the primary screen.

States, each with one plain line of text: no phone connected · ready ("Show my phone") · waiting for the phone ·
live · ended (with the reason and "Try again") · FFmpeg missing (the guidance Remote desktop already shows).
Closing the window stops the session.

### 6.2 Video
`remex.desktop/Controls/VideoSurface`: two `WriteableBitmap`s (Bgra8888), the newest decoded frame written on the UI
thread, swap, one invalidate per render tick. Older frames are dropped, never queued. `Stretch=Uniform`.

### 6.3 Ways in
- Tray menu item "Phone window" (`remex.agent/App.axaml.cs:856-949`).
- A card on the Remote desktop page (`RemoteView.axaml`, `RemoteViewModel.cs:13`): open button, preset, hotkey,
  "keep on top". No new drawer page, so the "five edits" drawer guard is not involved.
- Global hotkey, new `GlobalHotkeyService` (none exists today). Windows: `RegisterHotKey`. Default Ctrl+Alt+P,
  changeable, can be turned off; a clash with another app is reported in the card, not swallowed. Pressing it shows
  and focuses the window, or starts a request to the last-used phone. Linux: no hotkey in this spec (Wayland has no
  portable one, and a second `Remex.Agent --view` launch cannot reach the running instance: `Program.cs:22` holds
  a mutex and there is no activation IPC). Linux keeps the tray and the card; file a bead for the hotkey.
- `--view PhoneWindow` opens it at startup (`remex.desktop/Services/StartupViewArgument.cs`), which is also the
  lever for `ui-verify`.
- The phone offering (§3.2).

### 6.4 Glance mode
When the window is neither focused nor hovered for 5 s, the PC sends `phone_screen_tune` down to 5 fps at a quarter
of the preset bitrate. Focus or hover sends the preset values back and asks for a keyframe. Minimized counts as
glance, plus the idle rule in §9. The window shows no indicator for this; it is a battery measure, not a mode the
user manages.

### 6.5 Interplay with the PC's own stream
While a phone is streaming the PC's screen (`/ws/desktop`), the phone window would show the phone showing the PC.
Detect it (the mirror session's phone is also a desktop-stream viewer) and show a one-line notice in the window
instead of the hall of mirrors. Decide capture exclusion only if this proves insufficient on real hardware.

## 7. Decoding on the PC (shared with RemEx-dffoc)

The PC only encodes today (`remex.agent/Services/RemoteDesktop/FFmpegH264Encoder.cs:12`, `FFmpegDetector` `:174`).

- `remex.agent/Services/Video/IH264Decoder` and `FFmpegH264Decoder`: an ffmpeg child process reading Annex B on
  stdin (`-f h264 -fflags nobuffer -flags low_delay -probesize 32 -analyzeduration 0`) and writing raw BGRA on
  stdout, sized from the caller-supplied width/height. Raw video carries no dimensions, so a size change means a
  restart, driven by `phone_screen_meta`. RemEx-dffoc consumes `IH264Decoder` unchanged.
- The Windows installer bundles an LGPL FFmpeg (RemEx-lycq5.5: pinned in `installer/ffmpeg-bundle.psd1`, see
  `docs/BUILDING.md`) and `FFmpegDetector` looks beside the exe before PATH. Linux keeps the distro package.
- Rejected: FFmpeg.AutoGen (ships libav binaries), Media Foundation (Windows-only), OpenH264 (native lib plus Cisco
  binary terms). Hardware decode (`-hwaccel d3d11va` / `vaapi`) is later.

## 8. Control (phase 2)

### 8.1 Route
`AccessibilityService` is the route: `dispatchGesture` for taps, long press, swipes and pinch; `performGlobalAction`
for Back, Home, Recents, Notifications and Lock. Typing uses the accessibility input-method API (API 33+): the
service sets `FLAG_INPUT_METHOD_EDITOR` and types through `InputMethod.AccessibilityInputConnection`
(`commitText`, `deleteSurroundingText`, `sendKeyEvent`, `performEditorAction`, `setSelection`). This replaces the
old "set the whole text or paste" plan, which stays only as the fallback when no input connection is active.

One build, declared to Play (policy: "Use of the AccessibilityService API", Play Console Help answer 10964491, read
2026-12-09). RemEx is not an accessibility tool, so `isAccessibilityTool` stays false and Play requires:
- the Play Console accessibility declaration, purpose "App functionality";
- a prominent in-app disclosure, shown in normal use before the system settings deep link, separate from every
  other disclosure, saying what the service does and requiring a tap to accept; declining must leave the app usable
  and offer the screen again later;
- a video of opening the app, the full disclosure, the accept path, the decline path, and the feature in use.
Play rejected the first submission (2026-12-16), so the disclosure now names the AccessibilityService API and the
data it accesses (none), and Home offers it in one tap with no menu until the person agrees or declines there
(RemEx-n4fut). Home's row and the Settings switch share one host, `ui/components/ControlOptInHost.kt`, the only
file that records consent or opens Accessibility settings. See `docs/PLAY-ACCESSIBILITY-DECLARATION.md`.
The policy bans services that "autonomously initiate, plan, and execute actions"; RemEx only replays what the
person at the PC does, one input at a time, and the declaration says so.

Keep the service as small as the policy story needs:
- The service config asks for gestures and the input-method flag only. It does **not** set
  `canRetrieveWindowContent`, so it cannot read the screen, and the declaration's "do you collect or share personal
  or sensitive data using the accessibility capabilities" answer is No, which matches the app's "No data collected"
  data safety form. A test parses the service config and goes red if window content is requested.
- Nothing the service does leaves the phone except replies the person at the PC asked for (§9.1 copy).
- **Unverified** until phase 2's first device check: that gestures and input-connection typing both work with
  window content off. If typing needs it, stop and ask Connor before turning it on, because it changes the
  declaration.

If Play refuses: a Gradle property `remex.control=false` removes the service from the merged manifest and reports
`capabilities.control = false`, so a Play update can still ship while the GitHub APK keeps control. No product
flavours. A test parses the merged manifest for both values.

Order: control lands and runs on Connor's phone from the GitHub APK first; the Play declaration is submitted with
the first Play release that carries the service. A Play-installed app is not subject to Android 13's "restricted
settings" block; a sideloaded one is, and the enable flow explains the extra "Allow restricted settings" step.

Opt-in, copying "Let your PC change files" (`data/SettingsManager.kt:950`, read per request in
`service/AndroidFileTransferHost.kt:176`, switch in `ui/screens/SettingsScreen.kt:774`): a DataStore key
`screen_pc_may_control`, off by default, read on every input, never cached per session. The PC enables control only
after this phone reported `control: true` (the `_phoneAllowsChanges` gate, `PhoneFileRelay.cs:600`). While control
is active the notification reads "Your PC is controlling this phone".

> **Amended by phase 2 (2026-12-10, RemEx-lycq5.13).** What was built differs from the text above in two ways:
> - **No typing fallback.** The "set the whole text or paste" fallback is dropped, because it would need to read
>   the field. With no focused field, `key` and `text` wait up to 1.5 s for an input connection, once, then are
>   refused; later keys and text are refused at once until a field is focused or a tap or global action is sent.
>   The service never reads window content or field text: of the input-method calls above it uses only
>   `commitText`, `sendKeyEvent` and `performEditorAction`.
> - **The disclosure is shown every time the switch is turned on**, even when the accessibility service is already
>   enabled, because `screen_pc_may_control` is the only record that it was accepted (`ControlOptIn.kt`). Declining
>   turns control off.

### 8.2 Wire
`phone_screen_input` on the uplink, JSON:
`{sessionId, seq, kind, x, y, x2, y2, durationMs, dy, keyName, meta, text}` with `kind` one of
`tap | longPress | swipe | scroll | pinch | global | key | text`. Coordinates are normalised 0..1 against the meta
size, so rotation never misroutes a tap; every float goes through `CoordinateValidation`
(`remex.core/Validation/CoordinateValidation.cs`). `global` carries `keyName` in
`back | home | recents | notifications | lock`. `key` carries a named key (Enter, Backspace, Delete, arrows, Tab,
Escape) plus `meta`; `text` carries committed characters (max 4096).

> **Amended by phase 2 (2026-12-10, RemEx-lycq5.12).** Three additive wire fields, all inside existing messages
> (no new type, `protocolVersion` stays 2):
> - `phone_screen_input.scale` (end span / start span) for `pinch`, which the field list above had no way to say.
> - `phone_screen_input.streamSerial`, the serial of the meta the input was aimed at; the phone drops a mismatch,
>   so a tap made just before a rotation never lands somewhere else.
> - optional `capabilities {control, typing}` on `phone_screen_meta`, so the phone can withdraw (or grant) control
>   mid-session, for example when Android unbinds the service; absent means unchanged.
>
> And one limit: the phone drops any uplink text message over 16,384 bytes, so the PC splits text into pieces of
> at most 4096 units **and** at most 15 KiB once escaped as JSON. Emoji are escaped at 12 bytes each, so 4096 units
> of them would not fit. `meta` is sent for `key` only. The full contract is `docs/API_CONTRACTS.md` §13.

### 8.3 Mapping in the window
Left button is a live touch: the phone follows the pointer while the button is held, so a click is a tap, a hold is a long press and a drag is a drag (amended RemEx-lycq5.18; first built as a swipe sent on release) · wheel scroll ·
Ctrl+wheel pinch · right click Back · middle click Home. Keyboard goes to the phone while the window has focus:
printable input as `text`, named keys as `key`, Escape as Back. Ctrl+V sends the PC clipboard's text as `text`.
Ctrl+K is reserved for the app palette (§9.1). Nothing else is intercepted: Alt+Tab, the Windows key and the
summon hotkey stay with the PC, so no low-level keyboard hook is needed. This is the first input-forwarding
control in the PC app; there is no precedent to copy.

> **Amended by phase 2 (2026-12-13, RemEx-lycq5.17).** The window after its first round of use:
> - **Mouse buttons.** Right click is a long press where it was clicked (no `durationMs`, so the phone's 600 ms),
>   middle click Home, mouse back button Back, mouse forward button Recents. Each of those four can be set to long
>   press, Back, Home, Recents, Notifications, phone search or nothing, from the window's Mouse buttons menu, and
>   is saved in `phone_window.json`. The left button is never remappable. Every choice still needs control.
> - **`allApps`.** A sixth `global` name (§8.2), the phone's app search. Ctrl+F on the focused picture sends it, and
>   so can a mouse button. A phone from before this amendment refuses the name as invalid; nothing else changes.
> - **Phone-shaped frame.** No system frame: a rounded body with a thin bezel on a transparent window, the
>   picture's corners rounded, and Recents, Home and Back drawn in the chin below the picture, in Samsung's order.
>   The bezel moves the window; the edges still resize it, held to the picture's aspect as the drag happens.
>   Where the platform has no transparency, the window behind the body is painted opaque.
> - **Screen-only mode.** Hides the title row, the toolbar and the navigation row; a quiet button just outside the
>   body's top-right corner brings them back. Saved. The bezel still moves the window and Alt+F4 still closes it.
> - **Tab.** The PC always sent it while control is on; it reaches only a focused field on the phone (§8.1). While
>   control is on, a Tab the gate refuses is still kept by the picture, so focus never leaves it for the toolbar.

## 9. Moving things across (phase 3) and idle rules

### 9.1 Features
- **File drop.** Files dropped on the window are sent to that phone through the path behind the File Transfer
  page's drop (`remex.desktop/Views/FileTransferView.axaml.cs:127`, `EnqueueUploads`) and the tray's
  `SendFilesToPhoneAsync` (`TrayFlyoutViewModel.cs:615`). The plan confirms the per-phone service entry point.
- **Paste into the phone.** Ctrl+V, from phase 2.
- **Copy from the phone.** Ctrl+C sends `phone_screen_input` with `kind: copy` (a kind added in this phase); the service
  reads the selection through the input connection (`getSurroundingText`; no window content, see §8.1) and
  replies `phone_screen_clip {text}`; the PC puts it on the clipboard through `IHostClipboard`
  (`remex.core/Services/Clipboard/IHostClipboard.cs`). It therefore works in text fields only; anywhere else it
  returns nothing and the window says so. The existing phone-started clipboard sync (`ClipboardPush`, `ClipboardRequest`)
  is unchanged.
- **Screenshot.** The button copies the current decoded frame to the PC clipboard; Shift+click saves a PNG to
  Pictures/RemEx. No other path writes a frame. The phone's consent step says the PC can take screenshots.
- **App palette.** Ctrl+K lists the phone's launchable apps (label and icon, from a `<queries>` MAIN/LAUNCHER
  filter, no `QUERY_ALL_PACKAGES`), filters as you type, Enter opens the app on the phone. The list comes
  from the package manager, not from the accessibility service.
  **Unverified:** that Android lets the app start another app's activity from the background while its
  accessibility service is enabled. Phase 3 opens with a device spike; if it fails, the palette falls back to
  opening the app drawer.

### 9.2 Battery, thermal, idle
- Thermal SEVERE steps down to Battery; CRITICAL stops with `thermal`.
- Below 15% and not charging the response is `battery` unless the owner overrides on the phone; stop at 5%.
- Phone setting "Keep the screen on while sharing", on by default. Without it the phone's own timeout locks it and
  ends the session.
- Idle stop: on battery, 30 min without PC input in view-only or 10 min in control. While charging with the window
  visible there is no idle stop. Minimized or hidden for 5 min stops in every case.
- LAN and Tailscale only, as today. A metered network gets a warning line, not a block.

## 10. Threat model

Assets: everything on the phone's screen (messages, codes unless hidden by Android, banking unless `FLAG_SECURE`),
and in phase 2 the ability to act as the owner.

Attackers: a compromised PC (malware with the agent's elevation, or a person at the unlocked PC); a local
non-elevated process on the PC; a second paired phone; a LAN peer.

Mitigations:
- Consent on the phone for every session through the system dialog, which the PC cannot accept. The RemEx step
  names the asking PC. No "trusted PC" shortcut and no accessibility click on the system dialog, ever.
- The uplink refuses loopback and unproven sessions with no bypass, and the token is per clientId and single use,
  so a local PC process cannot plant a fake phone screen and a second phone cannot answer for the first.
- Stop on keyguard: a phone in a pocket never streams.
- Control is a separate off-by-default switch, re-read per input, behind its own disclosure and consent screen, unable to read the screen, refused on the lock
  screen, and unable to unlock the phone. App launch and copy ride the same switch.
- Visible indicators: the system projection chip, RemEx's notification with Stop, the Home card, and different
  notification text in control mode.
- One pending request per phone with a 90 s expiry, and one offer per 5 s, so neither side can spam the other.
- PC side: frames stay in memory; the only write is a screenshot the user clicked for.

Residual risk: a compromised PC during a consented session sees what the owner sees and, with control on, can act.
The consent step says this in plain words.

## 11. Phased delivery

Each phase is one implementation plan with its own child beads under RemEx-lycq5, created when that plan is
written. Units inside a phase run in parallel and none closes before the phase's join lands ("put the join in the
first half").

### Phase 1: view
- **1A Core protocol.** Message records, `PhoneFrameEnvelope`, `HostToClient` registration, the `phone_screen_`
  native forward and Kotlin callback, validation (dims 1..8192, rotation in {0,90,180,270}, fps 1..120).
  NativeAOT rules apply: `[JsonSerializable]` plus a context for every type, no reflection.
  Acceptance: envelope round trip and corrupt-header tests; a test that every `phone_screen_*` host-to-client type
  is forwarded; a Kotlin test that the callback fires.
- **1B Phone.** `ScreenMirrorService`, `ScreenMirrorController`, `ScreenMirrorEncoder`, `PhoneScreenUplink`, the
  consent step and background notification, the tile, the Home card state, `phone_screen_tune` handling.
  Acceptance: controller state machine (every stop reason ends in one stopped state; a request while busy answers
  `busy`; keyguard refuses start and stops a running session); encoder config (multiple of 16, preset mapping);
  the uplink refuses a blank token or missing pin before connecting. Strings go in `values/strings.xml`, then
  `uv run python scripts/import_play_translations.py --fill-english`.
- **1C PC.** `PhoneScreenOfferRegistry`, `PhoneScreenRelay`, the `/ws/phone-screen` map with §3.1 admission,
  `FFmpegH264Decoder`, FFmpeg in the installer, `VideoSurface`, `PhoneWindow`, bounds store, tray item, Remote
  desktop card, `GlobalHotkeyService`, glance mode, §6.5 notice.
  Acceptance, defect-injected: a loopback uplink admitted goes red; a token for phone A presented by phone B goes
  red; a reply from an unproven session goes red; token reuse goes red. The decoder decodes a checked-in 10-frame
  Annex B fixture to the expected size and skips with a stated reason when ffmpeg is absent. Bounds store: an
  off-screen saved position falls back. Hotkey: a registration failure surfaces as a message. No
  `ConfigureAwait(false)`; `Guard.NotNull`; strings through `Localization/`.
- **1D Join.** On real hardware: the picture shows on the PC within 3 s of Start; rotation stays upright; the
  system chip's Stop ends the window's stream within 2 s; glance returns to full rate within 300 ms; the tile starts
  a session. `docs/API_CONTRACTS.md` gets a "Phone screen" section, `docs/REGRESSION-GUARDS.md` a guard
  "`/ws/phone-screen` admits no loopback and no unproven session; replies count only from the phone asked",
  `docs/CHANGELOG.md` an entry. `./scripts/verify.ps1 -Scope all` VALID. Windows verified; Linux under WSL as far
  as it goes, with a bead for what could not be checked.

### Phase 2: control
`RemexControlService` (`isAccessibilityTool=false`, purpose stated in its description, no window content); the
`remex.control` build switch; gesture, global-action and typing dispatch; the "Let your PC control this phone"
switch with its disclosure and consent screen (accept and decline paths) and the restricted-settings help; pointer
and keyboard forwarding in `PhoneWindow`; control toolbar buttons; the Play Console declaration text and the review
video script in `docs/`.
Acceptance, defect-injected: PC input before the phone said `control: true` goes red; the service config requesting
window content goes red; with `remex.control=false` the merged manifest has no accessibility service (a test parses
both values); input while locked is dropped; an `app`-scoped session refuses control; declining the disclosure
leaves the switch off. On device: tap, swipe, long press, Back/Home/Recents, typing with Backspace and Enter in a
chat field, Ctrl+V paste. Submitting the declaration to Play is Connor's step and needs his go-ahead.

### Phase 3: move things
App-launch spike first, then file drop, copy from the phone, screenshot, app palette.
Acceptance: a dropped file arrives on the phone it was dropped on and no other; copy with no selection reports
nothing rather than stale text; screenshot writes only on click; the palette lists and launches on device.

### Later, each its own bead
Audio (needs a PC audio output dependency that does not exist), hardware decode, the Linux hotkey, dimming the phone while it is mirrored, phone notifications on the PC.
