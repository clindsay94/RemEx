**RemEx 4.0: your phone, in a window on your PC**

This release is about one thing: your phone's screen on your PC. Share it to a floating, phone-shaped window and, if you turn it on, use your phone from there with the mouse and keyboard.

This release covers everything since 3.1.0. The complete list is in [`docs/CHANGELOG.md`](https://github.com/clindsay94/RemEx/blob/main/docs/CHANGELOG.md).

---

## The phone window

- **See your phone on your PC.** Open the phone window from the tray menu, the new card on the Remote desktop page, or Ctrl+Alt+P (you can change or turn off the shortcut on the card). It looks like a phone: a rounded body with a thin bezel and rounded screen corners. Drag the bezel to move it. It remembers its size and place for each phone, keeps the phone's shape as you resize it, and drops to a low-power "glance" rate when you are not looking at it. Closing it stops the sharing.
- **Control the phone from the PC.** Click to tap, hold to long-press, drag to swipe (the phone follows the mouse as you drag), scroll with the mouse wheel, pinch with Ctrl and the wheel, and type. Ctrl+V pastes the PC's clipboard text, and typing and emoji from the PC keyboard work. Escape is Back.
- **Mouse buttons you can change.** Right click is a long press where you click. Middle click is Home, the mouse's back button is Back and its forward button is Recent apps. Change any of them, or turn one off, from the **Mouse buttons** menu.
- **Buttons under the screen.** Recent apps, Home and Back sit in the strip under the screen, in the same order as a Samsung phone, plus a Notifications button. Ctrl+F opens the phone's app list, where the search bar is.
- **Show only the screen.** Hides the title, toolbar and navigation buttons. A small button outside the phone's top-right corner brings them back, and the window remembers which way you left it.
- **A switch to pause.** **Control the phone** pauses control without closing the window. When control isn't available, the window tells you why: it is off on the phone, the phone is sharing one app rather than the whole screen, or you paused it.

## Your phone stays in charge

- **Control is off by default.** Turn it on under Settings, Screen sharing, **Let your PC control this phone**. The first time, RemEx shows what it does and does not do and asks you to agree before Android's Accessibility settings open. Clearing RemEx's data shows it again.
- **It uses Android's accessibility permission, and only for this.** A small service, "RemEx PC control", taps, swipes, types and presses Back, Home, Recents, notifications and lock when your PC asks. It does not read your screen or what is in a text field, and it collects and sends nothing.
- **It only works while you share your whole screen and the phone is unlocked.** The notification says "Your PC is controlling this phone" while it does. If you share with control on and also chose "share one app", Android asks to share the whole screen instead.
- **Your phone asks before it shares anything.** RemEx names the PC that is asking, then Android shows its own "start sharing" screen. Nothing is captured until you agree on both. Start sharing from the phone with the new **Show on PC** Quick Settings tile or the card on Home, and stop it from the same places or from the notification.
- **Sharing stops by itself** when you lock the phone, lose the connection, or the phone gets too hot. On low battery it asks before it carries on.
- **Screen sharing settings** let you pick picture quality, whether to offer "share one app" instead of the whole screen, and whether to keep the screen on while sharing.

## Arrival and departure moments (Live link)

- **Welcome back.** When your PC connects again after 10 minutes or more away, Home's PC card on the phone glows once and the phone gives a small buzz. When your phone connects again, the PC shows a short "Welcome back" note and the Aurora background gives one soft swell. Both can be turned off, and both skip the effect when animations are turned down.
- **Offer to lock the PC when your phone leaves.** Off by default. A minute after your last phone disconnects, the PC can offer a **Lock PC** button. It only offers; it never locks on its own.

## See what the phone is looking at

- **A live peek at your PC.** Home's PC card and the Desktop tab show a small picture of your PC's screen, refreshed every couple of seconds while you are looking. Tap it to start streaming. A locked PC shows a lock instead. While a phone is peeking, the tray icon shows a small grey dot.
- **A banner and a glowing border while a phone streams your screen.** Each streamed screen shows "<phone> is viewing this screen" with a Stop button. On Windows the monitor also gets a glowing border, in two looks (Aura or the lighter Glow) that you pick under Personalize. Stop ends only that phone's screen stream. The phone stays paired.

## Pages moved

- **PC.** The sidebar is grouped by task: Home, Remote desktop, Files, Commands, Apps, Processes, then Sensors and Routines, then Settings, Logs & diagnostics and About. Ctrl+1 to Ctrl+8 follow it, and Ctrl+9 or Ctrl+, opens Settings. Personalize is for looks only; the tray pop-up settings moved to Settings.
- **Phone.** More lists Routines, Files, Sensors, PCs, Settings and Help & diagnostics. The Connection page is now **PCs**. Home's PC card has **Switch PC** and **Disconnect**. Stream settings (presets, quality, frame rate, scale, touch and scroll) are on the Desktop tab before you start. Send to PC from the share sheet lets you choose the PC and the folder.
- The PC's tray pop-up **Send** tile sends files straight to the connected phone.

## Smaller things

- A **Random** splash on both apps.
- First-visit tips for File Transfer, the phone's Files screen and the Desktop tab's touch controls.
- **Show in File Explorer** (Show in file manager on Linux), Ctrl+Shift+E, and **Show in folder** for finished downloads on the PC.
- **Open file location** and **Copy file path** in the PC's Task Manager.
- Clear buttons in search boxes, more keyboard shortcuts, and a **Copy details** button on About, for bug reports.
- The phone's FAQ searches as you type, Settings > Notifications warns when Android has turned RemEx's notifications off, and Personalization has **Reset appearance**.
- On the phone's Files screen, rows show when each item was last changed, and a finished download has an **Open** button. A search in Apps appears once you have more than eight apps.
- The phone app now comes in 40 more languages, machine-translated by Google Play and not reviewed. The PC app stays in its nine languages.
- About sixty small fixes and improvements across both apps. The changelog has them all.

## Security and privacy

- **No analytics and no crash reporting.** Firebase (Analytics and Crashlytics) is gone from the phone app, and the build fails if any of it comes back. Crash reports now come only from Play's Android vitals. The Play listing says "No data collected".
- **No new connection from the PC.** The phone opens the screen sharing connection, and has to prove its pairing key and show a one-time code from the PC before a single frame is accepted.
- **Every input is checked twice.** The PC sends nothing until the phone reports that control is on. The phone then checks again for each input: control is on, the service is running, the phone is unlocked, and the whole screen is shared.
- The Windows installer now includes FFmpeg (LGPL), which shows the phone's video.

---

## Install and upgrade

- Install the new PC app over the old one. Your settings, paired phones and layout stay as they are.
- You do not need to pair again. Nothing in this release changes pairing or certificates.
- Update the PC and the phone together. A phone from before this release is not listed in the phone window, because it can't share its screen this way.
- **Windows:** the installer includes FFmpeg, so there is nothing else to install.
- **Linux:** the phone window needs your distribution's `ffmpeg` package (for example `sudo apt install ffmpeg`). If it is missing, the window says so and tells you what to install.
- **If you install the APK yourself (not from Google Play):** Android may call PC control a "restricted setting". RemEx shows the steps: open App info, tap the three-dot menu, choose Allow restricted settings, then come back.
- The Google Play build is distributed separately through the Play Store.

## Known issues

- Control only works while you share your whole screen. With "share one app", the window shows the phone but control stays off.
- Control stops while the phone is locked.

---

## Downloads

| Platform | File | Size |
|---|---|---|
| **Windows** | `RemEx-v4.0.0-Setup.exe` | 97 MB |
| **Android** | `RemEx-V4.0.0-release.apk` (sideload) | 43 MB |
| **Linux (x64)** | `remex-agent-v4.0.0-linux-x64.tar.gz` | 71 MB |

Full detail is in [`docs/CHANGELOG.md`](https://github.com/clindsay94/RemEx/blob/main/docs/CHANGELOG.md).
