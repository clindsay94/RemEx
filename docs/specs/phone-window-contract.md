# Phone window: cross-unit contract

What the Android app, `remex.core`, the PC host (`remex.agent`) and the PC window (`remex.desktop`) must agree on
to show and control a paired phone's screen. Change both sides together.

`docs/API_CONTRACTS.md` §13 has the message list, `/ws/phone-screen` admission, limits and both gates. This file
holds the frame envelope, input units, end reasons and the PC's input mappings.

## Sessions and messages

- Every text message on either socket is a `RemexMessage`. The payload slot is the lower camel case of the type
  (`phone_screen_request` carries `phoneScreenRequest`).
- `sessionId` is the `requestId` the PC minted.
- The uplink uses the same `reconnect_challenge` exchange as `/ws/files`. It does not reconnect: a closed uplink
  ends the session.
- A request that answers a phone's offer carries `inReplyTo`. The phone checks it against its own recent offer and
  goes straight to Android's capture dialog.
- The phone allows 85 s from receiving a request for consent, then answers `expired`. If no request follows its
  offer within 10 s, it says the PC didn't answer.
- One stream per PC. An offer that arrives during a session is dropped.
- Frames arrive upright, so aspect is `width:height` and `rotation` is informational. A meta with a new
  `streamSerial` restarts the PC decoder at the new size.
- `capturedScope` is `app` whenever the app picker was offered (Android does not report the choice), else `screen`.
  The picker is not offered when the phone is going to allow control.

## Frame envelope

One binary message per H.264 access unit (Annex B): a 28-byte header, then the access unit. All integers are
little-endian. Code: `PhoneFrameEnvelope` (PC) and `PhoneFrameEnvelopeWriter.kt` (phone).

| Bytes | Field | Value |
| :--- | :--- | :--- |
| 0 to 3 | magic | ASCII `RPXF` |
| 4 | version | `1` |
| 5 | codec | `1` = H.264 |
| 6 | flags | bit 0 = keyframe |
| 7 | reserved | `0` |
| 8 to 15 | `streamSerial` | `int64` |
| 16 to 23 | `sequence` | `int64`, counts encoded access units, so a phone-side drop shows as a gap |
| 24 to 27 | `payloadLength` | `int32`, at most 4 MiB |

## Input (`phone_screen_input`, PC to phone, text on the uplink)

A field the kind does not use refuses the input.

| Field | Unit |
| :--- | :--- |
| `sessionId`, `seq`, `streamSerial` | Stamped by the host. `seq` is an `int64` from 1, +1 per message sent, per session; the phone drops `seq` at or below the last. `streamSerial` is that of the latest meta the PC received; the phone drops a mismatch |
| `x`, `y`, `x2`, `y2` | `float`, 0 to 1 of the meta width and height, origin top-left. Non-finite refuses; finite out-of-range is clamped by the PC and refused by the phone |
| `durationMs` | `int`, milliseconds |
| `dy` | `float`, wheel detents, positive = wheel up |
| `scale` | `float`, end span divided by start span |
| `meta` | Bitmask, 1 Shift, 2 Ctrl, 4 Alt (0 to 7). `key` only |

| `kind` | Fields | Bounds and phone behaviour |
| :--- | :--- | :--- |
| `touch` | `phase` (`down`, `move`, `up`, `cancel`), `x`, `y` | A held finger followed live. Lifted if no `touch` arrives for 1500 ms |
| `tap` | `x`, `y` | One 50 ms stroke |
| `longPress` | `x`, `y`, optional `durationMs` | 300 to 3000; omitted means 600 |
| `swipe` | `x`, `y`, `x2`, `y2`, `durationMs` | 30 to 3000, required |
| `scroll` | `x`, `y`, `dy` | -10 to 10, not 0. 0.12 of the screen height per detent, at most 0.8, finger moving down for positive `dy` |
| `pinch` | `x`, `y`, `scale`, optional `durationMs` | `scale` 0.25 to 4, at least 0.01 from 1; `x`, `y` is the centre; 50 to 1000, omitted means 200 |
| `global` | `keyName` | `back`, `home`, `recents`, `notifications`, `lock`, `allApps` |
| `key` | `keyName`, `meta` | `Enter`, `Backspace`, `Delete`, `ArrowLeft`, `ArrowRight`, `ArrowUp`, `ArrowDown`, `Tab`, `Escape`. Enter uses the field's editor action when it declares one |
| `text` | `text` | 1 to 4096 UTF-16 units and at most 15 KiB as escaped JSON; CRLF becomes LF; lone surrogates and control characters other than LF and Tab are refused |

`key` and `text` need `typing` as well as `control`, and wait up to 1.5 s on the phone for a focused input field.
The phone accepts uplink text messages up to 16 KiB.

**Capabilities.** `{ control, typing }` in the response, and optionally in each meta: absent means unchanged, and
the latest report wins. `control` is true only when the build switch, `screen_pc_may_control` and the connected
accessibility service all allow it and the capture is the whole screen. `typing` follows `control`.

## PC service (`IPhoneScreenService`)

- Phases: `Idle`, `Requesting` (until the request is sent), `WaitingForPhone` (until the first valid meta), `Live`,
  `Ended`.
- `StopAsync(reason)` always ends in `Ended` with that `EndReason`.
- `SendInput` is synchronous, never blocks, never throws.
- `ControlBlockedReason` is `not_requested`, `off` or `app_scope`.
- `StateChanged`, `FrameReady` and `OfferReceived` fire on background threads.

## End reasons

`EndReason` is a machine code, never display text. From the phone: `declined`, `busy`, `unsupported`, `locked`,
`battery`, `thermal`, `expired` (response), and `user`, `pc`, `system`, `locked`, `thermal`, `battery`,
`disconnected`, `uplink`, `expired`, `error` (state). A phone reason is passed through if it matches
`[a-z_]{1,32}`, else it is `unknown`. PC codes: `timeout`, `disconnected`, `not_connected`, `unsupported`,
`decoder_missing`, `decoder_failed`, `protocol`, `replaced`, or what the window passed to `StopAsync` (`closed`,
`idle`).

Text shown by the PC (`PhoneEndReasonText`):

| Code | PC text |
| :--- | :--- |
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
| `pc`, `closed`, `replaced` | None; the window returns to Ready. |
| `decoder_missing` | The FFmpeg-missing text for this OS. |
| anything else | The phone stopped sharing its screen. |

## Key mappings (`PhoneKeyMapper`)

A shortcut is Ctrl without Alt, so AltGr letters stay text.

| PC key | Sends | Repeats while held |
| :--- | :--- | :--- |
| Escape | `global` `back` | No |
| Enter, Tab | `key` of the same name, with `meta` | No |
| Backspace, Delete | `key` of the same name, with `meta` | Yes |
| Arrow keys | `key` `ArrowLeft` / `ArrowRight` / `ArrowUp` / `ArrowDown`, with `meta` | Yes |
| Ctrl+V | The PC clipboard as `text` pieces, up to 32,768 characters | No |
| Ctrl+F | `global` `allApps` | No |
| Ctrl+C, Ctrl+K | Nothing (swallowed) | |
| F6 | Nothing; moves focus off the picture | |
| Typed characters | `text`, control characters removed | Yes |

## Pointer mappings (`PhonePointerMapper`)

- **Left button:** live `touch`. `down` on press, `move` at most every 33 ms and every 400 ms while still, `up` on
  release, `cancel` when the press is lost.
- **Other buttons,** on release, each configurable (`PhoneMouseButtons`: long press, back, home, recents,
  notifications, search, nothing). Defaults: right = `longPress`, middle = `home`, X1 = `back`, X2 = `recents`.
  Search sends `allApps`.
- **Wheel:** `scroll`, coalesced over 50 ms.
- **Ctrl+wheel:** `pinch`, `scale` 1.25 per notch up and its inverse per notch down.
- A press in the letterbox bars sends nothing. A press within 200 ms of the window being activated is swallowed.
