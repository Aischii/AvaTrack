# AvaTrack design system

The studio UI is built with Unity UI Toolkit. This file is the reference for how it looks and why. The rationale and the screen-by-screen UX live in [docs/02-ui-ux-design.md](docs/02-ui-ux-design.md); this file covers the visual rules you need to change a screen without breaking the look.

Source of truth:
- `unity-app/Assets/AvaTrack/UI/Styles/AvaTrackTokens.uss`: layout and components.
- `AvaTrackDark.uss` and `AvaTrackLight.uss`: colour tokens.
- `UI/Layouts/MainStudio.uxml`: structure.

If this file and the USS disagree, the USS wins. Fix this file.

## Principles

1. **The avatar is the product.** It fills the window. All chrome floats over it on solid surfaces, and nothing covers the face by default.
2. **One step at a time.** Setup reads as numbered steps (Avatar, Camera, Calibration, Send to OBS), each with one primary button.
3. **Explain every option.** Every setting has a one-line `option-help` under it that says what it does and when to change it.
4. **Calm when live.** The live bar fades when idle, F9 hides everything, and status goes to toasts, not modal dialogs.
5. **Never in the output.** Preview, overlay and UI are never captured to OBS or PNG.

## Colour tokens

Colours are set as CSS variables on `.theme-dark` / `.theme-light` on `studio-root`. Never hard-code a colour in a component; add a token to both theme files.

| Token | Dark | Light | Use |
|---|---|---|---|
| `--bg-viewport` | `#12151C` | `#E7EBF2` | 3D backdrop (also set on the camera) |
| `--bg-surface` | `#1A1F2B` | `#FFFFFF` | Panels, cards, toasts, wizard |
| `--bg-hover` | `#262D3D` | `#EEF1F6` | Secondary buttons, badges, hover |
| `--border-subtle` | white 8% | slate 8% | Dividers, option cards |
| `--border-strong` | white 14% | slate 16% | Surface outlines |
| `--text-primary` | `#F1F5F9` | `#0F172A` | Body text |
| `--text-muted` | `#94A3B8` | `#64748B` | Details, help text, inactive tabs |
| `--accent-primary` | `#3B82F6` | `#2563EB` | Primary buttons, selected tab, focus |
| `--accent-live` | `#22C55E` | `#16A34A` | Done steps, live/streaming state |
| `--accent-warn` | `#F59E0B` | `#D97706` | Needs attention |
| `--scroll-thumb` | white 18% | slate 18% | Scrollbar thumb |
| `--scroll-thumb-hover` | white 34% | slate 36% | Scrollbar thumb on hover or drag |

The only fixed colours are white text on primary buttons, and the camera frame background (`rgb(16,18,24)`), which stays dark in both themes so video reads correctly. The wizard check chips use fixed red and green tints.

## Type

The font is the Unity default (Inter-like). Sizes in px:

| Role | Size | Style |
|---|---|---|
| Wizard banner (countdown) | 64 | bold, outlined |
| Wizard title | 20 | bold |
| Panel title | 16 | bold |
| Option title, step title, body | 13–14 | bold for titles |
| Option subtitle | 12 | bold |
| Help text (`option-help`) | 11 | muted, wraps |

Section headers in sentence case ("Tracking source"), not all caps. Help text is one sentence, ideally under 120 characters.

## Spacing and shape

- Spacing steps: 2 · 4 · 6 · 8 · 10 · 12 · 14 · 16 px.
- Screen edge margin is 12 px for the panel and 16 px for floating items.
- Radii:
  - 14 px: surfaces.
  - 10 px: option cards, toasts, camera frame, wizard options.
  - 8 px: buttons, dropdowns.
  - 12 px: pills and badges.
  - 22 px: round icon buttons.
- Depth comes from surfaces with a 1 px `--border-strong` outline. There are no drop shadows.

## Layout

```
┌──────────────┐                                   ┌ toasts ┐
│ Side panel   │                                   └────────┘
│  preview     │            avatar viewport
│  steps 1–4   │
│  tabs        │
│  (scrolls)   │
│ [Away mode]  │          ( live bar )
└──────────────┘
```

- **Side panel** (`.side-panel`), 360 px, fixed left. It contains:
  - Header: title, and **Hide settings «**.
  - Scrolling body: docked preview, steps, tab bar, tab pages.
  - Pinned **Away mode** button at the bottom.
  - Collapsed state: `studio-root.panel-collapsed` hides it and shows the **»** button.
- **Tabs:** Setup · Body · Face · Output · Status. Only the selected `page-*` is displayed. Content is grouped into `.option-card` blocks, each with title, control and help text.
- **Live bar** (`.bottom-bar`): round icon buttons only, centred in the space right of the panel. It fades with `is-idle`.
- **Toasts:** top-right, 340 px. Info toasts replace each other; errors stay until dismissed.
- **Overlays:** the calibration wizard and expression capture (dimmed backdrop and centred card) and the start menu cover everything. The panel hides under `is-menu` and `is-zen`.

## Components

| Component | Class | Notes |
|---|---|---|
| Primary button | `.primary` | Accent fill, white bold text. `.is-live` turns it green. One per step or card. |
| Secondary button | `.secondary` | Hover fill, 1 px border. Border turns accent on hover. |
| Icon button | `.icon-btn` | 44 px round, SVG icon, tooltip required. |
| Step | `.step` | Badge (number, or green check when `.is-done`), title and detail, one `.step-btn`. |
| Tab | `.tab` | Text only. Selected tab: accent text and a 2 px accent underline. |
| Option card | `.option-card` | Title, control, `.option-help`. `.option-subtitle` for sub-groups. |
| Segmented | `.segmented` / `.seg` | Mode and theme pickers. |
| Badge | `.tier-badge` | Pill, accent. |
| Toast | `.toast` | `.is-error` adds a close button. |
| Camera preview | `.preview-window` | Docked in the panel (`.is-docked`). Mirrored, overlay toggle, status line. |
| Wizard | `.wizard-*` | Source options, live frame with target figure, check chips (`.is-ok`), countdown banner. |
| Slider | `.styled-slider` + `.slider-head` | Row of name (left) and value "85%" (right, muted bold) above a full-width 4 px rounded track with a 16 px accent knob. No number box. Added in code by `StudioUIController.StyleControls`. |
| Switch | `.switch` + `.switch-knob` | Every Toggle: label left, 36×20 pill on the right, white knob; `:checked` turns it accent and moves the knob. No square checkboxes. |
| Text or number field | `.unity-base-text-field__input` | Same fill, border and 8 px radius as dropdowns. |
| Hotkey row | `.hotkey-row` + `.hotkey-key` | Name left, key box right. `.is-listening` while waiting for a key, `.is-on` while the expression is active. |
| Record button | `.record-dot`, `.is-recording` | `--accent-record` (dark `#EF4444`, light `#DC2626`). A red dot; while recording, a white square on red. |
| Level meter | `.mic-meter` + `.mic-meter-fill` | 6 px rounded bar, live colour. |
| Warning text | `.diag-warning` | `--accent-warn`, hidden when there is nothing to warn about. |
| Scrollbar | Unity scroller | 6 px rounded pill thumb, no track or arrows, `--scroll-thumb`. Applies to every ScrollView under `studio-root`. |

Rules for every control:
- It never shrinks below its content: children of cards and rows have `flex-shrink: 0`. Only the scroll area shrinks.
- Every icon-only button has a tooltip; tests check this.
- No square controls: number boxes, checkboxes and inputs are rounded or replaced (sliders, switches).
- Live or on states use `--accent-live`, never only a text change.

## Motion

- Chrome fade: 0.35 s opacity.
- Avatar motion is smoothed by tracking, not the UI.
- No bouncing or sliding panels. Changes are instant except fades.

## USS gotchas

- **No `:not()`.** Unity USS doesn't support it, and the whole stylesheet silently fails to load (unstyled grey UI). Write the default rule, then override it with the state class.
- Variables only resolve inside the theme root. Anything added outside `studio-root`, such as dropdown popups (which render in their own panel), won't pick up tokens.
- `:hover` and `:active` work; `:focus` does not work on non-focusable elements.
- A `display: none` element has no layout. Store sizes in code (see `CameraPreviewWindow._rect`) instead of reading them back.
- Test both themes: run the player with `-avatrack-theme light|dark -avatrack-screenshot <png>`.
