# Play accessibility declaration: RemEx PC control

**Status: wording revised on 2026-12-16 after Play rejected the first submission; awaiting Connor's approval.**
The revision names the AccessibilityService API and the data it accesses (none) in the disclosure, and puts the
disclosure one tap from Home with no menu (RemEx-n4fut). Wording approved on 2026-12-13 is superseded. Submitting
the declaration in the Play Console is still Connor's step and needs his go-ahead (`docs/specs/SPEC-PHONE-MIRROR.md`
§8.1, Phase 2). The text below matches `remex.android/app/src/main/res/values/strings.xml` as of 2026-12-16.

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
| Consent | DataStore key `screen_pc_control_consented`, set only by "Agree and continue"; the switch cannot be stored on without it. Not backed up, so cleared data or a reinstall resets it |
| Home offer | DataStore key `screen_pc_control_home_offer_dismissed`, set by "No thanks" on the disclosure opened from Home; hides only the Home row. Not backed up or exported, like the consent |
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

**Describe how your app uses the AccessibilityService API (approved wording):**

> RemEx lets a person show their phone's screen on their own paired Windows or Linux PC and, if they turn on "Let
> your PC control this phone", use the PC's mouse and keyboard to work the phone. The accessibility service replays
> those inputs on the phone: taps, long presses, swipes and drags that follow the mouse live, pinches, scrolls, Back, Home, Recents, Notifications, Lock,
> opening the app list, key presses and typed text. It acts only while the person is sharing their whole screen with that PC, only on
> input the person at the PC sends, one input at a time; it does not decide or start anything by itself, and it
> does nothing while the phone is locked. The service does not read the screen, text fields or other apps: it does
> not request window content or any accessibility events, and it never reads text through its input connection.
> The accessibility service collects nothing and sends nothing off the phone; the PC sees the phone's screen only
> through RemEx's separate screen sharing, which the person starts and stops. Control is off until the person
> turns it on in RemEx, after a full-screen disclosure they must accept the first time they turn it on, and they
> can turn it off at any time in RemEx or in Android's Accessibility settings.

**Does the app collect or share personal or sensitive data using the accessibility capabilities?** No. This
matches the data safety form ("No data collected").

## In-app disclosure (exact text)

Shown full screen by `ControlDisclosureScreen` (`remex.android/.../ui/screens/ControlDisclosureScreen.kt`). It is
separate from every other disclosure. There are two entry points, both through one host,
`rememberControlOptInController` (`ui/components/ControlOptInHost.kt`):

- **Home, no menu.** On a fresh install Home shows a "Let your PC control this phone" row directly under the PC (or
  Connect) card, with or without a PC connected. One tap opens the disclosure. The row stays until the person agrees
  or taps No thanks there; after either it never returns. Builds made with `-Premex.control=false` never show it.
- **Settings > Screen sharing.** The first time the person turns on the switch, even if the service is already
  enabled (it may have been enabled by hand), and from the "Turn it on" button while no consent is recorded.

Nothing changes until the person taps Agree. Back or No thanks leaves the switch off on every path (from the "Turn
it on" row, where the switch was on, it turns it off), records no consent, the app works as before, and the
disclosure shows again next time from Settings.

Tapping "Agree and continue" records `screen_pc_control_consented` before the switch is written, and later
turn-ons skip the disclosure (Connor's decision, RemEx-lycq5.17). With consent recorded and the service off,
turning the switch on goes straight to Android's Accessibility settings, with the "Finish turning on control" row
as guidance. If the service is enabled in Android but Android hasn't started it yet, the row reads "Android is
still starting RemEx PC control" instead. Clearing the app's data, or reinstalling (the settings store is excluded
from backup), shows the disclosure again and brings back the Home row.

> **Let your PC control this phone?**
>
> RemEx uses the AccessibilityService API, through an Android accessibility service called RemEx PC control, to
> tap, swipe, type and use system buttons like Back and Home on this phone. It only acts on what you send from your
> paired PC, while you share your whole screen.
>
> Personal or sensitive data accessed, collected or shared: none. The accessibility service does not read your screen or other apps, and
> does not collect or share any data. Your PC sees your screen only through screen sharing, which you start and
> stop yourself.
>
> It stays off unless you agree below. Turn it off any time in RemEx or in Android's Accessibility settings.
>
> Android's Accessibility settings open next. Turn on RemEx PC control there.
> *(shown only when the service is off, so agreeing really opens settings)*
>
> [Agree and continue] [No thanks]

"Does not read your screen" stays true: the service never requests window content. Its one read is the focused
field's Enter action (above), which is not screen content.

Agreeing with the service already on turns control on and opens nothing. Agreeing with it off turns control on,
then opens `Settings.ACTION_ACCESSIBILITY_SETTINGS`. `ControlOptInHost.kt` is the only file that records consent
or opens that screen, and `ControlWiringSourceTest` pins both, including that consent is written before the
switch. The decisions are `ControlOptIn` (`ControlOptInTest`); the Settings row's state is
`ControlServiceStatusResolver` (`ControlServiceStatusResolverTest`); the Home row's visibility is
`HomeControlOfferLogic` (`HomeControlOfferLogicTest`).

What Android's Accessibility settings show for the service:
- Label: "RemEx PC control"
- Summary: "Lets your paired PC tap, swipe and type while you share your screen."
- Description: "Lets your paired PC tap, swipe, type, press keys, and use Back, Home, Recents, the app list,
  notifications and lock on this phone while you share your whole screen with it in RemEx. The accessibility service
  does not read your screen or other apps, and does not collect or share any data. Your PC sees your screen only
  through screen sharing, which you start and stop yourself. It only works while the "Let your PC control this
  phone" switch in RemEx is on. Turn that off in RemEx under Settings, Screen sharing."

While a share reports `control: true`, the ongoing notification reads "Your PC is controlling this phone". The
share's consent step also says "Your PC will also be able to tap, swipe and type on this phone."

## Review video script

Record on a phone with a fresh Play-installed build (no "restricted settings" step), screen recording on, one
take. Install it fresh (or clear the app's data), so no consent is recorded and the Home row shows. Add on-screen
captions naming each step as it happens.

1. **Open the app.** Launch RemEx from the home screen. Home shows "Let your PC control this phone" under the
   Connect card, with no menu opened and no PC needed. Caption: "Disclosure entry point on Home".
2. **Decline path.** Tap the row. The full disclosure appears; scroll it slowly so every line is visible,
   including "AccessibilityService API" and "Personal or sensitive data accessed, collected or shared: none". Tap "No thanks". Show the row
   is gone and the app still works (open another tab and come back to Home). Caption: "Declined: nothing turned on".
3. **Second entry point.** Open Settings > Screen sharing. Show "Let your PC control this phone", off. Turn the
   switch on: the same disclosure appears again. Caption: "Same disclosure from Settings".
4. **Accept path.** Tap "Agree and continue". Android's Accessibility settings open. Tap "RemEx PC control", show
   its description, turn it on, accept Android's own confirmation. Go back to RemEx: the switch is on and no
   "Finish turning on control" row shows. Caption: "Agreed, then enabled in Android".
5. **Feature in use.** On the PC, open the phone window and start a whole-screen share; accept on the phone.
   Show the notification "Your PC is controlling this phone". From the PC: tap an app icon, swipe the home screen,
   press Back and Home, open the app list, click into a text field and type a few words, press Enter. Caption:
   "PC mouse and keyboard controlling the phone".
6. **Turning it off.** Back in RemEx, turn the switch off. On the PC, show that clicks no longer do anything on
   the phone. Stop the share. Caption: "Switched off: PC input ignored". (Turning it back on now skips the
   disclosure, because it was agreed in step 4.)

## Before submitting

- Phase 2's device check has confirmed gestures and typing work with window content off. If typing needed window
  content, stop: that changes this declaration and needs Connor's decision first.
- The wording above matches `values/strings.xml` on the release being submitted, and the `values-*` machine
  translations of the disclosure and description strings have been re-imported from Play since that wording
  changed. The 2026-12-16 revision renamed those keys, so every machine locale carries English for them until the
  next Play import.
