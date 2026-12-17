# 11 — UI Redesign Plan

*Agreed 17 December 2026. Not built yet.* Clickable mockup: [mockups/ui-redesign.html](mockups/ui-redesign.html) (open it in a browser). The current UI is described in [02](02-ui-ux-design.md).

## Why

- Settings are hard to find: lighting is under Output, and iPhone and VMC are under Status.
- The preview switch and setup steps fill about 40 % of the panel on every tab, even when they're done.
- Every setting has one to five lines of help below it, so most tabs are two to three screens long.
- The same action appears in up to three places, and the Desktop overlay card exists twice (Output and Status).
- The tab row has no room left for Collab.

## Decisions

| Topic | Decision |
| :--- | :--- |
| Settings | A floating window, moved by its title. No dimming, so the avatar stays visible. It replaces the side panel. |
| Size | 600 × 600. First planned at 720 wide, but that covers the face on a 1440 px window. |
| Sections | Avatar, Tracking, Movement, Face, Look, Output, Collab, App. Each setting exists once. |
| Simple / Advanced | Removed. Rare settings sit in a folded **More** group at the end of their section. |
| Help | Behind a **?** on each row. Click to open the text under the row. |
| Extras | Search, a reset arrow on each changed setting, **Reset section**. |
| Bottom bar | Labelled buttons in groups, with camera and live status lights. **Go live** is the only filled button. |
| First use | Full-screen guided setup, once. Every page can be skipped. **Run setup again** is in App. |
| Style | Neutral charcoal with the current blue. Green only means live or running, red only means recording. |
| Themes | Dark only. People on the light theme switch to dark. |
| Other screens | Start menu, calibration, expression capture, wheel and Photo Studio keep their layout and get the new style. |
| Keys | `Ctrl + ,` opens settings. `Esc` clears the search, then closes the window. |
| Memory | The window reopens at its last position and section. |

## Where everything goes

| Section | Settings | Under More |
| :--- | :--- | :--- |
| **Avatar** | File, back to menu, reset view, face mode, face limits | |
| **Tracking** | Preview, start, source, camera, size, warnings, mirror, calibration, iPhone address, VMC receive | Tracker mode, VMC port |
| **Movement** | Motion style, responsiveness, head movement, re-center with its key, auto re-center | |
| **Face** | Face strength, expression capture, microphone lip sync, expression keys, clear-expressions key | |
| **Look** | Lighting, background, rim light, outline width | Shadow floor, highlight ceiling |
| **Output** | OBS, virtual camera, desktop overlay with click-through and its key, picture size, motion capture with its key | |
| **Collab** | Status, name, join, host, invite, people | Port |
| **App** | Run setup again, fade the bar, shortcut list | Performance, test recordings, debug log |

Moved out of the window: Away, expression wheel, Photo Studio and Save PNG (`Ctrl + P`) are bar or keyboard actions. "Auto re-zero" becomes "Auto re-center".

## Bottom bar

Status lights · Calibrate, Away, Expressions · Photo, Record · **Go live** · Settings, Hide.

Clicking a status light opens its section. The camera light shows the frame rate, and turns amber when there is a camera warning or the source is lost. This replaces the old steps as the place where problems show up.

## Guided setup

1. **Avatar:** pick a file. Already done when the avatar came from the start menu.
2. **Camera:** live preview and warnings, with the iPhone address as the alternative.
3. **Calibration:** the existing wizard, placed inside the page.
4. **Where you'll use it:** OBS, video calls or both. Video calls installs the virtual camera (one admin prompt) and sets the background to Studio gray, since calls have no transparency.

## Style

| Token | Value | Use |
| :--- | :--- | :--- |
| `--bg-viewport` | `#171718` | Behind the avatar, text fields |
| `--bg-surface` | `#222224` | Window and bar |
| `--bg-raised` | `#2C2C2F` | Buttons |
| `--bg-hover` | `#36363A` | Hover, selected section |
| `--border-subtle` | `#3A3A3E` | Borders |
| `--text-primary` / `--text-muted` | `#EDEDEE` / `#A6A6AC` | Text |
| `--accent-primary` | `#2563EB` | Main button |
| `--accent-live` / `--accent-warn` / `--accent-record` | `#22C55E` / `#F59E0B` / `#DC2626` | States |

- Rows instead of boxed cards: 44 px high, name left, control right, a thin line between them.
- Controls are 32 px high. Spacing uses 4, 8, 12, 16, 20 and 24 px.
- At most one filled button per group of settings.

## Build stages

Building starts when the mockup is approved and the Collab work is committed, because both change `MainStudio.uxml` and `StudioUIController.cs`. The app works after every stage, and each stage ends with the suites, a build and screenshots.

| Stage | Work | Done when |
| :--- | :--- | :--- |
| **1. Style** | New tokens, row and button styles; remove the light theme | Every screen is charcoal with no leftover navy |
| **2. Settings window** | Window, sections, move every control, More, help, reset, search; remove the side panel and Simple/Advanced | Every setting in the table is there once and works |
| **3. Bottom bar** | Labels, groups, status lights | Lights follow camera, warnings and live state |
| **4. Guided setup** | Four pages around the existing wizard | A new user gets from first launch to live without opening settings |
| **5. Other screens** | Start menu, capture, wheel, Photo Studio; update docs 02 and DESIGN.md | Screenshots of all screens match |

### Building notes

- Controls keep their element names (`responsiveness`, `spout-btn`, …), so the bindings and the M3 suite carry over. The suite's required-element list changes with the panel, steps, tabs and theme buttons.
- `StudioUIController` is already large. The window, search, setup and bar each get their own class.
- Search reads the rows' names and help texts, so new settings are found without extra work.
- Reset needs one list of default values. Today they are spread over the UXML and the session.
- `-avatrack-card` keeps its old names and opens the matching section. `-avatrack-theme` is ignored.
- New M3 checks: no duplicate element names, every row has help or needs none, search finds each row, reset restores the default, and the window stays reachable after the app window shrinks.
