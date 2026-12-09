# Phone window, phase 1 (view): implementation plan

> **For agentic workers:** execute in the waves under "Execution order": one implementer per task chain writing
> tests first, then a reviewer per unit. Steps use checkbox (`- [ ]`) syntax for tracking.
> Read `docs/SPEC-PHONE-MIRROR.md` and `.claude/CLAUDE.md` before your first edit. Tasks carry anchors and
> signatures, not code bodies: read the anchored code, copy its pattern.

**Goal:** a paired phone's screen shows live in a floating window on the PC, started from either end, view only.

**Architecture:** the phone captures itself with MediaProjection, encodes H.264, and streams up a second
phone-opened socket `/ws/phone-screen`; the PC decodes with an ffmpeg child process and paints a floating window.
The PC only ever asks down the phone's existing `/ws` session. Three units (A core + PC host, B Android, C PC UI)
meet at the contract in the next section, then a join on real hardware.

**Tech stack:** C# / .NET 10 (remex.core NativeAOT, remex.agent ASP.NET host, Avalonia UI in remex.desktop),
Kotlin + Compose (remex.android), MediaProjection + MediaCodec, OkHttp WebSocket, ffmpeg child process.

**Spec:** `docs/SPEC-PHONE-MIRROR.md` (RemEx-lycq5). Phase 1 only; control and "move things" are later plans.

## Execution order

The repo has one build tree, so only one .NET build runs in it at a time. Unit C's first four tasks need nothing
from Unit A and run in a second worktree (`Z:\Projects\RemEx\wt-phone-ui`, branch `feat/phone-window-ui`, merged
back before C-T5). Gradle serialises its own builds, so one Android worker runs at a time too.

| Wave | Main tree, .NET | Main tree, Android | UI worktree |
|---|---|---|---|
| 1 | A-T1, A-T2 (C# half) | B-T1, B-T2 | C-T1, C-T2, C-T3, C-T4 |
| 2 | A-T3, A-T4 | A-T2 (Kotlin half), B-T3, B-T4 | merged back |
| 3 | A-T5, then C-T5, C-T6, C-T7 | B-T5, B-T6, B-T7 | |
| 4 | Join J1, J2 | | |

Workers do not commit and do not touch `docs/CHANGELOG.md`; the main session runs the gate and commits per task
(both halves of A-T2 in one commit). A-T6 (bundling ffmpeg) waits on Connor and does not block the join: his PC
already has ffmpeg on PATH if the existing Remote desktop encoder works there.

## Global constraints

- The phone opens every socket. No PC-side client, no loopback client, no change to pairing or the envelope
  (`RemexMessage`, `protocolVersion: 2`, additive only).
- `/ws/phone-screen` admits no loopback and no unproven session; replies count only from the phone that was asked.
- Envelope magic is `"RPXF"`. `"RDXF"` and `"RDXC"` are never reused.
- remex.core is NativeAOT: no reflection, `[JsonSerializable]` plus a context for every serializable type.
- No `ConfigureAwait(false)`. `Guard.NotNull` for constructor dependencies. `GetRequiredService`, never `GetService`.
- All network input goes through `remex.core/Validation/`.
- No Firebase, analytics or crash SDK on Android. Release variant only.
- Every user-facing string is localized: PC through `Localization/` with `scripts/resx_add_keys.py`; Android in
  `values/strings.xml`, then `uv run python scripts/import_play_translations.py --fill-english`.
- Do not bump the version (3.2.0, code 39).
- Defect injections: `git diff -- <file> > inject.patch`, inject, see red, `git apply -R inject.patch`, see green.
  Never `git checkout -- <file>`.
- Done means `./scripts/verify.ps1 -Scope all` reports VALID. Docs travel with code (`docs/CHANGELOG.md`).
- Nothing in phase 1 adds an accessibility service or any input from the PC to the phone.

## Cross-unit contract

Wire format is spec §3 exactly. Decisions that the spec left open, fixed here:

| Point | Decision |
|---|---|
| Payload property name | lowerCamel of the type, as today (`phone_screen_request` carries `phoneScreenRequest`) |
| `sessionId` | equals the PC-minted `requestId` |
| Frame header | 28 bytes: `[0..3]` ASCII `RPXF`, `[4]` version 1, `[5]` codec 1 (H.264), `[6]` flags (bit 0 keyframe), `[7]` 0, `[8..15]` streamSerial int64 LE, `[16..23]` sequence int64 LE, `[24..27]` payloadLength int32 LE; header and access unit in one binary message |
| `sequence` | counts encoded access units, so a phone-side drop shows as a gap |
| Stop reasons on the wire | `user`, `pc`, `system`, `locked`, `thermal`, `battery`, `disconnected`, `uplink`, `expired`, `error` |
| Preset precedence | per field, the lower of the phone's default preset and the PC's request; never upscale |
| `capturedScope` | `app` whenever the app picker was offered (Android does not report the choice), else `screen` |
| Uplink handshake | `/ws/phone-screen` sends the same `reconnect_challenge` text frame as `/ws/files`; no reconnect, a closed uplink ends the session |
| Phone-started sessions | the PC's request carries `inReplyTo`; the phone checks it against its own recent offer and goes straight to Android's dialog, skipping the RemEx step (the owner just asked for it) |
| Low battery | "Continue" on the RemEx step is the override; there is no setting |
| Request while locked | answered `locked`, no prompt, no lock-screen notification |
| Keep screen on | `SCREEN_DIM_WAKE_LOCK`; the phone may dim, the stream is unaffected |
| JSON on both sockets | always a `RemexMessage` envelope; the eight slots are `phoneScreenRequest`, `phoneScreenStop`, `phoneScreenOffer`, `phoneScreenResponse`, `phoneScreenState`, `phoneScreenMeta`, `phoneScreenKeyframe`, `phoneScreenTune` |
| Consent budget | 85 s from receipt covers the RemEx step and Android's dialog together; on expiry the phone answers `expired` (an addition to the spec's reason list), and a later grant is discarded |
| Offer with no request | if no request arrives within 10 s of an offer, the phone says the PC didn't answer |
| Frames | arrive upright (the phone captures at its rotated size); `Rotation` is informational and aspect is `Width:Height`; a meta with a new `streamSerial` restarts the PC decoder at the new size |
| `EndReason` | a machine code, never display text: the phone's reason if it matches `[a-z_]{1,32}`, else `unknown`; host codes `timeout`, `disconnected`, `not_connected`, `decoder_missing`, `decoder_failed`, `protocol`, `replaced`, or the string given to `StopAsync` (`closed`, `idle`) |
| `StopAsync(reason)` | always ends in `Ended` with that `EndReason` |
| Phases | `Requesting` until the send returns; `WaitingForPhone` until the first valid meta on the uplink; then `Live` |
| `OfferReceived` | `public sealed record PhoneScreenOffer(PhoneScreenPhone Phone, string OfferId);` and `event EventHandler<PhoneScreenOffer>? OfferReceived;` (replaces the draft `EventHandler<PhoneScreenPhone>`) |
| Event threads | `StateChanged`, `FrameReady` and `OfferReceived` fire on background threads |
| Old phone builds | `ClientCapabilities` gains `supportsPhoneScreen` (precedent `ClientCapabilities.cs:44`); `AvailablePhones()` lists only phones that report it |
| ffmpeg lookup | beside the exe first for the **decoder only**; the existing encoder keeps its PATH lookup, because an LGPL build lacks its `libx264` fallback |
| Audience of keyframe / tune | a new `ClientSurface.PhoneScreenUplink` flag with a scanner row over `PhoneScreenUplink.kt` (added in the join, when that file exists) |
| Second phone offers while one is live | dropped; one stream per PC |

What the PC shows for each code (Unit C owns the text):

| Code | PC text |
|---|---|
| `declined` | The request was turned down on the phone. |
| `busy` | Your phone is already sharing its screen. |
| `unsupported` | This phone can't share its screen. Update RemEx on the phone. |
| `locked` | Stopped because the phone is locked. Unlock it and try again. |
| `battery` | The phone's battery is too low to share its screen. |
| `thermal` | The phone got too hot and stopped. Let it cool down, then try again. |
| `expired`, `timeout` | The phone didn't answer in time. |
| `disconnected`, `not_connected` | The phone disconnected. |
| `user`, `system` | Sharing was stopped on the phone. |
| `idle` | Stopped because this window was hidden for 5 minutes. |
| `pc`, `closed`, `replaced` | none; the window returns to Ready |
| `decoder_missing` | the FFmpeg-missing state |
| anything else (`uplink`, `error`, `protocol`, `decoder_failed`, `unknown`) | The phone stopped sharing its screen. |

Unit A owes Unit B: the `onPhoneScreenMessage` callback in `RemexCoreClient.kt` **and**, in the same commit, its
override in `RemexClientManager` emitting raw JSON to a `phoneScreenMessages` SharedFlow (pattern near
`RemexClientManager.kt:2079-2083`); `RemexMessage` properties for all eight phase 1 types, because
`HandleDispatchMessage` (`remex.core/Native/AndroidNativeExports.cs:1502-1526`) round-trips through the typed
message and silently drops undeclared payloads.

## Review focus

1. **Slow Wi-Fi.** Backpressure is only real if the uplink hands frames to OkHttp while `webSocket.queueSize()` is
   small; OkHttp's `send` never blocks. A missed gate buffers until OkHttp kills the socket. Pinned by B-T3.
2. **Static screen after glance.** Whether a frame discarded while the encoder is suspended is repeated after resume
   is unverified. Device check 9 pins it; the fallback is detaching and re-attaching the VirtualDisplay surface.
3. **Consent races.** A grant arriving after the 85 s expiry, after a PC stop, or after a lock must release the
   projection token and leave no service or wake lock running. Same for process death mid-session. Pinned by B-T2.

4. **Monitor unplugged or DPI changed while the window is open.** Placement is validated only on show, and a
   debounced save could persist a position on a screen that is gone. Pinned by C-T6
   (`AScreenChangeRevalidatesBeforeSaving`).
5. **Rotation while the user drags an edge.** The aspect flips mid-drag and the size correction can fight the drag
   or exceed the working area. Pinned by C-T1 (`AFlippedAspectStaysInsideTheWorkingArea`).

Known and not pinned by a test: the ffmpeg child inherits the agent's elevation while it parses H.264 from a paired
phone. Phase 1 accepts that for Connor's own machine; running the decoder with a restricted token is a child bead
to settle before a public release.

---

## Unit B: Android app

Paths: `$M` = `remex.android/app/src/main/java/com/clindsay94/remex`, `$T` = the same under `src/test`,
`$R` = `remex.android/app/src/main/res`, Manifest = `remex.android/app/src/main/AndroidManifest.xml`.

Tests are JUnit4 + org.json + kotlinx-coroutines-test, no Robolectric. Pure logic lives in a new package
`screenmirror` with no `android.*` imports. One class, from `remex.android`:
`.\gradlew.bat :app:testReleaseUnitTest --tests "com.clindsay94.remex.screenmirror.<Class>" --console=plain`

Order: T1, then T2 + T3 + T4 in parallel, then T5, T6, T7. T6 owns every `strings.xml` edit.

### B-T1: wire codec, envelope writer, presets and sizing (pure)

**Files:** create `$M/screenmirror/PhoneScreenWire.kt`, `PhoneFrameEnvelopeWriter.kt`, `MirrorPreset.kt`; tests in
`$T/screenmirror/`.

**Interfaces, produces:**
- `object PhoneFrameEnvelopeWriter { const val HEADER_SIZE = 28; fun wrap(accessUnit: ByteArray, streamSerial: Long, sequence: Long, keyFrame: Boolean): ByteArray }`
- `enum class MirrorPreset(val longEdge: Int, val fps: Int, val bitrateKbps: Int) { SHARP, BALANCED, BATTERY; fun stepDown(): MirrorPreset? }` (1920/60/8000, 1280/30/4000, 960/15/2000)
- `data class MirrorStreamConfig(val width: Int, val height: Int, val fps: Int, val bitrateKbps: Int, val preset: MirrorPreset)`
- `fun mirrorStreamConfig(displayW: Int, displayH: Int, phoneDefault: MirrorPreset, maxLongEdge: Int, maxFps: Int, maxBitrateKbps: Int, softwareEncoder: Boolean): MirrorStreamConfig`. Per field the lower of preset and request; a request value ≤ 0 means "preset". Never upscale. Long edge rounds down to a multiple of 16, short edge to the nearest, minimum 16. Software halves bitrate.
- `sealed interface PhoneScreenInbound { Request; Stop; Keyframe; Tune; Ignored }` and `fun parsePhoneScreen(json: String?): PhoneScreenInbound`, which never throws (the `RoutineInbound.parse` rule, `$M/RemexClientManager.kt:2070-2077`). `pcName` is trimmed to 40 characters with control characters removed.
- Builders `offerJson(offerId)`, `responseJson(requestId, accepted, reason)` (all four capabilities false in phase 1), `stateJson(sessionId, started, reason)`, `metaJson(...)`. Envelope is `{type, protocolVersion: 2, <lowerCamelType>: {...}}`.

- [ ] Tests first: `PhoneFrameEnvelopeWriterTest.header_matchesGoldenBytes`, `.payloadLength_isLittleEndian`; `MirrorSizingTest.dimensions_areMultiplesOf16`, `.presetMapping_sharpBalancedBattery`, `.requestCaps_lowerThePreset`, `.software_halvesBitrate`, `.neverUpscales`; `PhoneScreenWireTest.malformedJson_isIgnored`, `.request_roundTripsAllFields`, `.pcName_isTrimmedTo40CharsAndControlCharsRemoved`. Run, see them fail.
- [ ] Implement. Run, see them pass.
- [ ] Inject: rounding to 8 turns `dimensions_areMultiplesOf16` red; writing the serial big-endian turns `header_matchesGoldenBytes` red. Revert both.
- [ ] Commit.

### B-T2: `ScreenMirrorController` (state machine, fakes only)

**Files:** create `$M/screenmirror/ScreenMirrorController.kt`, `MirrorPorts.kt`; `$T/screenmirror/ScreenMirrorControllerTest.kt`, `FakeMirrorPorts.kt`.

**Interfaces, consumes:** B-T1. **Produces:**
- `enum class MirrorStopReason(val wire: String) { USER, PC, SYSTEM, LOCKED, THERMAL, BATTERY, DISCONNECTED, UPLINK, EXPIRED, ERROR }`
- `sealed interface MirrorState { Idle(lastStop: MirrorStopReason?); AwaitingConsent(request, lowBattery: Boolean); Starting(sessionId); Live(sessionId, config) }`
- Ports: `MirrorControlSender { fun send(json: String): Boolean }`, `MirrorDevice { fun isLocked(): Boolean; fun batteryPercent(): Int; fun isCharging(): Boolean; fun hasEncoder(): Boolean }`, `MirrorConsentPrompter { fun show(p: MirrorConsentPrompt); fun dismiss(requestId: String) }`, `MirrorCapture { fun start(sessionId: String, token: String, pickOneApp: Boolean); fun stop(); fun requestKeyframe(); fun tune(fps: Int, bitrateKbps: Int); fun stepDown(to: MirrorPreset) }`, `MirrorScheduler { fun after(ms: Long, block: () -> Unit): Cancel }`, `MirrorSettings`.
- `class ScreenMirrorController(ports...) { val state: StateFlow<MirrorState>; fun onMessage(json: String?); fun offer(): Boolean; fun onConsentResult(requestId: String, granted: Boolean); fun onCaptureStarted(config: MirrorStreamConfig); fun onLockedOrScreenOff(); fun onThermal(status: Int); fun onBattery(percent: Int, charging: Boolean); fun onControlDisconnected(); fun onProjectionStopped(); fun onUplinkClosed(); fun stop(reason: MirrorStopReason) }`

**Rules:**
- `stop` is the only exit and is idempotent: `capture.stop()` once, one `phone_screen_state stopped`, then `Idle`.
- A request when not `Idle` answers `busy`. Locked answers `locked` with no prompt. No encoder answers `unsupported`. Thermal ≥ CRITICAL answers `thermal`.
- Below 15% and not charging the prompt carries `lowBattery`; refusing answers `battery`.
- Consent expires 85 s after receipt (RemEx step and Android's dialog together) and answers `expired`.
- `accepted: true` is sent only from `onConsentResult(granted)`. `started` is sent only from `onCaptureStarted`.
- A request whose `inReplyTo` matches this phone's offer from the last 90 s skips the prompt and goes to capture start; any other `inReplyTo` is treated as a plain request.
- Thermal SEVERE calls `stepDown(BATTERY)` and keeps running. Battery ≤ 5% and not charging stops.
- `offer()` is refused within 5 s of the last one. An offer that gets no request within 10 s reports "no answer" through `MirrorConsentPrompter` (string `screen_share_pc_no_answer`).
- A grant that arrives after expiry, after a PC stop, or after a lock releases the projection result and starts nothing.

- [ ] Tests first, each paired with the mutation that must turn it red:

| Mutation | Test that goes red |
|---|---|
| drop the not-Idle check | `request_whileLive_answersBusy` |
| skip `isLocked` | `request_whileLocked_answersLocked_showsNoPrompt` |
| empty `onLockedOrScreenOff` | `lock_whileLive_stopsWithLocked` |
| remove the idempotence guard | `stop_twice_sendsOneStoppedAndStopsCaptureOnce` |
| CRITICAL changed to EMERGENCY | `thermalCritical_stops` |
| SEVERE made to stop | `thermalSevere_stepsDown_keepsLive` |
| `<= 5` changed to `< 5` | `batteryAtFive_stops` |
| empty disconnect handler | `controlDisconnect_stops` |
| `onProjectionStopped` not routed to `stop` | `projectionStopped_sendsStopped_closesCapture` |
| remove the expiry | `consentExpiry_answersExpired` |
| remove the offer timer | `offer_noRequestWithin10s_reportsNoAnswer` |
| send accepted on request | `accepted_onlyAfterGrant` |
| accept any `inReplyTo` | `inReplyTo_unknownOffer_stillPrompts` |
| start capture on a late grant | `grantAfterExpiry_startsNothing`, `grantAfterLock_startsNothing` |

  Also `everyStopReason_endsIdle` (loops over the enum), `afterLockStop_unlockDoesNotResume`, `lowBattery_refused_answersBattery`, `offer_twiceWithin5s_secondRefused`, `inReplyTo_ownOffer_skipsPrompt`.
- [ ] Implement. Run green. Run every injection in the table, revert each.
- [ ] Commit.

### B-T3: `PhoneScreenUplink` and the bounded queue

**Files:** create `$M/screenmirror/MirrorFrameQueue.kt`, `$M/service/PhoneScreenUplink.kt`, `$M/service/SpkiPinningTrustManager.kt`. Modify `$M/service/FileTransferChannelClient.kt:670-707` (move the nested class out, `internal`, no behaviour change) and `:420` (its call site).

**Interfaces, produces:**
- `class MirrorFrameQueue(capacity: Int = 6, clock: () -> Long) { fun offer(frame: ByteArray, keyFrame: Boolean): OfferResult; fun poll(): ByteArray?; fun overflowsInLast5s(): Int }`. On overflow it drops the oldest frame, then discards delta frames until the next keyframe; `OfferResult.NeedKeyframe` tells the encoder to ask for one.
- `internal fun uplinkPreflight(host: String, token: String, pin: String?): UplinkRefusal?`
- `class PhoneScreenUplink(connector: UplinkConnector) { suspend fun connect(context: Context, target: ChannelTarget, token: String): Boolean; fun sendMeta(json: String): Boolean; fun pump(queue: MirrorFrameQueue); fun close(); var onText: (PhoneScreenInbound) -> Unit; var onClosed: () -> Unit }`

- [ ] Tests first: `PhoneScreenUplinkPreflightTest.blankToken_refusedBeforeConnect`, `.missingPin_refusedBeforeConnect` (a fake connector asserts zero calls), `.url_hasOnlyClientIdAndToken`; `MirrorFrameQueueTest.overflow_dropsOldest`, `.afterOverflow_dropsDeltasUntilKeyframe`, `.threeOverflowsIn5s_reported`, `.overflowsOlderThan5s_forgotten`; `PhoneScreenUplinkPumpTest.pump_holdsFramesWhileSocketQueueIsOver256KiB` (fake socket reporting `queueSize`).
- [ ] Implement. URL is `wss://host:port/ws/phone-screen?clientId=..&token=..`, both URL-encoded, no other parameter. Copy from `FileTransferChannelClient.kt`: pin from `PinnedHostStore.getPin` (`$M/security/PinnedHostStore.kt:188`), `resolveReconnectSecret` (`:136`), the OkHttp builder (`:428-450`), challenge/proof (`:474-506`). The channel is usable only after the proof is sent. `pump` hands a frame to OkHttp only while `webSocket.queueSize()` is under 256 KiB. No reconnect.
- [ ] Inject: remove the blank-token check (`blankToken_...` red); drop newest instead of oldest (`overflow_dropsOldest` red); remove the queue-size gate (`pump_holds...` red). Revert. Existing `/ws/files` tests stay green.
- [ ] Commit.

### B-T4: encoder, service, manifest, settings keys

**Files:** create `$M/screenmirror/FpsGate.kt`, `EncoderFormatSpec.kt`, `$M/service/ScreenMirrorEncoder.kt`, `$M/service/ScreenMirrorService.kt`. Modify the manifest (permission `FOREGROUND_SERVICE_MEDIA_PROJECTION` after `:34`, service after `:349`) and `$M/data/SettingsManager.kt` after `:957`: keys `screen_default_preset`, `screen_pick_one_app` (false), `screen_keep_on` (true), copying `:950-957`.

**Interfaces, produces:**
- `fun encoderFormatSpec(c: MirrorStreamConfig): Map<String, Any>`
- `class FpsGate(fullFps: Int) { fun setCap(fps: Int); fun onFrameEncoded(nowMs: Long): GateAction; fun onTick(nowMs: Long): GateAction }` with `GateAction` NONE / SUSPEND / RESUME.
- `ScreenMirrorService.start(context, resultCode, data, sessionId, token)` and `ACTION_STOP`.

**Decisions:**
- Fps cap: `PARAMETER_KEY_SUSPEND` on the surface-input encoder, duty-cycled by `FpsGate`. No encoder restart and no IDR; returning to full rate is one `setParameters` call. `KEY_REPEAT_PREVIOUS_FRAME_AFTER` is set so a static screen still refreshes. Bitrate uses `PARAMETER_KEY_VIDEO_BITRATE`.
- Keep screen on: `PowerManager.SCREEN_DIM_WAKE_LOCK` (`WAKE_LOCK` is already declared, manifest `:31`), acquired when Live and the setting is on, released in the stop path and `onDestroy`.

- [ ] Tests first: `FpsGateTest.capAtFull_neverSuspends`, `.capFive_oneFramePer200ms`, `.raisingCap_resumesAtOnce`; `EncoderFormatSpecTest.iFrameInterval2_noBFrames_surfaceColor`; `ScreenMirrorManifestTest.service_isMediaProjectionType_notExported`, `.permission_declared` (parsing pattern from `$T/routines/RoutineManifestExportTest.kt:20`).
- [ ] Implement. `startForeground` with type mediaProjection before `getMediaProjection`. `registerCallback` before `createVirtualDisplay`; `onStop` calls `controller.onProjectionStopped()`. Rotation, step-down and resize share one `reconfigure` path: serial +1, meta, new display and encoder, IDR. Set `KEY_PREPEND_HEADER_TO_SYNC_FRAMES`, and cache the codec config to prepend when a keyframe lacks SPS (check the helper behind `$T/ui/screens/H264NalScanTest.kt` before writing a NAL scanner). `START_NOT_STICKY`; a null-intent restart calls `stopSelf`. The notification's Stop is a `PendingIntent.getService(ACTION_STOP)`.
- [ ] Inject: delete `foregroundServiceType` (manifest test red); make `raisingCap` return NONE (red). Revert.
- [ ] Commit.

### B-T5: binding (the join for T2 to T4)

**Files:** create `$M/screenmirror/ScreenMirror.kt` (process singleton wiring real ports) and `$M/service/ScreenMirrorSignals.kt`; modify `$M/RemexClientManager.kt` near `:2070`.

**Interfaces, consumes:** Unit A's `phoneScreenMessages` SharedFlow; B-T2, B-T3, B-T4.

- [ ] Test first: `ScreenMirrorSignalsMappingTest.thermalStatus_mapsToControllerCall` (pure mapper).
- [ ] Implement. Collect the flow into `controller.onMessage`. Signals: `ACTION_SCREEN_OFF`, `KeyguardManager.isKeyguardLocked`, `PowerManager.addThermalStatusListener`, the battery sticky intent, and `RemexClientManager.isConnected` (`:112`) going false. Three overflows in 5 s call `capture.stepDown`.
- [ ] Acceptance: every controller entry point has a production caller; list them in the hand-back.
- [ ] Commit.

### B-T6: consent UI, notification, open-request, all strings

**Files:** create `$M/ui/components/PhoneScreenConsentHost.kt`, `$M/ui/screens/ScreenShareOpenRequests.kt`, `$M/service/ScreenMirrorNotifications.kt`. Modify `$M/MainActivity.kt:143` (host beside `FileConsentDialogHost`), `:155-157` (add the offer) and the matching `onCreate` site; `$R/values/strings.xml`.

- [ ] Tests first: `ScreenShareOpenRequestsTest.unknownRequestId_opensNothing`, `.consumedOnce`; `ScreenShareStringsTest.everyKeyExists_inValues` (asserts its own key list is not empty).
- [ ] Add the strings below, then run `uv run python scripts/import_play_translations.py --fill-english`.
- [ ] Implement. Continue launches `createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay())`, or `createConfigForUserChoice()` when the setting is on and `wantsControl` is false. When `RemexClientManager.appForeground` (`:167`) is false, post the notification whose content intent opens `MainActivity` single-top. The open-request carries the requestId only and is honoured only if it equals the controller's pending one (the hardening at `$M/ui/routines/RoutinesNavigation.kt:59-82`).
- [ ] Commit.

**Strings:**

| Key | English |
|---|---|
| `tile_show_on_pc_label` | Show on PC |
| `home_pc_share_screen` | Show this phone on PC |
| `home_pc_sharing_screen` | Sharing screen |
| `screen_share_stop` | Stop |
| `screen_share_consent_title` | Show your screen on %1$s? |
| `screen_share_consent_body` | Anyone using that PC can see everything on your screen, including messages and codes, until you stop sharing. |
| `screen_share_consent_low_battery` | Battery is at %1$d%%. Sharing uses more power. |
| `screen_share_consent_allow` | Continue |
| `screen_share_consent_deny` | Not now |
| `screen_share_request_notification_title` | %1$s wants to see your screen |
| `screen_share_request_notification_text` | Tap to answer. |
| `screen_share_active_notification_title` | Sharing your screen with %1$s |
| `screen_share_channel_name` | Screen sharing |
| `screen_share_channel_description` | Shows while your PC can see this phone's screen |
| `settings_tab_screen_sharing` | Screen sharing |
| `screen_share_quality_title` | Picture quality |
| `screen_share_quality_sharp` | Sharp |
| `screen_share_quality_balanced` | Balanced |
| `screen_share_quality_battery` | Battery saver |
| `screen_share_pick_app_title` | Let me pick one app |
| `screen_share_pick_app_summary` | Android asks which app to show instead of your whole screen. |
| `screen_share_keep_on_title` | Keep the screen on while sharing |
| `screen_share_keep_on_summary` | If the screen turns off, sharing stops. |
| `screen_share_ended_locked` | Sharing stopped because the phone locked. |
| `screen_share_ended_battery` | Sharing stopped to save battery. |
| `screen_share_ended_hot` | Sharing stopped because the phone got too hot. |
| `screen_share_ended_disconnected` | Sharing stopped because the PC disconnected. |
| `screen_share_not_connected` | Connect to your PC first. |
| `screen_share_unsupported` | This phone can't share its screen. |
| `screen_share_pc_no_answer` | Your PC didn't answer. Open RemEx on the PC and try again. |

### B-T7: tile, Home card, Settings category

**Files:** create `$M/tile/RemexShowOnPcTileService.kt` (model: `$M/tile/RemexWakeOnLanTileService.kt:61-87`; unlock first, inactive when not connected). Modify the manifest after the last tile block (`:147-170`); `$M/ui/screens/HomeScreen.kt:121-151` (`HomeUiState.screenShare`), `:534-543` (callbacks), `:614-616` (the button, or the "Sharing screen" row with Stop beside the peek); `$M/ui/screens/SettingsScreen.kt:102-111, 334-337` (`SCREEN_SHARING` after `FILE_TRANSFER`). Update the existing settings category order test (search `$T` for it).

- [ ] Tests first: `HomeScreenShareStateTest.live_showsSharingWithStop`, `.notConnected_hidesButton` (pure mapper next to `HomeLogic`); `ScreenShareUiThemeRolesTest.newUiFiles_haveNoColorLiterals` (asserts its file scan is not empty).
- [ ] Implement. Colours come from `MaterialTheme.colorScheme` roles only.
- [ ] Inject: a `Color(0xFF...)` literal turns the scan red. Revert.
- [ ] Visual pass on AVD `emulator-5554`, `instrumented` build: custom seed, dynamic and static fallback, plus monochrome at contrast 1.0. Never on Connor's phone.
- [ ] Commit.

### Device checks for the join (Connor's phone, from an APK sent to him)

1. From the PC, ask for the phone. The RemEx step names the PC; Continue shows Android's dialog with only Start; the picture arrives.
2. Repeat with RemEx in the background: the notification appears and tapping it opens the same step.
3. Turn on "Let me pick one app": Android offers the app picker.
4. The "Show on PC" tile and the Home button each start a session with only Android's dialog. Home shows "Sharing screen"; Stop ends it.
5. Rotate the phone: the picture stays upright.
6. Press power: sharing stops, and unlocking does not resume it.
7. Stop from the status-bar chip and from the notification: the PC window ends within 2 s.
8. Leave the phone untouched for 2 minutes with keep-on enabled: the screen stays on. With it disabled: the phone locks and sharing stops.
9. Leave the PC window unfocused for 10 s on a static phone screen, change something on the phone, then refocus: the picture is current and smooth at once.

### For Connor, not a task

A Play release that carries a `mediaProjection` foreground service needs the foreground-service declaration in Play Console. That goes in with the first Play release of this feature and is his step.

---

## Unit A: shared protocol (remex.core) and PC host (remex.agent)

Anchors to re-check before editing: `OnNativeMessageReceived` has six prefix forwards, the last (`sensor_alert_`)
ending at `remex.core/Native/AndroidNativeExports.cs:2219`; `RemexCallback` methods are required, not defaulted
(`RemexCoreClient.kt:67-71`) and native registration is all-or-nothing, so a new `.so` against an old Kotlin class
breaks every callback; `FFmpegDetector` is nested in `FFmpegH264Encoder` (`:174`) with a private shared instance
(`:113`); `ClientSessionRegistry.Find` (`:391-413`) returns only `IdentityProven` sessions.

Unit A adds no user-facing strings. Run gitnexus `impact` on `PingPongHandler` and `HostBootstrapper` before A-T3
and A-T5 (`npx gitnexus analyze --skip-agents-md` first; the index is missing).

### A-T1: core protocol

**Files:** create `remex.core/Messages/PhoneScreen/PhoneScreenMessages.cs`, `remex.core/Models/PhoneFrameEnvelope.cs`, `remex.core/Validation/PhoneScreenValidation.cs`, `remex.core/Services/PhoneScreen/IPhoneScreenService.cs`. Modify `remex.core/Messages/RemexMessage.cs` (slots beside `:470-505`, constants beside `:870-886`), `remex.core/Serialization/RemexJsonSerializerContext.cs` (`:178-207`), and `ClientCapabilities.cs` (`supportsPhoneScreen`, beside `:44`).

**Interfaces, produces:**
- Records with the spec's field names: `PhoneScreenRequestPayload`, `PhoneScreenStopPayload`, `PhoneScreenOfferPayload`, `PhoneScreenResponsePayload`, `PhoneScreenCapabilities`, `PhoneScreenStatePayload`, `PhoneScreenMetaPayload`, `PhoneScreenKeyframePayload`, `PhoneScreenTunePayload`.
- Eight `MessageTypes.PhoneScreen*` constants; eight slots using `LenientRoutinePayloadConverter<T>`.
- `PhoneFrameEnvelope` with `WriteHeader` / `Wrap` / `TryRead` signatures identical to `DesktopFrameEnvelope.cs:35-109`, plus `MaxPayloadBytes` (4 MiB).
- `PhoneScreenValidation`: `TryValidateMeta`, `TryValidateResponse`, `TryValidateState`, `TryValidateOffer`, `IsWellFormedToken` (43 base64url characters), `IsWellFormedId`, `NormalizeReason`.
- The contract in `IPhoneScreenService.cs`, verbatim from the spec hand-off, with `PhoneScreenOffer` as in the contract table:

```csharp
public enum PhoneScreenPhase { Idle, Requesting, WaitingForPhone, Live, Ended }
public sealed record PhoneScreenPhone(string ClientId, string DisplayName);
public sealed record PhoneScreenOffer(PhoneScreenPhone Phone, string OfferId);
public sealed record PhoneScreenSessionState(PhoneScreenPhase Phase, string? ClientId, string? PhoneName, string? SessionId, string? EndReason, int Width, int Height, int Rotation, string CapturedScope, bool DecoderAvailable);
public sealed record PhoneScreenPreset(int MaxLongEdge, int Fps, int BitrateKbps);
public readonly record struct PhoneScreenFrame(int Width, int Height, int Stride, ReadOnlyMemory<byte> Bgra, long Sequence);
public interface IPhoneScreenService
{
    IReadOnlyList<PhoneScreenPhone> AvailablePhones();
    PhoneScreenSessionState State { get; }
    event EventHandler<PhoneScreenSessionState>? StateChanged;
    event EventHandler<PhoneScreenFrame>? FrameReady;   // Bgra is valid only until the handler returns
    event EventHandler<PhoneScreenOffer>? OfferReceived;
    Task RequestAsync(string clientId, PhoneScreenPreset preset, string? inReplyToOfferId, CancellationToken cancellationToken);
    Task StopAsync(string reason);
    void Tune(int fps, int bitrateKbps);
    void RequestKeyframe();
}
```

- [ ] Tests first: `remex.core.tests/PhoneFrameEnvelopeTests.cs` (`RoundTrips`, `RejectsTheDesktopMagic`, `RejectsATruncatedHeader`, `RejectsALengthThatDisagreesWithTheFrame`, `RejectsAnOversizePayload`), `PhoneScreenValidationTests.cs` (`AcceptsAValidMeta`, `RejectsDimensionsOutsideOneTo8192`, `RejectsARotationThatIsNotAQuarterTurn`, `RejectsFpsOutsideOneTo120`, `RejectsAnUnknownCapturedScope`, `RejectsAMalformedToken`), `PhoneScreenWireTests.cs` (`EveryPayloadRoundTripsThroughTheSourceGeneratedContext`, `AMalformedSlotNullsTheSlotNotTheEnvelope`, `FieldNamesMatchTheSpec`).
- [ ] Run `dotnet test remex.core.tests/remex.core.tests.csproj --filter "FullyQualifiedName~PhoneScreen|FullyQualifiedName~PhoneFrameEnvelope"`; see red. Implement; see green.
- [ ] Inject: magic changed to `RDXF` (`RejectsTheDesktopMagic` red); rotation check removed (`RejectsARotationThatIsNotAQuarterTurn` red). Revert.

### A-T2: native forward, audience, Kotlin callback (one commit for both halves)

**Files:** modify `AndroidNativeExports.cs` (new `phone_screen_` forward after `:2219`), `remex.core/Messages/MessageAudience.cs:70`, `remex.core.tests/HostToClientRoutingTests.cs` (rows at `:61-67`, `:161-168`, `:211-212`), `$M/RemexCoreClient.kt` (interface, after the last prefix callback), `$M/RemexClientManager.kt` (flow beside `:1172`, override beside `:2066`). Create `$T/phonescreen/PhoneScreenMessageRoutingTest.kt`.

**Interfaces, produces:** `fun onPhoneScreenMessage(json: String?)`; `RemexClientManager.phoneScreenMessages: SharedFlow<String>` (raw envelope, `tryEmit`, null ignored); audience `AndroidControl` for `phone_screen_request` and `phone_screen_stop`; the phone reports `supportsPhoneScreen = true` wherever it fills its capabilities today.

- [ ] Tests first: the three C# routing rows; Kotlin `theCallbackEmitsTheRawEnvelope`, `aNullPayloadIsIgnored`, `theNativeRouterStillForwardsThePhoneScreenPrefix` (pattern `RoutineMessageRoutingTest.kt:77-87`).
- [ ] Run `dotnet test remex.core.tests/remex.core.tests.csproj --filter "FullyQualifiedName~HostToClientRouting|FullyQualifiedName~MessageAudience|FullyQualifiedName~MessageTypeDelivery"` and, from `remex.android`, `.\gradlew.bat :app:testReleaseUnitTest --tests "com.clindsay94.remex.phonescreen.PhoneScreenMessageRoutingTest" --console=plain`.
- [ ] Implement both sides. Inject: delete the `phone_screen_` forward (the routing row and `EveryDeclaredAudienceReallyReceivesIt` go red). Revert.

### A-T3: offer registry and relay

**Files:** create `remex.agent/Services/PhoneScreen/PhoneScreenOfferRegistry.cs`, `PhoneScreenRelay.cs`. Modify `remex.agent/Handlers/PingPongHandler.cs` (optional ctor parameter beside `:60`, cases beside `:1267-1282`) and `remex.agent/HostBootstrapper.cs` (`:455-464`, `:757`).

**Interfaces, produces:**
- `string Mint(string clientId, string requestId)` (replaces that client's pending token); `bool TryRedeem(string clientId, string token, out string requestId)` (single use, 90 s, `CryptographicOperations.FixedTimeEquals`); `void Revoke(string clientId)`. Public ctor plus an internal one taking `Func<long> nowMs` (precedent `FFmpegH264Encoder.cs:184`).
- `Task<bool> SendRequestAsync(string clientId, PhoneScreenRequestPayload request, CancellationToken ct)`; `Task<bool> SendStopAsync(string clientId, string sessionId, CancellationToken ct)`; `bool TryDeliverReply(string? senderClientId, bool identityProven, bool isLoopback, RemexMessage message)`; events `ResponseReceived`, `StateReceived`, `OfferReceived`, each carrying the clientId.

- [ ] Tests first: `remex.agent.tests/PhoneScreenOfferRegistryTests.cs` (`ATokenIs32RandomBytesBase64Url`, `ATokenCannotBeRedeemedTwice`, `ATokenMintedForOnePhoneIsRefusedFromAnother`, `ATokenExpiresAfterNinetySeconds`, `ASecondMintReplacesTheFirst`) and `PhoneScreenRelayTests.cs` (`ARequestIsNotSentToAnUnprovenSession`, `AReplyFromAnUnprovenSessionIsDropped`, `AReplyFromLoopbackIsDropped`, `AReplyFromAnUnpairedPhoneIsDropped`, `AReplyToAnotherPhonesRequestIsDropped`, `AStateForAnUnknownSessionIsDropped`, `ASecondOfferWithinFiveSecondsIsDropped`, `AMalformedOfferIsDropped`). Fixture pattern: `remex.agent.tests/PhoneFileRelayTests.cs:12`.
- [ ] Run `dotnet test remex.agent.tests/remex.agent.tests.csproj --filter "FullyQualifiedName~PhoneScreen"`. Implement, copying the check order of `PhoneFileRelay.TryDeliverReply` (`:167-216`).
- [ ] Inject, one per check, each turning the same-named test red: skip removal on redeem; drop the clientId match; drop `!identityProven`; drop `isLoopback`; drop the sender-to-requestId match; drop the 5 s limit. Revert each.

### A-T4: decoder and detector

**Files:** create `remex.agent/Services/Video/IH264Decoder.cs`, `FFmpegH264Decoder.cs`. Modify `remex.agent/Services/RemoteDesktop/FFmpegH264Encoder.cs` (`:113`, `:184`, `:210-244`). Add fixture `remex.agent.tests/Fixtures/phone-screen-320x240-10f.h264` (Baseline, no B-frames, loaded via `[CallerFilePath]`; generate it once with ffmpeg and check it in).

**Interfaces, produces:**
- `readonly record struct H264DecodedFrame(int Width, int Height, int Stride, ReadOnlyMemory<byte> Bgra, long Sequence)`
- `interface IH264Decoder : IAsyncDisposable { bool Start(int width, int height); bool TrySubmit(ReadOnlyMemory<byte> accessUnit, bool isKeyFrame); Task CompleteAsync(); event EventHandler<H264DecodedFrame>? FrameDecoded; event EventHandler? KeyframeNeeded; event EventHandler? Failed; }`
- `internal static FFmpegDetector Shared`; the detector ctor gains an optional `Func<string?>? bundledPath`. The decoder passes "ffmpeg beside `AppContext.BaseDirectory`", tried first; the encoder passes nothing and keeps PATH.

**Behaviour:** arguments per spec §7 plus output forced to the caller's size (`-s WxH -pix_fmt bgra -f rawvideo`), so a stream whose SPS disagrees with meta cannot desynchronise frame slicing. Backlog 6, drop-oldest; after a drop raise `KeyframeNeeded` and hold non-key units until a keyframe. Write an access-unit delimiter after each unit so ffmpeg's parser releases the frame without waiting for the next one.

- [ ] Tests first: `FFmpegH264DecoderTests.cs` (`DecodesTheFixtureToTheExpectedSize`: 10 frames of 320x240x4 after `CompleteAsync`; `AFrameArrivesWithoutWaitingForTheNextOne`; `OverflowAsksForAKeyframeAndHoldsUntilOne`), each skipping with "ffmpeg is not installed on this machine" when absent. In `FFmpegDetectionCacheTests.cs`: `TheCopyBesideTheExeWinsOverPath`, `PathIsUsedWhenNothingIsBundled`, `TheEncoderStillLooksOnPathOnly`.
- [ ] Run `dotnet test remex.agent.tests/remex.agent.tests.csproj --filter "FullyQualifiedName~FFmpeg"`. Implement.
- [ ] Inject: swap the lookup order (`TheCopyBesideTheExeWinsOverPath` red). Revert. If the delimiter technique cannot make the latency test green, report it; do not delete the test.

### A-T5: session service, endpoint, DI

**Files:** create `remex.agent/Services/PhoneScreen/PhoneScreenSessionService.cs`. Modify `HostBootstrapper.cs` (map `/ws/phone-screen` after `:1002`; new `EvaluatePhoneScreenAuth` beside `:1126`; registrations beside `:455-464`), `remex.core.tests/MessageAudienceTests.cs:48-58`.

**Interfaces, consumes:** A-T1, A-T3, A-T4; `ChannelReconnectAuth.ChallengeAndVerifyAsync` (`Services/Security/ChannelReconnectAuth.cs:36`); `IPairedDeviceSource`; `PhoneFileRelay.FriendlyName` (`:363`, promote to internal). **Produces:**
- `PhoneScreenSessionService : IPhoneScreenService`, constructed with `Func<IH264Decoder>`, registered so the UI resolves it through `EmbeddedHostServiceLocator`.
- `internal static (int StatusCode, string? Reason) EvaluatePhoneScreenAuth(System.Net.IPAddress? remoteIp, string clientId, PairedClientRegistry registry)`: null or loopback returns 403 with no bypass; unpaired returns 401.
- `internal static Task<string?> AdmitUplinkAsync(...)` taking the proof challenge as a delegate: proof first, then `TryRedeem`.
- `Task RunUplinkAsync(string clientId, string requestId, WebSocket ws, CancellationToken ct)`.

**Rules:** one session per PC (a second `RequestAsync` stops the first with `replaced`). No ffmpeg ends at once with `decoder_missing`. Token expiry ends with `timeout`. Meta must carry the session's id and a long edge no larger than the requested one rounded up to 16. Frames before meta, or with an older serial, are dropped; a meta with a newer serial restarts the decoder at the new size. Text over 16 KiB or binary over the envelope cap closes with `protocol`. Keyframe requests at most one per second. `AvailablePhones()` lists proven, connected phones that report `supportsPhoneScreen`.

- [ ] Tests first: `PhoneScreenAuthTests.cs` (`LoopbackIsRefusedEvenWithAPairedId`, `ANullRemoteAddressIsRefused`, `AnUnpairedIdIsRefused`, `TheTokenIsNotSpentWhenProofFails`, `AWrongTokenClosesTheSocket`) and `PhoneScreenSessionServiceTests.cs` (`ARequestMovesThroughThePhases`, `ADeclineEndsWithThePhonesReason`, `AMetaLargerThanRequestedEndsTheSession`, `AFrameWithAnOldSerialIsDropped`, `ANewSerialRestartsTheDecoderAtTheNewSize`, `StopSendsStopAndRevokesTheToken`, `StopEndsWithTheGivenReason`, `LosingTheControlSessionEndsTheSession`, `AnOfferRaisesOfferReceivedWithItsId`, `APhoneWithoutTheCapabilityIsNotListed`), using a fake `IH264Decoder`.
- [ ] Run the A-T3 command. Implement.
- [ ] Inject: loopback returning 200 (`LoopbackIsRefusedEvenWithAPairedId` red); redeeming before proof (`TheTokenIsNotSpentWhenProofFails` red). Revert.

### A-T6: bundle ffmpeg in the Windows installer (waits on Connor)

Needs from Connor: the ffmpeg version, download URL and SHA-256 (recommended: a static `win64-lgpl` build from BtbN/FFmpeg-Builds on a release branch, mirrored somewhere RemEx controls), and where the LGPL text and source pointer go beyond `licenses/ffmpeg/` (installer terms, About page, or both).

**Files:** create `installer/ffmpeg.lock.json` (`version`, `url`, `sha256`, `licenseFile`). Modify `build-remex.ps1` (new function before `:785`, called between `:800` and `:803` and on the `-t installer` and `windows-client` paths) and `scripts/update-local-install.ps1`. `installer/RemEx.iss:70` already copies the publish folder recursively.

- [ ] The function takes the archive from `artifacts/cache/ffmpeg/<sha256>/`, an `-FFmpegArchive` path, or the pinned URL; verifies SHA-256; refuses a build whose `ffmpeg -version` configuration contains `--enable-gpl` or `--enable-nonfree`; copies `ffmpeg.exe` beside `Remex.Agent.exe` and the licence text to `licenses/ffmpeg/`. Every failure prints what to do next.
- [ ] Acceptance: after `./build-remex.ps1 -t windows -NoClean`, `artifacts/publish/remex.agent/release_win-x64/ffmpeg.exe` exists and the installed app reports `DecoderAvailable`. Inject: a wrong hash in the lock file stops the build before Inno Setup runs.

---

## Unit C: PC UI (remex.desktop)

Corrections to the spec's anchors: `App.axaml.cs` is `remex.desktop/App.axaml.cs` (`BuildTrayMenu` `:865-955`, `--view` `:264-270`, `WireDesktopViewing` `:764`, DI `:88-117`, wiring calls `:151-154`). The page titled "Remote desktop" is `remex.desktop/Views/RemoteDesktopView.axaml` with `ViewModels/RemoteDesktopViewModel.cs:22`; the card goes there. No FFmpeg guidance exists in the PC strings today, so those are new. Settings go in the new store, not `RemexClientSettings`.

Binding rules: the window is ownerless and never reaches for `MainWindow`; `OnClosing` stops the session on every close and never keys on `IsProgrammatic`; the Material paper underlay is neutralised through `Themes/Chrome/WindowChrome.axaml` as `MainWindow.axaml:16-31` does; Win32 messages go through a dedicated message-only window with a unique class; position is physical and size is logical (`TrayPlacement`).

Commands: `dotnet test remex.desktop.tests/remex.desktop.tests.csproj --filter "FullyQualifiedName~<Class>"` and the same for `remex.desktop.render.tests`. C-T4 is the only task that touches `.resx`.

### C-T1: store, placement, sizing (pure)

**Files:** create `remex.desktop/Services/PhoneScreen/{PhoneWindowSettings,PhoneWindowStore,PhoneWindowPlacement,PhoneWindowSizing}.cs`; tests in `remex.desktop.tests/Services/PhoneScreen/`.

**Interfaces, consumes:** `RemexDataPaths` and the staging-write pattern in `Services/TrayFlyoutLayoutStore.cs:22-89`; the intersection rule in `TrayFlyoutGeometry.cs:310-339`; `TrayPlacement.Center` (`TrayPlacement.cs:48`). **Produces:**
- `record PhoneWindowBounds(double X, double Y, double Width, double Height, bool IsPinned)`
- `record PhoneWindowSettings { string Preset; bool HotkeyEnabled; string Hotkey; string? LastPhoneClientId; Dictionary<string, PhoneWindowBounds> Phones }`, defaults `Balanced`, `true`, `"Ctrl+Alt+P"`
- `PhoneWindowStore.LoadAsync(): Task<PhoneWindowSettings>`, `SaveAsync(PhoneWindowSettings): Task`; file `phone_window.json`; a corrupt file gives defaults; save never throws; an internal path ctor is the test seam
- `static PhoneWindowBounds PhoneWindowPlacement.Resolve(PhoneWindowBounds? saved, IReadOnlyList<PixelRect> workingAreas, PixelRect primaryWorkingArea, double primaryScaling, double aspect)`: never null; fewer than 100 px visible on every screen means centred on the primary at 70% of its height, keeping `IsPinned`
- `static Size PhoneWindowSizing.Fit(Size requested, double aspect, bool widthLed, double chromeHeight, Size min, Size max)`

- [ ] Tests first: `PhoneWindowPlacementTests` (`ASavedPositionOffEveryScreenFallsBackToThePrimary`, `AScreenLeftOfThePrimaryIsStillOnScreen`, `NothingSavedCentresOnThePrimary`, `NonFiniteValuesFallBack`), `PhoneWindowStoreTests` (`ACorruptFileLoadsDefaults`, `BoundsRoundTripPerPhone`, `SaveNeverThrows`), `PhoneWindowSizingTests` (`TheWidthDragSetsTheHeightFromTheAspect`, `ChromeHeightIsNotScaled`, `AFlippedAspectStaysInsideTheWorkingArea`). Implement.
- [ ] Inject: `Resolve` returns `saved` unchanged (first placement test red); invert the aspect in `Fit` (first sizing test red). Revert.

### C-T2: global hotkey

**Files:** create `remex.desktop/Services/Hotkeys/{HotkeyGesture,IGlobalHotkeyService,WindowsGlobalHotkeyService,UnavailableGlobalHotkeyService}.cs`; tests in `remex.desktop.tests/Services/Hotkeys/`.

**Interfaces, consumes:** the message-pump pattern in `remex.agent/Services/Routines/RoutineWindowsSources.cs:139-175` (copy the pattern; remex.desktop cannot reference remex.agent). **Produces:**
- `[Flags] enum HotkeyModifiers { None, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }`
- `readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, string Key)` with `static bool TryParse(string?, out HotkeyGesture)`, `string Format()` (canonical order Ctrl+Alt+Shift+Win+Key), `bool TryToWin32(out uint modifiers, out uint virtualKey)`. Keys are A-Z, 0-9, F1-F24; at least one of Ctrl, Alt or Win is required.
- `enum HotkeyRegistration { Registered, Disabled, InUseByAnotherApp, NotAvailable }`
- `interface IGlobalHotkeyService : IDisposable { bool IsAvailable { get; } HotkeyRegistration Status { get; } event EventHandler? Pressed; HotkeyRegistration Apply(HotkeyGesture? gesture); }` (null means off; `Pressed` is raised off the UI thread)

**Decision:** the Windows implementation is `[SupportedOSPlatform("windows")]` in remex.desktop (precedent `WatchingPillWin32.cs`). It owns a thread with a message-only window; `RegisterHotKey` / `UnregisterHotKey` run on that thread, `Apply` marshals with a posted `WM_APP` and waits; `MOD_NOREPEAT`; error 1409 maps to `InUseByAnotherApp`. Linux gets `UnavailableGlobalHotkeyService`, chosen by `OperatingSystem.IsWindows()` at registration.

- [ ] Tests first: `HotkeyGestureTests` (`ParsesAndFormatsCtrlAltP`, `AKeyWithNoModifierIsRefused`, `FormatIsCanonicalWhateverTheInputOrder`, `UnknownKeyIsRefused`), `UnavailableGlobalHotkeyServiceTests.ReportsNotAvailable`, and `[WindowsOnlyFact("RegisterHotKey")] WindowsGlobalHotkeyServiceTests.ASecondOwnerOfTheSameCombinationIsToldItIsInUse` (two instances on Ctrl+Alt+Shift+Win+F24, no key injection) plus `ApplyNullUnregisters`. Implement.
- [ ] Inject: drop the modifier requirement in `TryParse` (`AKeyWithNoModifierIsRefused` red). Revert.

### C-T3: `FrameMailbox` and `VideoSurface`

**Files:** create `remex.desktop/Services/PhoneScreen/FrameMailbox.cs`, `remex.desktop/Controls/VideoSurface.cs`; `FrameMailboxTests` in `remex.desktop.tests`; `VideoSurfaceRenderTests` in `remex.desktop.render.tests`.

**Interfaces, produces:** `sealed class FrameMailbox { bool Offer(int width, int height, int stride, ReadOnlySpan<byte> bgra, long sequence); bool TryTake(out MailboxFrame frame); void Reset(); long Dropped { get; } event Action? FrameAvailable; }`; `VideoSurface : Control` with a `Mailbox` property and `Clear()`.

**Strategy:**
- Copy: `Offer` runs on the decoder thread inside the `FrameReady` handler. Under a lock it copies rows (tight `width*4`) into the write buffer and overwrites any untaken frame. This is the only copy made while the contract's buffer is valid.
- No queue: one slot, at most one outstanding wake; `FrameAvailable` fires only when the slot goes from empty to full.
- Present: the wake posts one `TopLevel.RequestAnimationFrame`. On the UI thread `TryTake` swaps write and read buffers, the control copies the read buffer into the back `WriteableBitmap` (Bgra8888, honouring `RowBytes`), swaps front and back, and calls `InvalidateVisual` once. `Render` draws the front bitmap, uniform and letterboxed. The bitmap on screen is never written, so nothing tears.
- Size change: each frame carries its size; a back bitmap of another size is disposed and reallocated at take time.
- Invalid frames (size outside 1..8192, stride < width*4, short buffer) are dropped without throwing.
- Stop: `Clear()` resets the mailbox and disposes both bitmaps on the UI thread; detaching from the visual tree does the same.

Check the `WriteableBitmap` and `RequestAnimationFrame` API in Context7 (`/avaloniaui/avalonia-docs`) before writing.

- [ ] Tests first: `FrameMailboxTests` (`ANewerFrameReplacesAnUntakenOne`, `OnlyOneWakeIsOutstanding`, `AShortBufferIsDropped`, `StrideWiderThanWidthIsCompacted`, `ResetDropsThePendingFrame`); render tests `AFrameOfANewSizeReplacesTheBitmap`, `ClearLeavesNothingDrawn`, `AFrameOfferedDuringClearIsNotDrawn`. Implement.
- [ ] Inject: `Offer` returns early when a frame is pending (`ANewerFrameReplacesAnUntakenOne` red). Revert.

### C-T4: glance policy, reason text, loop predicate, all strings

**Files:** create `remex.desktop/Services/PhoneScreen/{PhoneGlancePolicy,PhoneEndReasonText,PhoneMirrorLoop}.cs` and tests; a keys JSON in the scratchpad run with `uv run python scripts/resx_add_keys.py <keys.json>` (all nine languages).

**Interfaces, produces:**
- `sealed class PhoneGlancePolicy(TimeProvider time) { void SetPreset(int fps, int bitrateKbps); GlanceStep Update(bool live, bool focused, bool hovered, bool hidden); TimeSpan? DueIn { get; } }`
- `enum GlanceAction { None, EnterGlance, RestorePreset, StopIdle }`, `record struct GlanceStep(GlanceAction Action, int Fps, int BitrateKbps)`
- `static string PhoneEndReasonText.KeyFor(string? reason)` implementing the code table in the cross-unit contract
- `static bool PhoneMirrorLoop.IsLoop(string? sessionClientId, IReadOnlyList<DesktopViewer> viewers)` (ordinal match on `DesktopViewer.ClientId`, `Services/IDesktopViewerSource.cs:15`)

**Rules:** not focused and not hovered for 5 s continuously gives `EnterGlance(5, bitrate/4)` once; hidden or minimized enters glance at once; focus or hover gives `RestorePreset` (the caller also requests a keyframe); hidden for 5 min continuously gives `StopIdle`; nothing happens unless live; a preset change while in glance re-emits `EnterGlance`. Use the `TimeProvider` test double the `WatchingPillGrace` tests already use; add no package.

**English strings** (prefix `PhoneWindow_`; the per-code lines are in the contract table):

| Use | English |
|---|---|
| Window, tray item, card title | Phone window |
| No phone | No phone is connected. Open RemEx on your phone. |
| Ready | Your phone's screen can show here. |
| Buttons | Show my phone / Try again / Stop |
| Waiting | Waiting for your phone. Tap Start on the phone. |
| Live (accessible name) | Your phone's screen |
| FFmpeg, Windows | RemEx can't show video because FFmpeg is missing. Reinstall RemEx to fix this. |
| FFmpeg, Linux | RemEx can't show video because FFmpeg is missing. Install the ffmpeg package, then restart RemEx. |
| Mirror loop | Your phone is viewing this PC right now, so its screen isn't shown here. |
| Toolbar | Keep on top / Picture quality / Sharp / Balanced / Battery saver |
| Card | See your phone's screen in a window on this PC. / Open phone window / Keyboard shortcut / Change |
| Shortcut capture | Press the new shortcut. Use Ctrl, Alt or the Windows key with a letter, number or F key. |
| Shortcut clash | Another app already uses that shortcut. Pick a different one. |
| Shortcut on Linux | Keyboard shortcuts aren't available on Linux yet. |
| Preset hint | Sharpness changes apply the next time you show the phone. |

- [ ] Tests first: `PhoneGlancePolicyTests` (`FiveSecondsUnattendedEntersGlanceAtAQuarterBitrate`, `FourSecondsDoesNot`, `FocusRestoresThePreset`, `MinimizedGlancesAtOnce`, `FiveMinutesHiddenStops`, `NothingHappensUnlessLive`), `PhoneEndReasonTextTests` (`EveryKnownReasonHasItsOwnKey` with a non-empty check, `EveryPhoneWindowKeyExistsInAllNineFiles`, `AnUnknownReasonGetsTheFallback`), `PhoneMirrorLoopTests.AnotherPhoneViewingThePcIsNotALoop`. Implement.
- [ ] Inject: let 4 s qualify (`FourSecondsDoesNot` red); map `locked` to the battery key (`EveryKnownReasonHasItsOwnKey` red); return `viewers.Count > 0` (loop test red). Revert each.

### C-T5: `PhoneWindowViewModel`

**Files:** create `remex.desktop/ViewModels/PhoneWindowViewModel.cs`, `remex.desktop.tests/Fakes/FakePhoneScreenService.cs`, `remex.desktop.tests/ViewModels/PhoneWindowViewModelTests.cs`.

**Interfaces, consumes:** A-T1's contract file; C-T1, C-T3, C-T4; the `PostToUi` seam at `RemoteDesktopViewModel.cs:271`. **Produces:**
- `enum PhoneWindowState { NoPhone, Ready, Waiting, Live, Ended, DecoderMissing }`
- ctor `(Func<IPhoneScreenService?> resolveService, PhoneWindowStore store, TimeProvider time)`, each `Guard.NotNull`; the service is resolved on every use and a null is never cached
- Properties `State`, `StateKey`, `StateText`, `IsMirrorLoop`, `Phones`, `SelectedPhone`, `ShowPhonePicker`, `IsPinned`, `SelectedPreset`, `AspectRatio`, `Frames`; commands `ShowMyPhoneCommand`, `TryAgainCommand`, `StopCommand`
- Methods `SetAttention(bool focused, bool hovered, bool hidden)`, `OnDesktopViewersChanged(IReadOnlyList<DesktopViewer>)`, `AcceptOffer(PhoneScreenOffer offer)`, `RefreshPhones()`, `RememberBounds(PhoneWindowBounds)`, `Task CloseAsync()`

**Rules:** `Requesting` and `WaitingForPhone` both map to Waiting; `!DecoderAvailable` maps to DecoderMissing. Stop and close call `StopAsync("closed")`; the idle stop calls `StopAsync("idle")`. A preset change while live calls `Tune(fps, bitrate)` only (sharpness applies next session). Frames reach the mailbox only while Live. An offer from another phone while Live is ignored with a log line. A `RequestAsync` exception shows `disconnected`.

- [ ] Tests first: `EachPhaseMapsToItsState`, `ClosingStopsTheSession`, `GlanceTunesDownAndFocusRestoresWithAKeyframe`, `AnOfferRequestsWithItsOfferId`, `TheLoopNoticeShowsOnlyForTheSessionPhone`, `FramesAfterTheSessionEndedAreIgnored`, `PinAndBoundsAreSavedForThatPhone`, `PresetChangeWhileLiveTunes`. Implement.
- [ ] Inject: remove the `RequestKeyframe` call on restore (glance test red). Revert.

### C-T6: `PhoneWindow` and presenter

**Files:** create `remex.desktop/Views/PhoneWindow.axaml(.cs)`, `remex.desktop/Services/PhoneScreen/PhoneWindowPresenter.cs`, `remex.desktop.render.tests/PhoneWindowRenderTests.cs`.

**Interfaces, consumes:** the ownerless-show pattern in `Services/Routines/AvaloniaRoutineUi.cs:52-71`; C-T1, C-T3, C-T5. **Produces:** `PhoneWindowPresenter.ShowOrFocus()`, `Close()`, `IsOpen`; the presenter owns the single window.

- [ ] Tests first: `EachStateShowsItsOneLine` (six states through the fake), `ClosingStopsTheSessionOnce`, `TheToolbarHasNoPhaseTwoButtons`, `AScreenChangeRevalidatesBeforeSaving`.
- [ ] Implement. `ShowInTaskbar`, focusable, `ExtendClientAreaToDecorationsHint`; toolbar has pin, quality and Stop only. Aspect lock: correct the size in the `Resized` handler through `PhoneWindowSizing.Fit` with a re-entrancy guard. Restore through `PhoneWindowPlacement.Resolve` on show and again when the screen set changes; debounced save on move and resize. `Topmost` bound to `IsPinned`. Focus, pointer-over and `WindowState` feed `SetAttention`. `OnClosing` calls `CloseAsync`.
- [ ] Brushes: `GlassBaseDarkBrush` (body and letterbox), `CardBackgroundBrush`, `CardBorderBrush`, `TextPrimaryBrush`, `TextSecondaryBrush`, `AccentPrimaryBrush`, `AccentForegroundBrush`, `SystemErrorBrush`. Existing text classes only; no inline `FontSize`. `TypographyVocabularyTests` and `ThemeKeyCoverageTests` stay unchanged.

### C-T7: wiring

**Files:** modify `remex.desktop/App.axaml.cs` (DI `:88-117`, tray item `:865-930`, a new `WirePhoneWindow()` called after `:154`, `--view` `:264-270`), `Services/StartupViewArgument.cs` (add `IsPhoneWindowRequested(string[]?)`; leave `Navigators` untouched), `ViewModels/RemoteDesktopViewModel.cs` (init property `PhoneWindowCard`), `ViewModels/ShellViewModel.cs:1881-1885` (set it), `Views/RemoteDesktopView.axaml` (new Auto row above `ViewportBorder`, `:226`), `scripts/ui-palette-sweep.ps1` `:133` and `:353` (add the PhoneWindow view with `-WindowTitle 'Phone window*'`). Create `Views/PhoneWindowCard.axaml(.cs)`, `ViewModels/PhoneWindowCardViewModel.cs` and its tests.

- [ ] Run gitnexus `impact` on `StartupViewArgument`, `App.BuildTrayMenu` and `ShellViewModel.NavigateToRemoteDesktop`.
- [ ] Tests first: `PhoneWindowCardViewModelTests` (`AClashIsShownInTheCard`, `TurningTheShortcutOffUnregisters`, `LinuxSaysNotAvailable`, `AChangedShortcutIsSavedAndApplied`), `StartupViewArgumentTests.PhoneWindowIsRecognised`.
- [ ] Wire: `OfferReceived` opens the window and calls `AcceptOffer`. The hotkey's `Pressed` is marshalled to the UI thread, then calls `ShowOrFocus` and requests the last-used phone if it is available and the session is idle. `DesktopViewerMonitor.Instance` viewer changes feed `OnDesktopViewersChanged`. `PhonePresenceMonitor` changes feed `RefreshPhones`.
- [ ] Run the 13-cell sweep on `--view PhoneWindow` and `--view RemoteDesktop`. The sweep covers the no-phone or ready state; the other states rely on C-T6's render tests.
- [ ] Acceptance: sweep ledger clean; the Linux build (WSL command in `.claude/CLAUDE.md`) runs and the card shows the "not available" line.

---

## Join

### J1: docs, audience row, gate

- [ ] `docs/API_CONTRACTS.md`: a "Phone screen" section (endpoint, admission, the eight messages, the frame header, the code table).
- [ ] `docs/REGRESSION-GUARDS.md`: a guard "Phone screen uplink: phone-opened, no loopback, proof before token, `RPXF` never `RDXF`", naming the tests that pin it.
- [ ] `docs/CHANGELOG.md`: one entry for phase 1.
- [ ] Add the `ClientSurface.PhoneScreenUplink` scanner row over `$M/service/PhoneScreenUplink.kt` so `EveryTypeTheHostSendsDeclaresItsAudience` covers `phone_screen_keyframe` and `phone_screen_tune`.
- [ ] `./scripts/verify.ps1 -Scope all` reports VALID. Commit.

### J2: on real hardware

- [ ] Build the release APK and the Windows agent with `build-remex.ps1`; update the local PC install with `scripts/update-local-install.ps1`.
- [ ] Send the APK to Connor with SendUserFile. He runs the nine device checks above.
- [ ] PC checks during the same session: the tray item and Ctrl+Alt+P open the window; the window remembers its place per phone; unfocused for 5 s drops to glance and focus restores a sharp picture within 300 ms; closing the window ends sharing on the phone within 2 s.
- [ ] Close the unit beads; leave RemEx-lycq5 open for phases 2 and 3.
