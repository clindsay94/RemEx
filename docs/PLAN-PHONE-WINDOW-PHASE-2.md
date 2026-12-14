# Phone window, phase 2 (control): implementation plan

> **For agentic workers:** execute in the waves under "Execution order": one implementer per task chain writing
> tests first, then a reviewer per unit. Steps use checkbox (`- [ ]`) syntax for tracking.
> Read `docs/SPEC-PHONE-MIRROR.md` (§2, §8, §10, §11 phase 2) and `.claude/CLAUDE.md` before your first edit.
> Tasks carry anchors and signatures, not code bodies: read the anchored code, copy its pattern.
> Anchors were read on 2026-12-10 at `54695f53`; re-check a line number before trusting it.

**Goal:** once the phone's owner turns control on, the PC's mouse and keyboard drive the phone through the
phone window: taps, swipes, long press, scroll, pinch, Back/Home/Recents and key-by-key typing.

**Architecture:** the window maps pointer and keyboard events to `phone_screen_input` records; the host stamps,
gates and sends them down the phone-opened `/ws/phone-screen` uplink that already carries keyframe and tune; the
phone re-checks every input and replays it through a small accessibility service that cannot read the screen.
Three units (A2 core + PC host, B2 Android, C2 PC UI) meet at the contract below, then a join on real hardware.

**Tech stack:** as phase 1, plus Android `AccessibilityService` (`dispatchGesture`, `performGlobalAction`, the
API 33 accessibility input-method API).

**Spec:** `docs/SPEC-PHONE-MIRROR.md` (RemEx-lycq5), phase 2 only. Phase 3 (file drop, copy from the phone,
screenshot, app palette) is a later plan; Ctrl+C and Ctrl+K are reserved for it and are swallowed here.

## Needs Connor before work starts

1. **Three additive wire fields the spec does not name** (§8.2 is amended when approved):
   `phone_screen_input.scale` (pinch magnitude; the spec's fields give two points but no amount),
   `phone_screen_input.streamSerial` (so a tap mapped against a picture the phone has since rotated is dropped),
   and an optional `capabilities` object on `phone_screen_meta` (the only way the phone can tell the PC that
   control was turned on or off mid-session; a second response is dropped by `PhoneScreenRelay.cs:198`).
2. **No typing fallback.** The spec keeps "set the whole text or paste" as a fallback when no input connection is
   active. That fallback needs `canRetrieveWindowContent` (`findFocus`, `getRootInActiveWindow`), which the spec
   also forbids. This plan drops the fallback: text typed with no field focused on the phone is held for 1.5 s,
   then discarded. The alternative is window content on, which changes the Play declaration.
3. **The disclosure wording** is what Google reviews. B2-T6 lands a draft in `docs/PLAY-ACCESSIBILITY-DECLARATION.md`
   and in `strings.xml`; Connor approves the text before the join closes.

## Defaults chosen here (say so if any is wrong)

- The PC always asks with `wantsControl: true`; the phone's switch decides. Turning the switch on or off
  mid-session takes effect at once.
- The window has a control toggle (pause), remembered per phone, on by default. Paused clicks do nothing.
- Toolbar: Back, Home, Recents, Notifications. Lock is on the wire but has no button.
- A paste longer than 4096 characters is sent in order in 4096-character pieces, up to 32,768 characters; beyond
  that nothing is sent and the window says so for 4 s.
- F6 moves keyboard focus from the picture to the toolbar (Tab goes to the phone, so a keyboard-only user needs a
  way out). This is one key more than §8.3 intercepts.
- Ctrl+letter shortcuts on the phone, Home/End/PageUp/PageDown and horizontal scroll are out of phase 2.
- The service asks Android for no accessibility events at all (stricter than the spec).
- `verify.ps1 -Scope all` gains a second Gradle run of one test class with `-Premex.control=false`.
- The 13-cell palette sweep cannot reach a Live session, so the control row is covered by render tests and the
  device pass; a `--view` lever with a fake session is a child bead, not part of this plan.

## Execution order

One .NET build per tree at a time; one Gradle build at a time. The UI worktree is cut after A2-T1 lands, because
the mappers produce the `PhoneScreenInput` record that task adds.

| Wave | Main tree, .NET | Main tree, Android | UI worktree (`feat/phone-window-ui2`) |
|---|---|---|---|
| 1 | A2-T1 | B2-T1 (pure half, uncommitted arm) | |
| 2 | A2-T2 (one commit with B2-T1's parse arm), A2-T3 | B2-T2, B2-T3, B2-T4 | C2-T1, C2-T2, C2-T3 |
| 3 | A2-T4 | B2-T5 | merged back |
| 4 | C2-T4, C2-T5 | B2-T6 | |
| 5 | Join J1, J2 | | |

Workers do not commit and do not touch `docs/CHANGELOG.md`; the main session runs the gate and commits per task.
Before A2-T3: `npx gitnexus analyze --skip-agents-md`, then `impact` on `IPhoneScreenService` and
`PhoneScreenSessionState` (both had no index when this plan was written); record HIGH or CRITICAL in the bead.

## Global constraints

Everything in phase 1's "Global constraints" still binds (`docs/PLAN-PHONE-WINDOW-PHASE-1.md:37-53`), except its
last line. Added for phase 2:

- **The PC sends no input until this session's phone said `control: true`**, and never to an `app`-scoped session.
  Only `PhoneScreenSessionService` builds a `phone_screen_input` message.
- **The phone is the trust boundary.** It validates every input itself and reads `screen_pc_may_control` from
  DataStore on every input (`dataStore.data.first()`), never from a cached or collected snapshot.
- The accessibility service config never sets `canRetrieveWindowContent`, requests no event types, and the service
  source never calls `getSurroundingText`, `findFocus`, `getRootInActiveWindow` or `getWindows`.
- Input is dropped while the keyguard is locked. The service never clicks a system dialog and never unlocks.
- No low-level keyboard hook on the PC. Handlers attach to the `Video` control only, never the window or the
  caption row.
- No new message type beyond `phone_screen_input`. `protocolVersion` stays 2.
- Do not bump the version (3.2.0, code 39).

## Cross-unit contract

`phone_screen_input`, PC to phone, text frame on `/ws/phone-screen`, inside a `RemexMessage` envelope (slot
`phoneScreenInput`). Unused fields are omitted; a field the kind does not use refuses the input.

| Field | Meaning |
|---|---|
| `sessionId`, `seq`, `streamSerial` | stamped by the host. `seq` is a `long` from 1, +1 per message sent, per session; the phone drops `seq <= last`. `streamSerial` is the serial of the latest meta the PC received; the phone drops a mismatch |
| `x`, `y`, `x2`, `y2` | `float`, 0..1 of the meta width and height, origin top-left. Non-finite refuses; finite out-of-range clamps to the edge on the PC and is refused on the phone |
| `durationMs` | `int` |
| `dy` | `float`, wheel detents, positive = wheel up |
| `scale` | `float`, end span / start span |
| `keyName`, `meta`, `text` | see rows below. `meta` is a bitmask: 1 Shift, 2 Ctrl, 4 Alt (0..7) |

| `kind` | Fields | Bounds and phone behaviour |
|---|---|---|
| `tap` | `x,y` | one 50 ms stroke |
| `longPress` | `x,y`, optional `durationMs` | 300..3000; omitted means 600 |
| `swipe` | `x,y,x2,y2,durationMs` | 30..3000, required |
| `scroll` | `x,y,dy` | -10..10, non-zero; the phone swipes 0.12 of the screen height per detent, at most 0.8, finger moving down for positive `dy` |
| `pinch` | `x,y,scale`, optional `durationMs` | `scale` 0.25..4 and at least 0.01 from 1; `x,y` is the centre; 50..1000, omitted means 200; the phone synthesises two symmetric strokes |
| `global` | `keyName` | `back`, `home`, `recents`, `notifications`, `lock` |
| `key` | `keyName,meta` | `Enter`, `Backspace`, `Delete`, `ArrowLeft`, `ArrowRight`, `ArrowUp`, `ArrowDown`, `Tab`, `Escape` |
| `text` | `text` | 1..4096 UTF-16 units; CRLF normalised to LF; lone surrogates and C0 controls other than LF and Tab refused |

Other points fixed here:

| Point | Decision |
|---|---|
| Capabilities | `phone_screen_response.capabilities` reports the truth at accept time. `phone_screen_meta` gains optional `capabilities {control, typing}`; absent means unchanged; the latest report wins in either direction. The phone re-sends meta whenever either value changes, including when Android unbinds the service |
| `control` is true when | build switch on, `screen_pc_may_control` on, the service is connected, and the capture is whole-screen |
| `typing` is true when | `control` is true (API 33 is below `minSdk` 34, so the input-method API is always present) |
| `key` and `text` | also need `typing` |
| App picker | offered when `pickOneApp && !(wantsControl && control)`. Today `ScreenMirrorController.kt:221` drops the picker on `wantsControl` alone, which would kill "pick one app" now that the PC always asks |
| PC state | `PhoneScreenSessionState` gains `ControlAvailable`, `TypingAvailable`, `ControlBlockedReason` (`not_requested`, `off`, `app_scope`). `ControlAvailable` = Live, control requested, scope `screen`, latest report says `control`. The response and the first meta race on two sockets; either order ends in the same state |
| PC API | `PhoneScreenInputResult SendInput(PhoneScreenInput input)`: synchronous, non-blocking, never throws |
| PC send path | a per-session queue (cap 32) with one pump into `MessageSerializer.SendAsync`, so input shares the socket gate with keyframe and tune and keeps its order. A full queue drops the new input. Anything queued longer than 750 ms is discarded, never delivered late |
| PC rate | scroll merges into a queued scroll at the same point, at most one sent per 50 ms; everything else a token bucket, 60/s, burst 20 |
| Phone ordering | one consumer coroutine, never the OkHttp reader thread; `dispatchGesture` cancels a gesture in flight, so `perform` returns only after `GestureResultCallback` fires and the next input waits |
| Typing before the field is ready | text and keys are held up to 1.5 s for an input connection, then dropped |
| Named keys on the phone | `sendKeyEvent`; Enter uses `performEditorAction` when the field declares an action |
| Uplink text frame size | the phone accepts up to 16 KiB |
| Pointer thresholds (PC) | superseded for the left button by live touch (RemEx-lycq5.18, `docs/API_CONTRACTS.md` §13); as first built: drag becomes a swipe past 8 DIP; long press sent once at 500 ms while held, release adds nothing; swipe `durationMs` clamped 50..3000; wheel coalesced over 50 ms; Ctrl+wheel is `scale` 1.25 per notch up, 0.8 per notch down |
| Bars | a press in the letterbox bars sends nothing; a swipe ending there clamps to the picture edge |
| Activating click | a press within 200 ms of the window's `Activated` is swallowed, so focusing the window never taps the phone |
| Key repeat (PC) | Backspace, Delete, arrows and text repeat; Enter, Tab, Escape and Ctrl+V send once per press |
| Shortcuts | need Ctrl without Alt, so AltGr letters stay text. Ctrl+V pastes; Ctrl+C and Ctrl+K are swallowed; Escape is `global back` |
| Control notification | "Your PC is controlling this phone" while a Live session reports `control: true` |

What the window shows when control is unavailable (Unit C2 owns the text):

| State | Line |
|---|---|
| `off` | Control is off. Turn on "Let your PC control this phone" in RemEx on the phone. |
| `app_scope` | Control needs the whole screen. This share shows one app. |
| paused on the PC | Control is paused. |
| paste over the cap | That's too much text to paste at once. |

## Review focus

1. **Android turns the service off while the switch stays on** (force stop, crash, the user toggling it in system
   settings). Nothing would tell the PC and clicks would vanish. Pinned by B2-T5
   `serviceDisconnect_resendsMetaWithControlFalse` and A2-T3 `AMetaTurningControlOffRaisesStateChanged`.
2. **Click a field, then type at once.** The first characters arrive before the input connection starts. Pinned by
   B2-T2 `textBeforeInputStarts_isHeldThenCommittedInOrder`.
3. **A wheel burst cancels the gesture still running**, so scrolling feels dead although everything was sent.
   Pinned by B2-T2 `secondGesture_waitsForFirstToFinish` and `scrollBurst_isCoalesced`, and A2-T4
   `AWheelFloodMergesIntoOneScroll`.
4. **A tap during rotation lands elsewhere.** Pinned by C2-T4 `InputIsDroppedWhileThePictureAndMetaDisagree` and
   B2-T2 `staleStreamSerial_isDropped`.
5. **IME users type nothing** (Hindi is a shipped locale; Win32 disables IMM when the focused control offers no
   input-method client). Pinned by C2-T5 `TheSurfaceOffersAnInputMethodClient`, plus a hardware check.

Unverified until the device pass, each with its stop rule:
- Gestures and input-connection typing with window content off. If typing fails, stop and ask Connor.
- A service with `exported="false"` and no event types still binds.
- `Activated` precedes the activating `PointerPressed` on Win32 (the 200 ms rule rests on it).
- IME commit delivery with `SupportsPreedit=false`; any Linux IME path.
- Android's restricted-settings steps for a sideloaded install (no public API detects the state).

---

## Unit A2: shared protocol (remex.core) and PC host (remex.agent)

### A2-T1: record, validator, UI-facing input type
- [ ] Modify `remex.core/Messages/PhoneScreen/PhoneScreenMessages.cs` (new record after `:123`;
  `PhoneScreenMetaPayload` `:86-107` gains `PhoneScreenCapabilities? Capabilities`), `RemexMessage.cs` (slot after
  `:583`, constant after `:963`), `RemexJsonSerializerContext.cs:193`, `CoordinateValidation.cs` (after `:62`),
  `remex.core/Services/PhoneScreen/IPhoneScreenService.cs` (types only in this task).
- [ ] Create `remex.core/Validation/PhoneScreenInputValidation.cs`.

**Produces:**
- `sealed record PhoneScreenInputPayload { string SessionId; long Seq; long StreamSerial; string Kind; float? X, Y, X2, Y2; int? DurationMs; float? Dy; float? Scale; string? KeyName; int? Meta; string? Text; }`
- `PhoneScreenInputKinds`, `PhoneScreenGlobalKeys`, `PhoneScreenKeyNames` constant classes; `MessageTypes.PhoneScreenInput`
- `sealed record PhoneScreenInput(string Kind, float? X = null, float? Y = null, float? X2 = null, float? Y2 = null, int? DurationMs = null, float? Dy = null, float? Scale = null, string? KeyName = null, int Meta = 0, string? Text = null)` (no session, seq or serial; the service stamps them)
- `enum PhoneScreenInputResult { Queued, NotLive, ControlOff, AppScoped, TypingOff, Invalid, Busy, Throttled }`
- `public static bool CoordinateValidation.TryClampUnit(float value, out float unit)`
- `public static bool PhoneScreenInputValidation.TryNormalize(PhoneScreenInputPayload? input, [NotNullWhen(true)] out PhoneScreenInputPayload? normalized, [NotNullWhen(false)] out string? error)`
- `public static IReadOnlyList<string> PhoneScreenInputValidation.SplitText(string text)` (pieces of 4096 units or fewer, never inside a surrogate pair)

**Tests,** `PhoneScreenInputValidationTests`: `EveryKindAcceptsItsOwnFields`, `ANonFiniteFloatIsRefused` (each
float field), `AnOutOfRangeCoordinateClampsToTheEdge`, `AKindMissingARequiredFieldIsRefused`,
`AFieldTheKindDoesNotUseIsRefused`, `DurationsAreBounded`, `AnUnknownKindGlobalOrKeyIsRefused`,
`MetaIsAThreeBitMask`, `AWindowsPasteWithCrLfIsNormalised`, `TextOver4096OrWithALoneSurrogateIsRefused`,
`ALongPasteSplitsOnCharacterBoundaries`. `PhoneScreenWireTests`: input rows in the generators (`:80-99`,
`:162-164`), `AMetaWithoutCapabilitiesStillDeserializes`, `UnusedInputFieldsStayOffTheWire`.

**Inject:** `TryClampUnit` accepts NaN (`ANonFiniteFloatIsRefused` red); drop the unused-field check.
**Run:** `dotnet test remex.core.tests/remex.core.tests.csproj --filter "FullyQualifiedName~PhoneScreen|FullyQualifiedName~CoordinateValidation"`

### A2-T2: audience (one commit with B2-T1's Kotlin parse arm)
- [ ] `MessageAudience.cs:191`: `[MessageTypes.PhoneScreenInput] = ClientSurface.PhoneScreenUplink`.
- `EveryDeclaredAudienceReallyReceivesIt` (`MessageAudienceTests.cs:236`) scans the `when` arms of
  `parsePhoneScreen` (`PhoneScreenWire.kt:136-153`), so the row is red until `PhoneScreenWire.INPUT ->` exists.
- No `AndroidNativeExports` change: uplink text is parsed in Kotlin (`PhoneScreenUplink.kt:199-201`).

**Inject:** delete the Kotlin arm.
**Run:** `--filter "FullyQualifiedName~MessageAudience|FullyQualifiedName~HostToClientRouting"`

### A2-T3: capabilities and state
- [ ] Modify `IPhoneScreenService.cs:13,:15`; `PhoneScreenSessionService.cs` (`:197` `WantsControl`, `OnResponse`
  `:535-541` which today never reads capabilities, `OnText` `:424-451`, `Snapshot` `:751-761`, `Session`
  `:812-831`); `PhoneScreenValidation.TryValidateMeta` `:31`; `PhoneWindowPresets.cs:17-19` (the window passes
  `WantsControl: true`); `PhoneScreenSessionServiceTests.cs:177` (the phase 1 assert that it is false).

**Produces:** `PhoneScreenSessionState(..., bool DecoderAvailable, bool ControlAvailable = false, bool TypingAvailable = false, string? ControlBlockedReason = null)`;
`PhoneScreenPreset(int MaxLongEdge, int Fps, int BitrateKbps, bool WantsControl = false)`.

**Tests,** `PhoneScreenSessionServiceTests`: `TheRequestCarriesWantsControlFromThePreset`,
`ControlIsAvailableOnceThePhoneSaysSoAndTheSessionIsLive`, `TheResponseArrivingAfterMetaStillEnablesControl`,
`AnAppScopedSessionReportsAppScope`, `AMetaTurningControlOffRaisesStateChanged`,
`AMetaTurningControlOnMidSessionEnablesIt`, `AMetaWithoutCapabilitiesChangesNothing`,
`APhaseOnePhoneNeverGetsControl`.

**Inject:** `Snapshot` ignores scope (`AnAppScopedSessionReportsAppScope` red).

### A2-T4: the gate and the pump
- [ ] Modify `PhoneScreenSessionService.cs` (method after `:277`, queue on `Session` `:812`, pump started where
  `session.Uplink = ws` `:299`, queue emptied in `EndAsync` `:625`), `IPhoneScreenService.cs`,
  `remex.desktop.tests/Fakes/FakePhoneScreenService.cs:6`, the render tests' `HostDouble`.

**Produces:** `PhoneScreenInputResult SendInput(PhoneScreenInput input);`
`internal const int InputQueueCapacity = 32, InputMaxAgeMs = 750, ScrollIntervalMs = 50;`

**Tests:**
- **`InputIsRefusedUntilThePhoneSaysControlTrue`** (spec acceptance): no `phone_screen_input` reaches
  `FakeUplinkSocket` before the response, with `control: false`, with no capabilities, or in `WaitingForPhone`.
  **Inject:** remove the control check.
- **`AnAppScopedSessionRefusesControl`** (spec acceptance). **Inject:** remove the scope check.
- `InputStopsWhenAMetaTurnsControlOff`, `KeyAndTextNeedTyping`, `SeqCountsUpFromOnePerSession`,
  `InputCarriesTheLatestStreamSerial`, `InputKeepsItsOrderAroundAKeyframe`, `AStalledUplinkNeverQueuesPastTheCap`
  (the fake gains a send hold), `AStaleInputIsDiscardedNotDeliveredLate`, `AWheelFloodMergesIntoOneScroll`,
  `AnInvalidInputIsNeverSent`, `EndingTheSessionEmptiesTheQueue`.
- `OnlyTheSessionServiceBuildsAnInputMessage`: a source scan of remex.agent and remex.desktop, with an
  anti-vacuity assert that the service itself is found.

**Run:** `dotnet test remex.agent.tests/remex.agent.tests.csproj --filter "FullyQualifiedName~PhoneScreen"` (elevated).

---

## Unit B2: Android app

Paths: `$M` = `remex.android/app/src/main/java/com/clindsay94/remex`, `$T` = the same under `src/test`,
`$R` = `remex.android/app/src/main/res`, `$G` = `remex.android/app/build.gradle.kts`.

One class, from `remex.android`:
`.\gradlew.bat :app:testReleaseUnitTest --tests "com.clindsay94.remex.screenmirror.<Class>" --console=plain`

Order: T1, then T2 + T3 + T4 in parallel, then T5 (the join), then T6. T6 owns every `strings.xml` edit.

Checked on developer.android.com, 2026-12-10: `InputMethod`, `getInputMethod()` and `onCreateInputMethod()` are
API 33 and the XML flag is `flagInputMethodEditor`; `dispatchGesture` needs `android:canPerformGestures="true"`
and cancels any gesture in progress; `getMaxStrokeCount()` and `getMaxGestureDuration()` have no documented
values, so read them at runtime; `ManifestFiles.addStaticManifestFile` (AGP 8.3.1+; the repo is on 9.2.1) has the
highest merge priority, so `tools:node="remove"` in it deletes the main manifest's element.

### B2-T1: wire and mapper (pure)
- [ ] Modify `$M/screenmirror/PhoneScreenWire.kt` (`PhoneScreenInbound` `:6`, constants `:62`, `responseJson`
  `:67-81`, `metaJson` `:92`, `parsePhoneScreen` `:136-152`). Create `$M/screenmirror/ControlInput.kt`.

**Produces:**
- `PhoneScreenInbound.Input(sessionId: String, seq: Long, streamSerial: Long, kind: InputKind, x: Float?, y: Float?, x2: Float?, y2: Float?, durationMs: Int?, dy: Float?, scale: Float?, keyName: String?, meta: Int, text: String?)`
- `enum class InputKind(val wire: String)`; `data class MirrorCapabilities(val control: Boolean, val typing: Boolean)`
- `responseJson(requestId, accepted, reason, capabilities: MirrorCapabilities = NONE)`; `metaJson` gains the same parameter and writes `capabilities`
- `sealed interface ControlCommand { Gesture(strokes: List<ControlStroke>); Global(action: GlobalAction); Key(key: NamedKey, meta: Int); Text(text: String) }`
- `fun mapControlInput(input: PhoneScreenInbound.Input, displayW: Int, displayH: Int): ControlCommand?`

**Tests:** `PhoneScreenInputWireTest.input_roundTripsAllFields`, `.coordinateOutsideUnitRangeOrNaN_isIgnored`,
`.textOver4096_isIgnored`, `.unknownKindOrKeyName_isIgnored`, `.fieldTheKindDoesNotUse_isIgnored`,
`.response_reportsCapabilities`, `.meta_carriesCapabilities`; `ControlMapperTest.tap_isOneStrokeAtDisplayPixel`,
`.scroll_movesTwelveHundredthsPerDetent_cappedAtEightTenths`, `.pinch_isTwoSymmetricStrokes`,
`.durations_areClamped`, `.global_mapsFiveNames`.

**Inject:** accept `x = 1.5` (`coordinateOutside...` red).

### B2-T2: gate and ordering (pure, fakes only)
- [ ] Create `$M/screenmirror/ControlGate.kt`, `$T/screenmirror/ControlGateTest.kt`, `FakeControlPorts.kt`.

**Produces:**
- `enum class ControlRefusal { BUILD_OFF, SWITCH_OFF, SERVICE_OFF, LOCKED, APP_SCOPE, WRONG_SESSION, STALE_SERIAL, REPLAYED_SEQ, UNMAPPABLE }`
- `data class ControlSession(val sessionId: String, val scope: CapturedScope, val streamSerial: Long)`
- `interface ControlPorts { suspend fun pcMayControl(): Boolean; fun isLocked(): Boolean; fun serviceConnected(): Boolean; fun typingReady(): Boolean; fun displaySize(): Pair<Int, Int>; suspend fun perform(command: ControlCommand): Boolean }`
- `class ControlGate(buildEnabled: Boolean, ports: ControlPorts, clock: () -> Long) { suspend fun onInput(input: PhoneScreenInbound.Input, session: ControlSession?): ControlRefusal? }`
- `fun coalesceScrolls(pending: List<PhoneScreenInbound.Input>): List<PhoneScreenInbound.Input>`

| Mutation | Test that goes red |
|---|---|
| read the switch once per session | `switchTurnedOffBetweenInputs_secondIsDropped` |
| skip `isLocked` | `input_whileLocked_isDropped` (spec acceptance) |
| skip the scope check | `appScopedSession_refusesControl` (spec acceptance) |
| skip `serviceConnected` | `serviceOff_refuses_performsNothing` |
| ignore `buildEnabled` | `buildOff_refuses` |
| accept any serial | `staleStreamSerial_isDropped` |

Also `replayedSeq_isDropped`, `secondGesture_waitsForFirstToFinish`, `scrollBurst_isCoalesced`,
`textBeforeInputStarts_isHeldThenCommittedInOrder`, `textHeldPast1500ms_isDropped`.

### B2-T3: build switch
- [ ] `$G:145` (`BuildConfig.CONTROL_ENABLED`), `$G:271-282` (test system properties `remex.control`,
  `remex.mergedManifest`), `$G:427-428` (`variant.sources.manifests.addStaticManifestFile` for the overlay when the
  property is false, and `SingleArtifact.MERGED_MANIFEST` wired as a test input). Create
  `app/src/controlOff/AndroidManifest.xml` (`tools:node="remove"` on the service) and
  `$T/screenmirror/ControlBuildSwitchTest.kt`. `scripts/verify.ps1:842` gains a second run of this class with
  `-Premex.control=false`.

**Tests:** `mergedManifest_matchesRemexControlProperty` (anti-vacuity: `ScreenMirrorService` is present; when
false, no service holds `BIND_ACCESSIBILITY_SERVICE`), `capabilities_falseWhenBuildOff`.
**Inject:** remove the `addStaticManifestFile` line (red under `false`). The manifest path comes from the artifact
API, never a hardcoded `build/intermediates` path.

### B2-T4: service, config, manifest
- [ ] Create `$M/service/RemexControlService.kt`, `$R/xml/remex_control_service.xml`; manifest entry after `:369`
  (`exported="false"`, `BIND_ACCESSIBILITY_SERVICE`); `$T/screenmirror/ControlServiceConfigTest.kt` (parsing
  pattern from `ScreenMirrorManifestTest.kt:13-24`).

**Produces:** `class RemexControlService : AccessibilityService()` with
`companion object { val connected: StateFlow<Boolean>; fun typingReady(): Boolean; suspend fun perform(command: ControlCommand): Boolean }`.
`perform` returns only after `GestureResultCallback` fires.

**Tests:** `config_doesNotRequestWindowContent` (spec acceptance), `config_gesturesAndInputMethodFlagOnly`,
`config_isNotAccessibilityTool`, `config_requestsNoEventTypes`, `manifest_serviceNeedsBindAccessibilityPermission`,
`source_readsNoScreenOrFieldText` (anti-vacuity on the file scan).
**Inject:** add `android:canRetrieveWindowContent="true"` (first test red).

### B2-T5: binding (the join for T1 to T4)
- [ ] `$M/service/ScreenMirrorService.kt`: `onUplinkText` `:295-301` gets an `Input` branch feeding one consumer
  coroutine; `ScreenMirrorPlan` `:48`; `sendMeta` `:345-356` (capabilities, re-sent when the switch or
  `RemexControlService.connected` changes); notification title `:451`.
- [ ] `$M/service/ScreenMirror.kt:78-81,153-167,197` (real `ControlPorts`), `$M/screenmirror/ScreenMirrorController.kt:221`
  (the picker rule) and the `responseJson` callers `:124,:130,:213,:255`, `$M/screenmirror/MirrorPorts.kt:22-29,67-69`,
  `$M/data/SettingsManager.kt` after `:964`, the uplink's inbound text frame limit (16 KiB).

**Produces:** `val pcMayControlFlow: Flow<Boolean>`, `suspend fun pcMayControlNow(): Boolean`,
`suspend fun setPcMayControl(enabled: Boolean)` (key `screen_pc_may_control`, default false);
`fun interface MirrorControlStatus { fun available(): Boolean }` as a controller port; `MirrorConsentPrompt.control: Boolean`.

**Tests,** `ScreenMirrorControllerTest`: `wantsControl_available_reportsControlTrue_noPicker`,
`wantsControl_unavailable_keepsPicker_reportsFalse`, `refusal_reportsAllCapabilitiesFalse`,
`serviceDisconnect_resendsMetaWithControlFalse`, `switchTurnedOnMidSession_resendsMetaWithControlTrue`.
**Inject:** report `control` true unconditionally (second test red).
**Acceptance:** every `ControlPorts` member has a production caller, listed in the hand-back.

### B2-T6: switch, disclosure, help, strings, Play documents
- [ ] Create `$M/screenmirror/ControlOptIn.kt`, `$M/ui/screens/ControlDisclosureScreen.kt`,
  `docs/PLAY-ACCESSIBILITY-DECLARATION.md` (the declaration text, the disclosure wording, the review-video
  script: open the app, the full disclosure, accept, decline, the feature in use).
- [ ] `$M/ui/screens/ScreenSharingSettingsTab.kt` after `:113` (reuse `SwitchRow` `:124`; a "turn it on again"
  row when the switch is on but the service is off), `$M/ui/components/PhoneScreenConsentHost.kt:78-84` (a line
  saying the PC will be able to control the phone), `$R/values/strings.xml` after `:1920`, then
  `uv run python scripts/import_play_translations.py --fill-english`.

**Produces:** `enum class OptInStep { NOTHING, SHOW_DISCLOSURE, SET_ON, SET_ON_THEN_OPEN_SETTINGS, SET_OFF }`,
`object ControlOptIn { fun onSwitch(requestedOn: Boolean, serviceEnabled: Boolean): OptInStep; fun onDisclosure(accepted: Boolean): OptInStep }`.
The disclosure shows whenever the switch goes on while the service is disabled; the key is the only acceptance
record. The deep link is `Settings.ACTION_ACCESSIBILITY_SETTINGS`. The restricted-settings help shows when
`packageSource != PACKAGE_SOURCE_STORE`, with a button to App info.

**Tests,** `ControlOptInTest`: `decline_leavesSwitchOff` (spec acceptance),
`declineThenSwitchAgain_showsDisclosureAgain`, `accept_setsOn_thenOpensSettings`, `switchOff_needsNoDisclosure`.
**Inject:** decline returns `SET_ON` (first test red).

---

## Unit C2: PC UI (remex.desktop)

Filter: `dotnet test remex.desktop.tests/remex.desktop.tests.csproj --filter "FullyQualifiedName~<Class>"`; the
same shape for `remex.desktop.render.tests`.

Avalonia 12.1.1 facts read from source: KeyDown and TextInput go to the focused element, so `Video` must be
focusable and focused; Win32 drops the character after a handled KeyDown, so printable KeyDown stays unhandled; a
handled Tab moves no focus; `KeyEventArgs` has no repeat flag; wheel `Delta.Y` is 1.0 per notch and fractional on
touchpads; the clipboard is read through `IHostClipboard.GetTextAsync` (`remex.core/Services/Clipboard/IHostClipboard.cs:41`;
confirm it is registered in desktop DI before relying on it).

### C2-T1: picture layout and pointer mapper (pure)
- [ ] Create `remex.desktop/Services/PhoneScreen/PhonePictureLayout.cs`, `PhonePointerMapper.cs`, tests under
  `remex.desktop.tests/Services/PhoneScreen/`. Modify `Controls/VideoSurface.cs:77-85` to draw through the layout,
  so the painted rectangle and the mapped rectangle cannot drift apart.

**Produces:**
- `readonly record struct PhonePicture(double ControlWidth, double ControlHeight, int PictureWidth, int PictureHeight)`
- `static bool PhonePictureLayout.TryGetRect(in PhonePicture p, out double x, out double y, out double width, out double height)`
- `static bool PhonePictureLayout.TryNormalise(in PhonePicture p, double px, double py, bool clamp, out double nx, out double ny)`
- `enum PhonePointerButton { Left, Right, Middle }`
- `PhonePointerMapper`: `void WindowActivated(long nowMs)`, `void Press(PhonePointerButton b, double px, double py, in PhonePicture p, long nowMs)`, `void Move(double px, double py)`, `PhoneScreenInput? Release(double px, double py, in PhonePicture p, long nowMs)`, `void Wheel(double px, double py, double deltaY, bool ctrl, in PhonePicture p, long nowMs)`, `long? DueMs`, `PhoneScreenInput? Elapsed(long nowMs)`, `void Cancel()`

**Tests:** `AClickIsATapAtThePictureFraction` (pillarbox and letterbox), `APressInTheBarsIsNothing`,
`ADragPastEightDipIsASwipeWithItsDuration`, `ASwipeReleasedInTheBarsEndsAtThePictureEdge`,
`HoldingIsOneLongPressAndReleaseAddsNothing`, `RightIsBackAndMiddleIsHome`, `AWheelBurstBecomesOneScroll`,
`CtrlWheelIsAPinchAtThePointer`, `TheActivatingClickIsSwallowed`, `CancelSendsNothing`.
**Inject:** normalise against the control size (first test red).

### C2-T2: key mapper (pure)
- [ ] Create `PhoneKeyMapper.cs` and tests, same folders.

**Produces:**
- `enum PhoneKey { Enter, Backspace, Delete, Left, Right, Up, Down, Tab, Escape, F6, V, K, C, Other }`
- `enum PhoneKeyAction { PassThrough, Send, Paste, Swallow, LeavePicture }`
- `readonly record struct PhoneKeyResult(PhoneKeyAction Action, PhoneScreenInput? Input)`
- `PhoneKeyResult KeyDown(PhoneKey key, bool shift, bool ctrl, bool alt)`, `void KeyUp(PhoneKey key)`, `void Reset()`, `PhoneScreenInput? Text(string? text)`
- `static IReadOnlyList<PhoneScreenInput> Paste(string? clipboard, out bool tooLong)` (uses `SplitText`; cap 32,768)

**Tests:** `NamedKeysCarryTheirMeta`, `EscapeIsBack`, `PrintableKeysPassThrough`, `CtrlKAndCtrlCAreSwallowed`,
`AltGrLettersAreTextNotShortcuts`, `HeldEnterTabEscapeSendOnce`, `HeldBackspaceAndArrowsRepeat`,
`ResetForgetsHeldKeys`, `ControlCharactersAreNotText`, `F6LeavesThePicture`, `ALongPasteGoesInOrderedPieces`,
`PasteOverTheCapSendsNothing`, `PasteNormalisesLineEndings`.
**Inject:** drop the "no Alt" condition (the AltGr test red).

### C2-T3: strings (the only resx task)
- [ ] `scripts/resx_add_keys.py` across the 9 files in `remex.desktop/Localization/`: `PhoneWindow_Back`, `_Home`,
  `_Recents`, `_Notifications`, `_ControlToggle`, `_ControlPaused`, `_ControlNotEnabled`, `_ControlSingleApp`,
  `_PasteTooLong`. Add `ButtonVocabularyTests` entries if it flags the new buttons (precedent `:293`).

### C2-T4: view model
- [ ] Modify `ViewModels/PhoneWindowViewModel.cs` (ctor `:65`, `ApplySession` `:382`), `PhoneWindowSettings.cs:10`
  (`HashSet<string> ControlPausedPhones`), `PhoneWindowStore.cs:78`, `PhoneWindowServiceCollectionExtensions.cs:30`,
  both `TestPhoneWindowServices.cs`.

**Produces:** `enum PhoneControlState { Hidden, Active, Paused, NotEnabledOnPhone, SingleApp }`; `ControlState`,
`ShowControlRow`, `ShowControlButtons`, `IsControlPaused`, `ControlLineText` (key lookup, no `string.Format`);
`BackCommand`, `HomeCommand`, `RecentsCommand`, `NotificationsCommand`; `bool TrySend(PhoneScreenInput input)`;
`Task PasteAsync()`; ctor gains `IHostClipboard clipboard`.

**Tests,** `PhoneWindowViewModelTests`: `ControlIsOfferedOnlyWhenThePhoneGrantedIt`,
`NothingIsSentBeforeThePhoneGrantedControl`, `ASingleAppShareSaysWhy`,
`PausingStopsEveryInputAndIsRememberedForThatPhone`, `TypingNeedsTheTypingCapability`,
`PasteSendsTheClipboardText`, `AnOversizedPasteSaysSoAndSendsNothing`, `ControlFollowsAMidSessionChange`,
`InputIsDroppedWhileThePictureAndMetaDisagree`, `NothingIsSentAfterTheSessionEnded`.
**Inject:** remove the availability check in `TrySend` (the second test red; the UI half of the spec acceptance).

### C2-T5: window wiring
- [ ] `Views/PhoneWindow.axaml`: a `ControlRow` after `:75` inside `ChromeHost`, shown while Live, with
  `BackButton`, `HomeButton`, `RecentsButton`, `NotificationsButton`, `ControlToggle`, `ControlLine`. Classes as
  `PinButton` `:55`, text theme as `:49`, no inline `FontSize`, no hex. Nav buttons `Focusable="False"`. `Video`
  `:80` gets `Focusable="True"`.
- [ ] `Views/PhoneWindow.axaml.cs`: handlers on `Video` only for PointerPressed (focus, capture; precedent
  `Controls/ZoomableImage.cs:95`), Moved, Released, CaptureLost, WheelChanged, KeyDown, KeyUp, TextInput,
  TextInputMethodClientRequested. One `DispatcherTimer` drives `DueMs`. `Activated` `:65` calls `WindowActivated`
  and focuses `Video`; `Deactivated` `:66` calls `Cancel` and `Reset`. Re-fit when the `ChromeHost` height changes
  (`:177`). The caption row (`:46-47`) and `PhoneGlancePolicy` are untouched.

**Render tests,** `PhoneWindowRenderTests.cs` (`HostDouble` `:239` gains `Inputs`): replace
`TheToolbarHasNoPhaseTwoButtons` `:118` with `ControlButtonsShowOnlyWhenThePhoneGrantedControl`; add
`AClickOnThePictureSendsATap`, `APressInTheBarsSendsNothing`, `AClickOnTheCaptionRowSendsNothing`,
`TypedTextReachesThePhone`, `TabGoesToThePhoneAndFocusStaysOnThePicture`, `F6MovesFocusToTheToolbar`,
`TheBackButtonKeepsFocusOnThePicture`, `TheSurfaceOffersAnInputMethodClient`, `ViewOnlyShowsTheReasonLine`,
`PausedClicksSendNothing`, `TheControlRowDoesNotLetterboxThePicture`. `TheCaptionRowDragsTheWindow` `:219` and
`AWindowOpenedAfterACloseStillShowsThePicture` stay green.
**Inject:** leave Tab unhandled (the Tab test red).

---

## Join

### J1: docs, gate
- [ ] `docs/API_CONTRACTS.md` §13 (`:724`; rows `:743-746`; the phase 1 sentences `:755-758`).
- [ ] `docs/REGRESSION-GUARDS.md`, new entry after `:536`: "Phone screen: the PC sends no input until this
  session's phone said `control: true`", anchored to `SendInput`, pinned by the two acceptance tests and the scan.
  A second entry: "The control service never requests window content", anchored to the config test.
- [ ] `docs/SPEC-PHONE-MIRROR.md` §8.1 and §8.2 amended for the three fields and the dropped fallback, once
  Connor has approved them. `docs/CHANGELOG.md`.
- [ ] `TypographyVocabularyTests.cs:84` baseline stays 65. 13-cell sweep with `--view PhoneWindow` for the
  phase 1 states (no scripted keys or focus).
- [ ] `./scripts/verify.ps1 -Scope all` reports VALID. Windows verified; Linux under WSL as far as it goes, with a
  bead for what could not be checked.

### J2: on real hardware (Connor's phone, sideloaded APK, PC build from `update-local-install.ps1`)
- [ ] The phase 1 checks still parked under RemEx-lycq5.4 (drag by the top row; picture after reopen) pass first.
- [ ] Enable flow: switch, disclosure, accept, system settings, restricted-settings step as the help describes;
  decline leaves the switch off and the app usable.
- [ ] Tap, swipe, long press, wheel scroll, Ctrl+wheel pinch.
- [ ] Back, Home, Recents, Notifications from the toolbar; right click Back; middle click Home.
- [ ] Typing, Backspace and Enter in a chat field; Ctrl+V with a short clip and with a 4,000-character clip.
- [ ] Each "Unverified" item under Review focus, with its stop rule.
- [ ] Clicking the unfocused window over a Send button sends nothing.
- [ ] Switch off mid-session stops input at once and the window says why; switch on mid-session lights it up.
- [ ] Turning the service off in Android settings mid-session greys the toolbar within 2 s.
- [ ] Locking the phone ends the session; nothing is replayed after unlock.
- [ ] A "pick one app" share shows the single-app line and sends nothing.
- [ ] Rotating mid-drag misroutes nothing.
- [ ] A Hindi or Japanese IME on the PC types into a phone field.

### For Connor, not a task
- Submitting the accessibility declaration and video to Play, with the first Play release that carries the
  service. Needs his go-ahead.
