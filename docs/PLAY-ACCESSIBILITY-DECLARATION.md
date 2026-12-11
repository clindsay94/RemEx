# Play accessibility declaration: RemEx PC control

**Status: DRAFT.** Connor approves the wording before anything is submitted. Submitting the declaration in the
Play Console is Connor's step and needs his go-ahead (`docs/SPEC-PHONE-MIRROR.md` §8.1, Phase 2).

Policy: Google Play "Use of the AccessibilityService API" (Play Console Help answer 10964491, read 2026-12-09).
RemEx is not an accessibility tool, so the service sets `isAccessibilityTool="false"` and Play requires a
Console declaration, an in-app prominent disclosure with consent, and a review video.

## What the service is

| Item | Value |
|---|---|
| Class | `com.clindsay94.remex.service.RemexControlService` |
| Config | `remex.android/app/src/main/res/xml/remex_control_service.xml` |
| Asks for | `canPerformGestures="true"`, `accessibilityFlags="flagInputMethodEditor"` |
| Does not ask for | `canRetrieveWindowContent`, any `accessibilityEventTypes`, any `packageNames` |
| Pinned by | `ControlServiceConfigTest` (config, manifest and the source's banned reads) |
| Switch | "Let your PC control this phone", DataStore key `screen_pc_may_control`, off by default |
| Build switch | `-Premex.control=false` removes the service from the merged manifest (`ControlBuildSwitchTest`) |

The phone performs a PC input only when all of these hold, checked again for every input (`ControlGate`): the
switch is on (read fresh from DataStore), the service is connected, the screen is not locked, the share is of the
whole screen, the input belongs to the live share and its latest stream, and the phone has already told the PC
`control: true` for that share. The service never acts on its own: it only performs what the paired PC sends, and
nothing while the phone is locked. It cannot see what is under a tap, so it relies on those checks, not on knowing
what it touches.

What the service could reach and does not: with `flagInputMethodEditor` the input connection of a focused text
field could return that field's text. The service never asks for it. The one thing it does read is which Enter
action the focused field asks for (`EditorInfo.imeOptions`, for example Send or Search), so that Enter from the PC
does what the field expects; it never reads the field's text. `ControlServiceConfigTest.source_readsNoScreenOrFieldText`
scans the service's source and goes red on any screen or field read (for example `getSurroundingText`,
`getTextBeforeCursor`, `getExtractedText`, `getRootInActiveWindow`, `findFocus`, `getWindows`,
`AccessibilityNodeInfo`, `serviceInfo`), and
`config_doesNotRequestWindowContent` / `config_requestsNoEventTypes` go red if the config asks for window content or
events.

## Play Console declaration

**Purpose:** App functionality.

**Is the app an accessibility tool?** No.

**Describe how your app uses the AccessibilityService API (draft):**

> RemEx lets a person show their phone's screen on their own paired Windows or Linux PC and, if they turn on "Let
> your PC control this phone", use the PC's mouse and keyboard to work the phone. The accessibility service replays
> those inputs on the phone: taps, long presses, swipes, pinches, scrolls, Back, Home, Recents, Notifications, Lock,
> key presses and typed text. It acts only while the person is sharing their whole screen with that PC, only on
> input the person at the PC sends, one input at a time; it does not decide or start anything by itself, and it
> does nothing while the phone is locked. The service does not read the screen, text fields or other apps: it does
> not request window content or any accessibility events, and it never reads text through its input connection.
> The accessibility service collects nothing and sends nothing off the phone; the PC sees the phone's screen only
> through RemEx's separate screen sharing, which the person starts and stops. Control is off until the person
> turns it on in RemEx, after a full-screen disclosure they must accept each time they turn it on, and they can
> turn it off at any time in RemEx or in Android's Accessibility settings.

**Does the app collect or share personal or sensitive data using the accessibility capabilities?** No. This
matches the data safety form ("No data collected").

## In-app disclosure (exact text)

Shown full screen by `ControlDisclosureScreen` (`remex.android/.../ui/screens/ControlDisclosureScreen.kt`) every
time the person turns on the switch in Settings > Screen sharing, even if the service is already enabled (it may
have been enabled by hand, or the app's data cleared), and again from the "Turn it on" button. It is separate from
every other disclosure. Nothing changes until the person taps Agree; Back or No thanks leaves the switch off on
every path (from the "Turn it on" row, where the switch was on, it turns it off), the app works as before, and the
disclosure shows again next time.

> **Let your PC control this phone?**
>
> When you turn this on, RemEx uses an Android accessibility service to tap, swipe, type, press keys, and use
> Back, Home, Recents, notifications and lock on this phone. It only does what you send from your paired PC, and
> only while you are sharing your whole screen with that PC.
>
> The accessibility service does not read what is on your screen or in other apps. It collects nothing and sends
> nothing. Your PC sees your screen only through screen sharing, which you start and stop yourself.
>
> It stays off until you turn it on. You can turn it off at any time in RemEx under Settings, Screen sharing, or in
> Android's Accessibility settings.
>
> If you agree, Android's Accessibility settings open next. Tap RemEx PC control there and turn it on.
> *(shown only when the service is off, so agreeing really opens settings)*
>
> [Agree and continue] [No thanks]

Agreeing with the service already on turns control on and opens nothing. Agreeing with it off turns control on,
then opens `Settings.ACTION_ACCESSIBILITY_SETTINGS`; that is the app's only call to it
(`ControlWiringSourceTest.accessibilitySettings_openOnlyAfterTheDisclosureIsAccepted`). The decisions are
`ControlOptIn` (`ControlOptInTest`).

What Android's Accessibility settings show for the service:
- Label: "RemEx PC control"
- Summary: "Lets your paired PC tap, swipe and type while you share your screen."
- Description: "Lets your paired PC tap, swipe, type, press keys, and use Back, Home, Recents, notifications and lock
  on this phone while you share your whole screen with it in RemEx. The accessibility service does not read what is
  on your screen or in other apps. It collects nothing and sends nothing. Your PC sees your screen only through
  screen sharing, which you start and stop yourself. It only works while the "Let your PC control this phone" switch
  in RemEx is on. Turn that off in RemEx under Settings, Screen sharing."

While a share reports `control: true`, the ongoing notification reads "Your PC is controlling this phone". The
share's consent step also says "Your PC will also be able to tap, swipe and type on this phone."

## Review video script

Record on a phone with a Play-installed build (no "restricted settings" step), screen recording on, one take.

1. **Open the app.** Launch RemEx from the home screen. Show the home page with a paired PC.
2. **Find the switch.** Settings > Screen sharing. Show "Let your PC control this phone", off.
3. **Decline path.** Turn the switch on. The full disclosure appears; scroll it so every line is visible. Tap
   "No thanks". Show the switch is still off and the app still works (open another tab and come back).
4. **Accept path.** Turn the switch on again. The same disclosure appears again. Tap "Agree and continue".
   Android's Accessibility settings open. Tap "RemEx PC control", show its description, turn it on, accept
   Android's own confirmation. Go back to RemEx: the switch is on and no "Finish turning on control" row shows.
5. **Feature in use.** On the PC, open the phone window and start a whole-screen share; accept on the phone.
   Show the notification "Your PC is controlling this phone". From the PC: tap an app icon, swipe the home screen,
   press Back and Home, click into a text field and type a few words, press Enter.
6. **Turning it off.** Back in RemEx, turn the switch off. On the PC, show that clicks no longer do anything on
   the phone. Stop the share.

## Before submitting

- Phase 2's device check has confirmed gestures and typing work with window content off. If typing needed window
  content, stop: that changes this declaration and needs Connor's decision first.
- The wording above matches `values/strings.xml` on the release being submitted.
