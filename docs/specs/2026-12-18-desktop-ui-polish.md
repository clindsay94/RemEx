# PC UI polish pass

Epic: **RemEx-a17sh**. Scope chosen by Connor on 2026-12-18: the Large pass, all six steps.
Branch `feat/desktop-ui-polish`, cut from `origin/main` at `33263e9b`.

## Goal

Make the PC app look finished and consistent after the Material overhaul (RemEx-kb4im). Every view
gets looked at across the palette sweep, what looks wrong gets fixed, and the consistency rules are
held by ratchet tests so they cannot drift back.

## Not in scope

- New features, navigation changes, or a redesign of any view.
- Android, and the phone window (in flight on `feat/phone-window-ui*`).
- Redraw and virtualization performance: RemEx-22z0r, RemEx-162e9, RemEx-vjr1n.
- Translating the PC `.resx` files (RemEx-nxh9j). New strings still land in all nine locales.
- Swapping one Material.Avalonia control for another.

## Baseline

Measured on 2026-12-18 over the 50 `.axaml` files in `remex.desktop` (about 12,100 lines), plus one
screenshot and UI Automation tree of the installed 4.0.0 Home page. Counts are attribute literals;
they are candidates for the ledger, not findings. **Only Home has been looked at.** The other views,
and every palette except the one that was live, are unseen until step 1.

| Area | Baseline |
|---|---|
| Corner radius | 25 distinct values. 122 literals against 15 token references. `HomeView` 33, `ShellView` 19, `SettingsView` 12, `PersonalizeColourTab` 10. |
| Spacing | No scale. 18 distinct `Spacing` values, 139 distinct `Margin`s, 53 distinct `Padding`s. |
| Inline font size | 54 literals in 18 files. `TypographyVocabularyTests` pins its own count at 65. |
| Monospace font | 14 sites, five spellings, none using the `JetBrainsMono` resource in `App.axaml`. |
| Shortcut keycaps | 21 hard-coded sites, two spellings (`Ctrl + K` in Home and About, `Ctrl+K` in `ShellView`). No shared style. |
| Opacity | 30 distinct literals. |
| Loading state | `BusyPlaceholder` in Logs, Settings and Processes only. |
| Already sound | Hover, focus and disabled states live in `App.axaml`. Every `icon-button` has a tooltip or an automation name. No hex colours in any view. |

Inline font sizes and opacity literals are not migrated wholesale in this pass. The existing
typography ratchet already stops the first from growing, and a site the ledger flags as looking
wrong is fixed in step 2.

Seen on Home:

1. The command-palette hint runs into its `Ctrl + K` keycap (`HomeView.axaml`, the launcher `Grid`
   has no gap between its text column and the keycap).
2. The System status card and the outline sensor cards draw only a left edge with rounded corners.
   The live profile had customized surfaces, so this is confirmed or dismissed on the Default cell.
3. Home sensor cards expose the UI Automation name `Remex.Desktop.ViewModels.SensorViewModel`.
4. Sections sit at four different widths and alignments.
5. The phone card shows a stray dash under "Waiting for a phone".

## Rules that hold for every step

- **A UI change is not verified until it has been looked at.** Use the `ui-verify` skill; `verify.ps1`
  passing is necessary and not sufficient.
- **Never inject keystrokes, Tab or focus changes.** `--view <Name>` and UIA `InvokePattern` on
  RemEx's own buttons are the only levers.
- **No hex literal and no new key in a `Themes/*.axaml` preset.** New tokens go in
  `Themes/Shared/FallbackPalette.axaml`, next to the radius tokens.
- **Read `docs/REGRESSION-GUARDS.md`, "Desktop shell — Material.Avalonia template parts", before
  touching `ShellView.axaml`, `MainWindow.axaml` or `App.axaml`.**
- **Do not let the inline-font-size baseline in `TypographyVocabularyTests` rise.** Lower it in the
  same commit as any sweep that reduces the count.
- **Documented exceptions stay.** Some inline values carry a comment saying they are deliberate
  (for example the `.pill` paddings in `HomeView`, RemEx-cgrv3). A migration keeps them and counts
  them as exceptions; it does not flatten them.
- **Check the applied theme before trusting a claim about a control template** (`bd memories
  check-the-applied-theme`).
- A changed `.axaml` needs a rebuild, not a build (`bd memories axaml-changes-need-rebuild`).
- Each step commits on its own, with its bead ID, after `verify.ps1`.

## Step 1 — Eyes pass (RemEx-a17sh.1)

Capture every view and write down what is wrong before changing anything.

- Run `scripts/ui-palette-sweep.ps1 -Cells Default,Chalk-Light-C0,Chroma-Dark-C1`. It covers Home,
  Sensors, Commands, Launcher, Processes, Files, Logs, Settings, About and PhoneWindow.
- Capture RemoteDesktop, Routines and Personalize on the same three cells with
  `ui-hotreload.ps1 -Start -NoBuild -AppArgs '--view <Name>'`, since the sweep's view list leaves
  them out.
- Also capture the tray flyout, the command palette and one dialog on the Default cell.
- Read every PNG. Write `docs/UI-POLISH-LEDGER.md`: one row per finding with view, cell, capture
  name, what is wrong, and the step that owns it.

**Cost.** The sweep stops the installed RemEx and swaps `dashboard_layout.json` (backed up first,
restored in a `finally`). Three cells by ten views is thirty launches, about 15 to 20 minutes, and
the phone is disconnected for that time. It needs a Debug build of this worktree first, and
Connor's go-ahead on the day.

**Done when** every view has a capture on all three cells, the ledger is tracked by git, and every
row names an owning step or is marked wont-fix with a reason.

## Step 2 — Fix what is seen (RemEx-a17sh.2)

Depends on step 1. Fix each ledger row this step owns, starting with the five Home items above.

Two open beads close here:
- **RemEx-pp4cm.6**: window size and position are not remembered. Persist them in the profile and
  validate against the current screens before restoring.
- **RemEx-tu1vm** (PC half): About "What's new" still describes 3.0.

**Done when** every owned row is fixed and re-captured, or marked wont-fix with a reason. A fix that
a headless render can see gets a test in `remex.desktop.render.tests`.

## Step 3 — Cheap consistency (RemEx-a17sh.3)

Independent of step 1. Three mechanical migrations, each with a ratchet test built like
`TypographyVocabularyTests` (a pinned baseline plus a slack bound, so a sweep that lowers the count
must re-pin it).

1. **Monospace.** All 14 sites use `{StaticResource JetBrainsMono}`. Ratchet: no `FontFamily`
   literal naming a monospace face under `Views/` or `Controls/`.
2. **Keycaps.** One keycap style in `App.axaml`, one spelling, applied at all 21 sites. The key
   names themselves stay untranslated.
3. **Corner radius.** `CardCornerRadius` and `RemoteCardCornerRadius` are user settings written by
   `ThemeService.cs:407-408`, so a card with a literal radius ignores the Personalize slider. Each
   literal is sorted into one of three groups:
   - a card surface → the dynamic card token;
   - any other shape → `CornerRadiusSmall` (8), `Medium` (16), `Large` (28) or `ExtraLarge` (36),
     adding a token only if the ledger shows a real fourth size (the 6 used 28 times is the
     candidate);
   - a deliberate one-off → kept, with a comment, and counted as an exception.

**Done when** the three ratchets are in and green, and the sweep shows no shape change the ledger
did not ask for.

## Step 4 — Spacing scale (RemEx-a17sh.4)

Depends on steps 1 and 3; it rewrites the same view files as step 3, so it runs after it.

- Define a 4-based scale (4, 8, 12, 16, 24, 32, 48) as `x:Double` and `Thickness` resources in
  `FallbackPalette.axaml`. `UiScale` is a `ScaleTransform` on `MainWindow`, so the tokens do not
  need to scale themselves.
- Migrate one view per commit, largest first: `ShellView`, `HomeView`, `FileTransferView`,
  `CanvasView`, `SettingsView`, `RoutinesView`, then the rest.
- An off-scale value stays only where the ledger or an existing comment says it is deliberate.
- Ratchet: the count of off-scale `Spacing`, `Margin` and `Padding` literals.

This is the largest change for the least visible gain. Each view gets a before and after capture on
the Default cell, and a migration that moves anything the ledger did not ask to move is reverted.

**Done when** every view is migrated or listed as an exception, and the ratchet is pinned.

## Step 5 — Loading, empty and error states (RemEx-a17sh.5)

Depends on step 1.

- Inventory what each view shows while loading, when it has nothing to show, and when its source
  failed. Record it as a table in the ledger.
- Give every view the same three states: the same component (`BusyPlaceholder` for loading), the
  same placement, and one wording pattern.
- Every new string goes through `Localization/` in all nine PC locales, in plain English for
  non-technical users.

**Done when** the table has no blank cell and each state can be reached in a render test or a
`--view` capture.

## Step 6 — Verify (RemEx-a17sh.6)

Depends on steps 2 to 5.

- Run the full 15-cell sweep and read every capture against the ledger.
- Run `remex.desktop.render.tests` and `scripts/verify.ps1`; `-Check` must say VALID.
- Write the `docs/CHANGELOG.md` entry.
- Linux: run the desktop tests under WSL with the self-contained flags, or file a bead for what
  could not be checked there.

## Order

```
1 eyes pass ──┬── 2 fix what is seen ──┐
              ├── 5 states ────────────┤
3 consistency ┴── 4 spacing scale ─────┴── 6 verify
```

Steps 1 and 3 can start at once. Steps 3 and 4 never run in parallel with each other or with step 2
on the same view file.

## Risks

- **A token migration changes a shape nobody asked to change.** Guarded by the before and after
  captures in steps 3 and 4.
- **The sweep dies mid-run** and leaves an adversarial palette as the live profile. The script
  refuses to start while `dashboard_layout.json.sweep-backup` exists; that backup is the real
  profile and is restored by hand.
- **A ratchet that cannot fail.** Each new ratchet is proven by injecting one violation and watching
  it go red, using the `git diff > inject.patch` / `git apply -R` method, never `git checkout --`.
