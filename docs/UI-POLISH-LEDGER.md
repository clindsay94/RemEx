# PC UI polish ledger

Step 1 of [the PC UI polish pass](specs/2026-12-18-desktop-ui-polish.md) (RemEx-a17sh.1). Every row below
was seen in a capture or, where marked, in the UI Automation tree that sits beside it. Steps 2 to 5 work
from this list; step 6 re-captures against it.

- **Captured:** 2026-12-20, Debug host of commit `44f52029` (branch `feat/desktop-ui-polish`), window
  1200 x 800.
- **Captures:** `Z:\Projects\RemEx\assets\ui-polish\baseline\` (not tracked by git). Each view is
  `<Cell>-<View>.png` plus the same-named UI Automation tree `.txt`. `index-sweep.md` and
  `index-extra-views.md` are the two sweep indexes.
- **How:** `scripts/ui-palette-sweep.ps1 -Cells Default,Chalk-Light-C0,Chroma-Dark-C1 -SettleMs 8000`
  for the ten default views, then the same with `-Views RemoteDesktop,Routines,Personalize`. 13 views x 3
  cells = 39 captures, plus one dialog (below). The default 2500 ms settle was too short for Processes
  (its window was not yet reachable by UI Automation at 14.5 s after launch); 8000 ms worked for all.
- **What the Default cell is.** The sweep writes only the palette fields of `dashboard_layout.json`; fonts,
  background and card surfaces come from the live profile. So "Default" is the shipped palette on
  Connor's own surfaces and typography, not a fresh install. Rows that depend on that say so.
- **Only the first screen of each view is seen.** Scrolling is not one of the allowed levers, so content
  below the fold was judged from the UI tree's rectangles only.

## Findings

Owner: **2** visible defect fix, **3** monospace / keycap / corner-radius / field-shape consistency,
**4** spacing scale, **5** loading / empty / error states.

| ID | View | Cell | Capture | What is wrong | Owner | Status |
|---|---|---|---|---|---|---|
| L-001 | Home | all | Default-Home.png | **Spec Home item 1, confirmed.** "Search screens and actions…" is ellipsised and runs straight into the `Ctrl + K` keycap. The launcher `Grid` (`HomeView.axaml:182`, `ColumnDefinitions="Auto,*,Auto"`) has no gap before the keycap column. | 2 | fixed (s2a-live/Default-Home.png; the step-3 keycap style added the 12px gap, and the … is in the string itself) |
| L-002 | Home | all | Default-Home.png, Chalk-Light-C0-Home.png | **Spec Home item 2, confirmed on Default.** System status draws only a left rule with rounded corners: `BorderThickness="1,0,0,0"` + `CornerRadius="4,20,4,20"` (`HomeView.axaml:216`). On Default the fill is near-invisible, so it reads as a stray vertical line; on Chalk/Chroma a fill shows with one left edge. The same pattern is on the pinned-sensor card (`:394`), the empty-sensors card (`:433`) and both recent-activity cards (`:530`, `:554`). It is in source, so it is not an artefact of the live profile's surfaces. | 2 | fixed (s2a-live/Default-Home.png, s2a-live/Chalk-Light-C0-Home.png) |
| L-003 | Home | all | (source; no pinned sensors on this profile) | **Spec Home item 3, confirmed from source.** Pinned-sensor `ListBoxItem`s get the UIA name `Remex.Desktop.ViewModels.SensorViewModel`: the `DataTemplate` at `HomeView.axaml:392` sets no `AutomationProperties.Name`. Not in the capture because the profile shows "No pinned sensors yet". | 2 | fixed (HomeLayoutRenderTests.PinnedSensorItems_AreNamedForTheSensor; this profile pins no sensors, so no capture shows it) |
| L-004 | Home | all | Default-Home.txt | **Spec Home item 4, confirmed** (from the UIA rects; it is below the fold). System status spans 744–1816, Active sensors 871–1317, Shortcuts 1349–1689, Recent activity is centred at 1124–1437, the footer cards span 796–1764 and the phone card is a centred 270 px. Five widths, three alignments. | 2 | fixed (s2a-live/Default-Home.png; the column itself is below the fold, so HomeLayoutRenderTests.EverySectionBelowTheHero_SharesOneColumn holds the 976px) |
| L-005 | Home | all | Default-Home.png | **Spec Home item 5, confirmed.** A stray "—" sits under "Waiting for a phone" in the phone card. It is `Connection.LatencyText` (`HomeView.axaml:648`), shown because the in-process host link counts as connected while no phone is. | 2 | fixed (s2a-live/Default-Home.png) |
| L-006 | Home | all | Default-Home.png, Chroma-Dark-C1-Home.png | The scrolling content stops at a hard horizontal cut ~134 px above the window bottom (UIA viewport ends at y=982). The System status card is sliced mid-card, and the phone card floats in an unbacked strip below it with no separator or fade. | 2 | fixed (s2a-live/Default-Home.png, s2a-live/Chroma-Dark-C1-Home.png; docked footer band with a top edge) |
| L-007 | Sensors | all | Default-Sensors.png | Toolbar overflows at 1200 px: "Copy snapshot image" is cut off at the right edge (UIA 1841–1891 against a window edge of 1880). `CanvasView.axaml` toolbar. | 2 | fixed (s2b/Default-Sensors.png) |
| L-008 | Sensors | all | Default-Sensors.png | The page header is a bordered box round the title only; the subtitle "Live readings from this PC" hangs on and below the box's bottom edge. No other view boxes its title. `CanvasView.axaml` header. | 2 | fixed (s2b/Default-Sensors.png) |
| L-009 | Sensors | Chalk-Light-C0, Chroma-Dark-C1 | Chalk-Light-C0-Sensors.png, Chroma-Dark-C1-Sensors.png | Sensor-family title colours have low contrast: cyan "Total CPU Usage", "Max CPU/Thread Usage" and "GPU Clock (measured)", and green "RAM Used" and "CPU Die (average)" on the light Chalk cards; green on dark green on Chroma. The grey "GPU Temp" title is faint on all three cells. `Styles/SensorCardFamilies.axaml`. | 2 | fixed (s2b/Chalk-Light-C0-Sensors.png, s2b/Chroma-Dark-C1-Sensors.png) |
| L-010 | Sensors | Chalk-Light-C0 | Chalk-Light-C0-Sensors.png | Value chips with low contrast: "43 °C" grey on a dark-grey chip (GPU Temp), "49 °C" teal on a cyan chip (CPU IOD Hotspot). | 2 | fixed (s2b/Chalk-Light-C0-Sensors.png) |
| L-011 | Sensors | all | Default-Sensors.png | The Latency card shows a bare "—" over an empty dark rectangle where the chart goes, with no "waiting for a phone" text. | 5 | fixed (s5/default/Default-Sensors.png, s5/chalk/Chalk-Light-C0-Sensors.png; ViewStatesRenderTests.Sensors_TheLatencyCard_SaysItIsWaitingForAPhone_NotADash) |
| L-012 | Sensors | all | Default-Sensors.png | Chart legends truncate series names ("Enhanced · Core5 …", "Average Effective…"): the legend box is narrower than its labels. | 2 | fixed (s2b/Default-Sensors.png) |
| L-013 | Launcher | all | Default-Launcher.png, Chalk-Light-C0-Launcher.png | The tile grid's tinted panel (x 32–1088) is narrower than the search box above it (32–1168). Six fixed-width tiles leave an 80 px unfilled band on the right, so the grid and the search box don't line up. `AppLauncherView.axaml`. | 2 | fixed (s2b/Default-Launcher.png) |
| L-014 | Launcher | all | Default-Launcher.png | Each tile's action row (‹ › ✎ ✕) is barely visible on all three cells. | 2 | fixed (s2b/Default-Launcher.png) |
| L-015 | Processes | all | Default-Processes.txt | Sort chips "Name ↑", "CPU %" and "RAM" are UIA-named `Avalonia.Controls.StackPanel`. They need `AutomationProperties.Name`. `TaskManagerView.axaml`. | 2 | fixed (s2b/Default-Processes.txt) |
| L-016 | Processes | all | Default-Processes.txt | Process list items are UIA-named by the record's `ToString()`: `ProcessInfo { Id = 27964, Name = adb, CpuUsage = … }`. `TaskManagerView.axaml` list. | 2 | fixed (s2b/Default-Processes.txt) |
| L-017 | Files | all | Default-Files.txt | File list items are UIA-named `FileEntry { … }` (record `ToString()`), and one tree item has an empty name. `FileTransferView.axaml`. | 2 | fixed (s2b/Default-Files.txt) |
| L-018 | Files | all | Default-Files.png | The expanded tree node ("This PC") shows a corner glyph "┘" where the chevron should be; collapsed nodes show ">". It comes from the applied theme's `TreeViewItem` expander toggle (`FileTransferView.axaml:28` only binds `IsExpanded`). | 2 | fixed (s2b/Default-Files.png) |
| L-019 | Files | all | Default-Files.png | The "Search this folder" placeholder is clipped to "Search this folde": `TextBox Width="180"` (`FileTransferView.axaml:143`). | 2 | fixed (s2b/Default-Files.png) |
| L-020 | Files | all | Default-Files.png | In the toolbar, the search box's top (y 134) doesn't line up with the button row (y 126), and the buttons are taller than the box. | 2 | fixed (s2b/Default-Files.png) |
| L-021 | Logs | all | Default-Logs.png | In a wrapped (multi-line) entry the level icon is centred vertically while the timestamp and level sit at the top. The `MaterialIcon` at `DiagnosticLogsView.axaml:96` has no `VerticalAlignment="Top"`. | 2 | fixed (s2c/Default-Logs.png; icon top-aligned to the first line) |
| L-022 | Logs | all | Default-Logs.png, Chalk-Light-C0-Logs.png | The log list's background is square and shows past the list border's rounded bottom corners. | 2 | fixed (s2c/Default-Logs.png, s2c/Chalk-Light-C0-Logs.png; the nested list surfaces drop their glow, which the tab clipped square) |
| L-023 | Logs, RemoteDesktop, Personalize, About | all | Chalk-Light-C0-Logs.png, Chalk-Light-C0-RemoteDesktop.png, Chalk-Light-C0-Personalize.png, Chalk-Light-C0-About.png | **Material accents ignore the palette.** The Logs selected-tab underline, the RemoteDesktop Quality slider and the Personalize Hue slider stay magenta on the teal (Chalk) and green (Chroma) palettes. The About hero `ColorZone Mode="PrimaryMid"` (`AboutView.axaml:28`) is the same magenta on all three cells. `ThemeService.PushSeedIntoMaterialTheme` (`ThemeService.cs:258`) is meant to push the seed into `MaterialTheme`, and these controls don't follow it. | 2 | fixed (s2a-live/Chalk-Light-C0-About.png, -Logs.png, -RemoteDesktop.png, -Personalize.png and the same four on Chroma-Dark-C1: the PrimaryMid zone, tab underline and sliders follow the palette; MaterialTheme had re-applied its own enum swatches over the pushed seed on every light/dark flip) |
| L-024 | Settings | all | Default-Settings.png | The connection card reads "No phone connected" with "Connected" directly beneath it (`Connection.StatusText`, `SettingsView.axaml:99`, which reports the internal host link). | 2 | fixed (s2c/Default-Settings.png; the host-link line hides only while it says a bare "Connected") |
| L-025 | Settings | all | Default-Settings.png | The paired-device status dot is centred vertically on the card instead of sitting on the device-name line. | 2 | fixed (s2c/Default-Settings.png) |
| L-026 | About | all | Default-About.png | The "Lock your PC when your phone leaves" description stops mid-sentence ("…never locks the PC by") with no ellipsis; its siblings show "…". `AboutView.axaml:195` (`MaxLines="2"` + `CharacterEllipsis`; the ellipsis is lost when the cut lands on a line break). | 2 | fixed (s2c/Default-About.png; descriptions show in full, no clamp) |
| L-027 | About | all | Default-About.png | The brand mark is clipped into a 100 px circle (`AboutView.axaml:31`, `CornerRadius="50" ClipToBounds`), which shows the square logo's dark frame bands at the top and bottom. | 2 | fixed (s2c/Default-About.png, s2c/Chalk-Light-C0-About.png; rounded with CornerRadiusLarge, as on Home) |
| L-028 | PhoneWindow | all | Default-PhoneWindow.png, Chalk-Light-C0-PhoneWindow.png, Chroma-Dark-C1-PhoneWindow.png | The chrome round the phone body has no backing. The "Phone window" title, the pin and pointer icons, the "Sharp" quality combo and the nav bar (|||, ○, <) sit straight on whatever is behind the window; the Home page's text runs through them in every capture. Window `Background="Transparent"` (`PhoneWindow.axaml:23`); the body uses the translucent `CardBackgroundBrush` (`:60`). | 2 | wont-fix here: the phone window is out of scope for this pass (in flight on feat/phone-window-ui*); tracked as RemEx-w0z45 |
| L-029 | RemoteDesktop | all | Default-RemoteDesktop.png | The top toolbar overflows: the Scale combo is cut off at the right edge (UIA 1846–1948 against 1880), and a horizontal scrollbar shows under the Display combo. `RemoteView.axaml` toolbar. Judged on the disconnected state only; there was no phone. | 2 | fixed (s2c/Default-RemoteDesktop.png; the settings wrap onto a second line, no scrollbar) |
| L-030 | Personalize | all | Default-Personalize.png | The side sheet's header sits under the window's caption buttons: its own close "×" is directly below the window's close button. | 2 | fixed (s2c/Default-Personalize.png; the header starts below the caption buttons) |
| L-031 | Dialog: Add a program | Default | Default-Dialog-AddProgram.png | The heading "Add a new program" is drawn under the title bar's "Add a program" caption and its caption buttons: `ExtendClientAreaToDecorationsHint="True"` with no top inset (`AddProgramWindow.axaml:10`). | 2 | fixed (s2b/Live-Dialog-AddProgram.png) |
| L-032 | Dialog: Add a program | Default | Default-Dialog-AddProgram.png | "Browse..." is an unstyled text button indented 40 px, while the fields sit at 24 px. | 2 | fixed (s2b/Live-Dialog-AddProgram.png) |
| L-033 | all views | all | every `.txt` | ScrollBar line buttons (`PART_LineUpButton` / `PART_LineDownButton`) are UIA-named `Avalonia.Controls.Shapes.Path`, in all 39 trees. The applied `ScrollBar` template's `Path` content becomes the name. | 2 | fixed (ScrollBarLineButtonNameRenderTests; line buttons are named Scroll up/down/left/right in all nine locales) |
| L-034 | Settings, Logs, RemoteDesktop | Chroma-Dark-C1 | Chroma-Dark-C1-Settings.png, Chroma-Dark-C1-Logs.png, Chroma-Dark-C1-RemoteDesktop.png | Destructive and error accents lose their hue: the Unpair outline and the Clear logs fill go grey, "Not streaming" goes white, and the status dots go pale. M3's high-contrast dark error tones are very light by design, so step 2 decides between a fix and wont-fix. | 2 | wont-fix: contrast 1.0 dark error tones are very light by Material 3 design, and the palette generator is shared with the phone (McuVectorTests, ThemeParityTest pin it) |
| L-035 | About | all | Default-About.png | "Build 44f5202+8bd1": the monospace hash is smaller than the "Build" label and sits above its baseline. | 3 | fixed (s2c/Default-About.png; label and hash are one text block at the caption size) |
| L-036 | RemoteDesktop, Home, About, Shell | all | Default-RemoteDesktop.png, Default-Home.png | Keycaps are inconsistent. RemoteDesktop's "Ctrl+Alt+P" is plain bold text, not the keycap style Home uses, and the spelling varies: `Ctrl + K` (Home, About), `Ctrl+K` (ShellView), `Ctrl+Alt+P` (RemoteDesktop). | 3 | fixed (s2c/Default-RemoteDesktop.png; Ctrl+Alt+P is a Border.kbd keycap) |
| L-037 | Processes, Logs, Files, Personalize | all | Default-Processes.png, Default-Logs.png, Default-Files.png, Default-Personalize.png | Text fields come in three shapes. The search boxes (Processes, Logs "Search logs…", Files) and Personalize's "Seed" are filled or underlined, and have no label, while the fields beside them are outlined with floating labels. | 3 | fixed (s2c/Default-Logs.png, s2c/Default-Processes.png, s2c/Default-Files.png, s2c/Default-Personalize.png; the Logs search took the placeholder field Processes and Files use, and Seed was already an outlined, labelled field like the pickers beside it) |
| L-038 | Files, Logs, Settings, others | all | Default-Files.png, Default-Logs.png, Default-Commands.png | The page margin and header left edge jump between views: 20 px on Files (`FileTransferView.axaml:46`), 32 on Commands, Apps, Processes and Routines, and 40 on Logs and Settings. | 4 | fixed (s4-after/Default-Files.png, s4-after/Default-Logs.png, s4-after/Default-Settings.png; every page takes `PageMargin`, 32. Sensors and Remote Desktop are full-bleed workspaces under a toolbar and take none) |
| L-039 | Settings, About | all | Default-Settings.png, Default-About.png | The page header layout differs from every other view: Settings and About centre the title beside "Back to Home", and About leaves a ~50 px gap between title and subtitle where the others leave ~25. | 4 | fixed (s4-after/Default-About.png, s4-after/Default-Settings.png; title and subtitle sit 4 px apart, as on every other page). The centred title beside "Back to Home": wont-fix: sub-pages opened from Home use a centred header with a Back button; deliberate |
| L-040 | Personalize | all | Default-Personalize.png | The sheet's cards and tab strip run to the right edge with no margin (left 20 px, right 0); the cards end under the scrollbar and "Layout" touches the edge. The first card's description is squeezed into a ~110 px column and wraps to five lines. | 4 | fixed (s4-after/Default-Personalize.png; the cards sit 16 px from both sheet edges with the scrollbar in a gutter beside them, and the base-mode description sits under its picker in the wide column, two lines) |
| L-041 | Sensors | all `*-C1` | final/Chalk-Light-C1-Sensors.png, final/Chalk-Dark-C1-Sensors.png | At contrast 1 the RAM Load, VDDCR_SOC, Average Effective Clock and "Enhanced · CPU IOD Hotspot" cards render a mid-tone fill and their titles measure 2.0-3.5:1: white on mid grey in light cells, near-black on mid slate in dark. The family ink was chosen against the opaque container, but the body is the container at the glass alpha over the page, and at contrast 1 the container sits on the far side of the page's tone. | 1 | fixed (final-fix/{Chalk,Ink,Chroma}-{Light,Dark}-C1-Sensors.png; such a pair is turned round to black or white ink on the container's hue at a tone 7:1 from it, `CardSurface.FamilyColors`; titles now measure 10.1-13.7:1 and value chips 6.8-7.9:1, and contrast 0 is unchanged) |
| L-042 | Settings, Routines, Files, Processes, Commands | Wallpaper-Dark-B06 | final/Wallpaper-Dark-B06-Settings.png | The muted page subtitle sits straight on the wallpaper and measures 1.6-2.4:1 over its bright areas. The title survives on its outline. | 2 | fixed (final-fix/Wallpaper-Dark-B06-{Settings,Routines,Files,Processes,Commands}.png; under a wallpaper backdrop the subtitle sits on the opaque surface, 10.9:1. final-fix/Default-Settings.png is unchanged) |
| L-043 | Home | all | Default-Home.png | With a phone connected and no latency measured yet, a bare unlabelled "—" shows under "Status / Connected" (L-005 covered the no-phone case). | 3 | fixed (the line stays hidden until there is a reading; HomeLayoutRenderTests) |
| L-044 | Personalize | Chalk-Dark-C0, Chalk-Dark-C1 | final/Chalk-Dark-C0-Personalize.png | The hue wheel's selection ring is light on the pale wheel a low-chroma seed paints in dark schemes, about 1.1:1. | 2 | fixed (final-fix/Chalk-Dark-C0-Personalize.png, final-fix/Chalk-Dark-C1-Personalize.png, final-fix/Chalk-Light-C0-Personalize.png; the ring has a surface-coloured edge either side) |

Views with no finding of their own: Commands (clean on all three cells) and Routines (the empty state is
complete and readable on all three cells).

## Loading, empty and error states

RemEx-a17sh.5. Loading is `BusyPlaceholder`. Empty and error use `StateMessage` (`remex.desktop/Controls/`):
a title, one hint line, and a Try again button only where a retry command already exists. An error title
takes the error colour and never shares the screen with the empty state. Tests named below are in
`remex.desktop.render.tests/ViewStatesRenderTests.cs` unless a file is given. Captures are under
`assets/ui-polish/s5/`.

| View | Loading | Empty | Error |
|---|---|---|---|
| Home | "Check again" on System status shows a spinner while it checks (`Home_EmptyCardsAndAnUnreachableStatusCheck_UseTheSharedPiece`). | "No pinned sensors yet" with an Open Sensors button; "No activity yet…" under Recent activity (same test; `default/Default-Home.txt` lists the Open Sensors button). | "Couldn't check this PC" in the System status card. Its own Check again button is the retry (same test). |
| Sensors | A skeleton over the canvas while connected with no readings yet (`Sensors_WaitingFailedAndNoSensorCards_AreThreeDifferentStates`). | "No sensor cards yet" when readings exist but none is on the canvas (same test). The Latency card says "Waiting for a phone" (L-011; `default/Default-Sensors.png`). | "Couldn't load sensor readings" when the host link is down and nothing has arrived (same test). |
| Commands | N/A: a fixed set of buttons with nothing to load. | N/A: the buttons are always there. | N/A as a page state: a power command sent while disconnected surfaces through the shell's connection banner, and Wake-on-LAN reports on its own status line. |
| Launcher | N/A: the list is a local file read once before the page draws, with nothing shown while waiting. | "You haven't added any programs yet." with Add a program as the primary button (`Launcher_WithNoApps_OffersAddProgram`). | N/A in the view: `LauncherStorageService.LoadEntriesAsync` (remex.core) returns an empty list for an unreadable file, so the view can't tell failure from empty. Tracked in RemEx-yras1. |
| Processes | The list's skeleton (`Processes_Loading_IsTheSkeleton`). | "No programs to show yet" (`Processes_EmptyAndStaleList_ShowTheirOwnStates`). | "Couldn't load programs" with Try again when the first load fails (`Processes_AFailedFirstLoad_IsAnErrorWithTryAgain_NotAnEmptyList`; `chalk-headless/Chalk-Light-C0-Processes-error.png`). A later failure keeps the last list under the existing banner. |
| Files | A spinner over the dimmed listing, on a loading tree node, and in the preview pane (`Files_AnEmptyFolder_SaysSo_AndLoadingIsTheSpinner`). | "This folder is empty." with a drag-to-copy hint; the preview pane says "Select a file to preview it." (same test; `default/Default-Files.png`). | "Couldn't load files" with the host's reason and Try again (`Files_AFailedLoad_IsAnErrorWithTryAgain_NotAnEmptyFolder`). |
| Logs | Live: N/A, the in-memory buffer is already there when the page opens. Service tab: a spinner on the query button (`Logs_EmptyLiveList_AndEveryServiceTabState`). | Live: "No log entries to show yet". Service tab: a prompt before the first query, then "No system event log entries yet" with the reason (same test). | Service tab: "Couldn't load the system event logs" with the reason and Try again (same test). |
| Settings | The file-sharing list's skeleton (`Settings_AnUnreadableTrustStore_IsAnError_NotNoTrustedDevices`). | Compact one-liners for paired devices, file-sharing devices and alerts (same test; `remex.desktop.tests/Views/PlateSurfaceTests.cs`). | "Couldn't load the file-sharing list" with Try again (same test). |
| About | A spinner on Check for updates while it checks (`About_CheckingForUpdates_ShowsTheSpinnerOnItsButton`). | N/A: version, What's new and FAQ are built into the app. | N/A as a page state: an update check is an action, and its result stays on the status line beside its button. |
| Remote Desktop | A spinner on the display picker while it lists monitors (`RemoteDesktop_FindingDisplays_ShowsTheSpinnerOnThePicker`). | Exception: the "Connect and press Start" placeholder sits in the stream surface, which `docs/REGRESSION-GUARDS.md` covers, so it was left as it is. | Exception: the stream-error card and the display-load failure on the status line are part of the stream surface, so they were left as they are. |
| Routines | N/A: `Refresh()` reads the in-process host synchronously, so there is nothing to wait for. | The existing empty state, unchanged; the other states follow its wording (`Routines_AnUnreachableHost_IsAnError_AndNoRoutinesIsTheEmptyState`). | "Couldn't load routines" in the list area, where the old banner was (same test). |
| Personalize | N/A: every setting is local and read synchronously. | "No saved palettes yet" with how to save one (`Personalize_NoSavedPalettes_SaysHowToSaveOne`). | N/A: no data source; a wallpaper or font failure is reported beside its own control. |

Out of the table: the progress and failures of a single action (end a process, save, launch, transfer,
the Files fingerprint and verify rings) stay where that action reports them. The search no-results lines on Processes, Files and Launcher use the same piece.

## Not captured

- **Tray flyout.** No `--view` opens it and nothing inside RemEx's window invokes it; it opens only from
  the Windows notification-area icon, which belongs to Explorer, not RemEx. Reaching it would need a
  click outside RemEx's own buttons.
- **Command palette.** Invoking "Open command palette (Ctrl+K)" through `InvokePattern` on Home (Default
  cell) did not leave a palette on screen: 3 s later no `Command palette` window existed and the main
  window was unchanged. The likely cause is that the palette closes on deactivation (RemEx-27a0s) and the
  host was not the foreground window. Bringing it forward would be a focus change, which is banned.
- **Dialog.** Captured: "Add a program" (Launcher → "Add a program" via `InvokePattern`, Default cell). It
  is an owned window, so `ui-snapshot.ps1 -WindowTitle` (top-level windows only) can't find it; it was
  grabbed from its UIA rectangle instead (`Default-Dialog-AddProgram.png` + `.txt`).

## RemoteDesktop notes

RemoteDesktop needs a connected phone to stream, so only its disconnected state was judged: the "Connect
and press Start" empty state, the toolbar and the status bar. The empty state itself is complete on all
three cells. Its toolbar overflow (L-029), the magenta Quality slider (L-023) and the plain-text keycap
(L-036) are in the table. Streaming, zoom and pan are not covered by this ledger.

## Spacing scale

RemEx-a17sh.4. Spacing sits on 0, 4, 8, 12, 16, 24, 32 and 48 (20 and 40 are off it). The tokens live in
`Themes/Shared/FallbackPalette.axaml` beside the radius tokens and do not scale themselves (`UiScale` is a
`ScaleTransform` on `MainWindow`):

- `Spacing4` … `Spacing48` (`x:Double`) for `Spacing`, `RowSpacing` and `ColumnSpacing`.
- `Thickness4` … `Thickness48` (uniform `Thickness`) for a uniform `Margin` or `Padding`.
- `PageMargin` (32) for the outer margin of every page (L-038).

A uniform value uses its token. A mixed thickness such as `0,0,8,0` stays a literal as long as every side is
on the scale; there is no token per combination. Zero stays a literal. `SpacingScaleRatchetTests` pins the
off-scale count (347 before the migration, 91 after) and the uniform literals still waiting for a token
(325 before, 7 after: PhoneWindow's five and the two tray-flyout chrome margins that `TrayFlyoutGeometry`
mirrors and its tests read as numbers).

## Deliberate spacing

The 91 off-scale literals that stay, by class:

| Class | Count | Examples |
|---|---|---|
| Hairline and optical nudges of 1 or 2 px | 52 | `Spacing="2"` between a setting's title and its description; `Margin="0,2"` |
| Negative margins that line a control up with its neighbours | 12 | Home's `-4,8,-4,0` link row and `-24` pinned list, the Routines coach overlay's `-32` that cancels `PageMargin`, the Personalize resize grip's `-4` |
| Indents that mirror an icon plus its gap | 11 | About's `30` (18 px icon + 12 px gap), Routines' `28` step indent and the `10` icon gap it mirrors |
| Positional offsets beyond the scale | 6 | the app-bar title's `220` caption reserve, Logs' `106` column, Files' `54` and `260,24`, the Routines coach cards |
| PhoneWindow body geometry (out of scope, in flight elsewhere) | 3 | its `6` and `6,40,40,6` frame insets |
| Tray flyout metrics that `TrayFlyoutGeometry` mirrors | 2 | the card margin `6` and the cards panel `6,0` (`CardMargin`, `CardsPanelInset`) |
| `.pill` CTA paddings documented in source (RemEx-cgrv3) | 2 | `18,12` on the palette launcher, `14,7` on Clear activity |
| Keycap padding | 1 | `Border.kbd`'s `6,2` in `App.axaml`: the 2 px vertical padding centres the small bold caps and keeps a keycap no taller than the caption line beside it |
| Remote Desktop stream area | 1 | the "Connect and press Start" card, left untouched with the stream surface |
| Alignment measured on the live window (comment in source) | 1 | the Personalize drawer footer label's `28` |

Snapping rule for anything else: the step its siblings already use, otherwise the nearest step, and on a tie
the smaller one.

The Launcher tiles are fixed-width and left-aligned, and the search box follows the tile extents, so a band of up
to one tile width stays empty on the right. Reviewed in the final sweep and left as is.
