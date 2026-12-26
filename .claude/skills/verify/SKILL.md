---
name: verify
description: Check a RemEx change by really running it, the way a person would use it - starts the real PC app on a virtual screen, pairs a stand-in phone, drives the part that changed, tries something that must fail, and shows the output or a screenshot. Works in a cloud session on Linux from a fresh clone, with test data only. Use after changing remex.agent, remex.desktop or remex.core, before saying the change works.
---

# Verify a change by using RemEx

Passing tests say the code does what the tests expect. This says the app does what a person expects. Do both:
`scripts/verify.ps1` stays the gate for committing.

It runs the real `Remex.Agent` program on a virtual screen, with a throwaway home folder, and a stand-in phone
that pairs over the network with a PIN. On Connor's Windows PC use the `ui-verify` skill for looks instead.
Don't run this one there: the installed RemEx already owns port 5005.

Needs Ubuntu 24.04 or newer, root or passwordless sudo, and network access to the Ubuntu archive and
`api.nuget.org`. Run everything from the repo root.

## 1. Install (once per session, about 2 minutes)

```bash
bash .claude/skills/verify/pc.sh install
```

It ends with `built: the app and the phone stand-in`. One build warning about `libremex_linux_bridge.so` is
normal and goes to the build log: that library is only for Wayland screen capture.

## 2. Start it with test data

```bash
bash .claude/skills/verify/pc.sh start
bash .claude/skills/verify/pc.sh pair
```

- `start` rebuilds first, so it always runs your change. It ends with `running: port 5005`.
- The first start creates the test data in `/tmp/remex-verify/home`: `Downloads/notes.txt`,
  `Downloads/big.bin` (3 MB) and `Downloads/Holiday/sunset.jpg`. Put anything else the change needs in there.
- `pair` presses "Pair a phone" on the PC, reads the PIN off the window and types it on the stand-in phone. It
  ends with `PAIRED with ...`. The PC has to be on Home or Settings, where that button is.
- To open a page directly: `start --view Settings`. Names: `Home`, `RemoteDesktop`, `Files`, `Commands`,
  `Launcher`, `Processes`, `Sensors`, `Routines`, `Settings`, `Logs`, `About`, `Personalize`.

Shut down, restart, sleep, lock and sign-out are replaced by fakes that only write to
`/tmp/remex-verify/power.log`, so those commands are safe to send.

## 3. Go through the part that changed

Read the diff and pick every row it touches. `pc.sh` below is `bash .claude/skills/verify/pc.sh`.

| Changed | Do this | Then try something that must fail |
|---|---|---|
| A page, dialog, style or text | `pc.sh ui press "<button>"` to get there and use it, `pc.sh shot /tmp/after.png`, open the picture | `pc.sh ui press` on a button that should be disabled, or give it the state it should refuse |
| Pairing, certificates, trust | `pc.sh reset`, `start`, `pair` | `pc.sh pair 000000` prints `PAIRING FAILED`, and any `phone` command with `--unpaired` is refused |
| Browsing or managing files | `pc.sh phone send '<json>'`, see below | `"relativePath":"../.."`, or a change in the read-only `downloads` |
| Sending and receiving files | `pc.sh phone download downloads big.bin /tmp/big.bin`, `pc.sh phone upload <file> transfers <name>`, compare with `cmp` | `pc.sh phone download downloads ../../.local/share/Remex/cert.pfx /tmp/x`, or upload to `downloads` |
| Power and other commands | `pc.sh phone command LOCK`, `pc.sh phone command SHUTDOWN DelaySeconds=60`, then `cat /tmp/remex-verify/power.log` | `pc.sh phone command NONSENSE` |
| Remote desktop | `pc.sh phone desktop /tmp/frame.jpg`, open the picture | the same with `--unpaired` |
| Saved settings or data | make the change, `pc.sh stop`, `pc.sh start --no-build`, look again | damage or delete the saved file in `/tmp/remex-verify/home/.local/share/Remex` first |
| `remex.core` | whatever uses it. The stand-in runs the phone's own network code from there | the matching row above |

Button names come from `pc.sh ui tree`, and are pressed through the accessibility tree. Never use `xdotool` to
type or click. Home has a button for every page. From another page, press `Back to Home` if it's there, or go
straight there with `pc.sh start --no-build --view Files`. The pairing survives that.

Any message from `docs/API_CONTRACTS.md` can be sent. The reply is printed, and a refusal exits with 1:

```bash
bash .claude/skills/verify/pc.sh phone send '{"type":"file_browse_request","protocolVersion":2,"fileBrowseRequest":{"requestId":"b1","rootId":"downloads"}}'
bash .claude/skills/verify/pc.sh phone send '{"type":"file_manage_request","protocolVersion":2,"fileManageRequest":{"requestId":"m1","rootId":"transfers","relativePath":"","operation":"mkdir","newName":"Made"}}'
```

If the reply type isn't the request name with `_response`, pass it as a second argument. The folder ids are
`transfers` (the only writable one), `downloads`, `desktop`, `documents` and `pictures`.

Finish with `pc.sh log`, which prints the app's warnings and errors. Expect `No existing certificate found` and
`no reconnect secret on file` after a first start and a pairing, and `portal` or `PipeWire` lines after
`phone desktop`, which then uses X11. Any other line should be a refusal you caused.

## 4. Show it

Your answer has to contain, for each part that changed:

1. The command you ran and what it printed, or the screenshot. Open every picture yourself first and say what it
   shows. In a cloud session, send it with `SendUserFile`.
2. The same for the thing that should fail: what you tried, and the refusal.
3. For a bug fix, the bug itself before the fix. Get it with `git stash`, `start`, repeat, `git stash pop`.
4. What you could not check, from the list below.

If a step fails, say so with its output. Don't swap it for a unit test.

## What this can't show

- **The Android app's screens.** The stand-in replaces the app, so a change under `remex.android` is not verified by
  this. Check the PC half here and say that the phone half was not run.
- **Windows-only parts**: elevation, sign-in task, installer, `SendInput`, H.264 hardware encoding.
- **Wayland/PipeWire capture.** The virtual screen is X11.
- **The app's own transfer code.** `download` and `upload` test the PC side. The phone side is Kotlin.
- **The buttons on the Commands page.** RemEx hides them on a machine without a login service (logind), like a
  container. Send the commands with `phone command` instead.
- **Real sensors.** A cloud machine has few or none.

## When something is off

- `pc.sh stop` stops everything it started. `pc.sh reset` also wipes the test data and the pairing.
- Build failed: the errors are printed, the rest is in `/tmp/remex-verify/build.log`.
- The app didn't start: `/tmp/remex-verify/app.log`.
- `ui press` says `NOT FOUND`: run `ui tree`. Names must match exactly and the control must be on screen.
- After `start` or a screen change, wait two seconds before `shot`. Until then you get the animation, or a page
  that says RemEx isn't running.
- After pairing, Settings lists the phone under a long id until the page is opened again.
