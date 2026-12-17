# 02 — UI/UX Design (Easy-First Studio Interface)

## 1. UX Philosophy

AvaTrack replaces a two-app workflow (a tracker plus an avatar viewer) with one window:

- **Steps first.** The side panel opens with four numbered steps: Avatar, Camera, Calibration, Send to OBS. Each has one button.
- **Tabs for the rest.** Settings sit in five tabs, and every setting has one line of help.
- **Simple and Advanced.** Simple is the default. Advanced only adds output resolution and background, test recordings and the debug log.
- **Never in the output.** The interface is not captured by OBS, the virtual camera or PNG export.

Colours, type, spacing and components are in [DESIGN.md](../DESIGN.md).

---

## 2. Screen & State Wireframes

The avatar fills the whole window. One collapsible side panel and a small live bar float over it.

### 2.0 Start Menu (every launch)

The front door, like a game title screen. It covers the studio until an avatar is chosen.

```text
+------------------------------------------------------------------------------+
|                                  AvaTrack                                    |
|                            Avatar tracking studio                            |
|                                                                              |
|                         (grey mannequin on a round                           |
|                          stage: idles, and every                             |
|                          12-20 s walks one circle)                           |
|                                                                              |
|   +----------------------------------------------------------------------+   |
|   | MyAvatars                                                  12 avatars |   |  <- only once a
|   | [thumb] [thumb] [ HM ] [thumb] [thumb] ...                       >   |   |     folder is picked
|   +----------------------------------------------------------------------+   |
|        ( Select folder )   [ Select avatar ]   ( Use last avatar )           |
|                                                 Hana.avatrack                |
|                              Back to studio     <- only when opened from it  |
+------------------------------------------------------------------------------+
```

- **Select folder** picks an avatar library folder (Windows folder picker). It is remembered, and the button then reads **Change folder**. The folder's `.vrm` / `.avatrack` files (plus one subfolder level) appear as a horizontal card strip. Each card shows the file's embedded thumbnail (VRM meta thumbnail, or `preview.png` in an `.avatrack`), read without loading the model, or the initials when there is none. Clicking a card loads it.
- **Select avatar** opens one file (the same dialog as `Ctrl+O`).
- **Use last avatar** loads the most recent avatar and shows its file name underneath. On a true first launch it is disabled with "No avatar used yet". If the file was moved or deleted, it opens the next Recent avatar and a toast says which.
- A successful load hands over to the studio. A failed load shows an error toast and stays on the menu.
- The Setup tab has **Back to menu**. While the menu is open the avatar is hidden and viewport input and shortcuts pause; **Back to studio** returns to the view as it was.
- The mannequin, idle and walk clips are Quaternius' *Universal Animation Library* (CC0). The stage sits on its own layer (29), which the capture camera culls, so it never reaches OBS or PNG output.

### 2.1 Studio

```text
+------------------------------------------------------------------------------+
| AvaTrack  Hide settings « |                               [ status toast  ]  |
| Show camera preview  (o ) |                                                  |
| (v) Avatar       [Change] |                                                  |
| (2) Camera        [Start] |              ( 3D avatar fills                   |
| (3) Calibration     [Run] |                the whole window )                |
| (4) Send to OBS [Go live] |                                                  |
| Setup Body Face Output St.|                                                  |
| +-----------------------+ |                                                  |
| | option card           | |                                                  |
| | control and help text | |                                                  |
| +-----------------------+ |                                                  |
| [       Away mode       ] |        (Calib)(Away)(Photo)(Rec)(Live)(Hide)    |
+------------------------------------------------------------------------------+
```

| Tab | Contents |
| :--- | :--- |
| **Setup** | Avatar, tracking source, camera and its warnings, mirror, calibration, Simple/Advanced, theme, shortcuts |
| **Body** | Motion style, responsiveness, head movement, re-center and its hotkeys, auto re-zero, tracker mode |
| **Face** | Face strength, face mode, limits for this avatar, expression capture, microphone lip sync, expression hotkeys |
| **Output** | Look, OBS (Spout2), virtual camera, motion capture; in Advanced also resolution and background |
| **Status** | Tracking status, iPhone address, VMC receive; in Advanced also test recordings and debug log |

- **Side panel**: 360 px. **Hide settings «** collapses it and **»** brings it back.
- **Camera preview**: docked at the top of the panel, mirrored, with an optional overlay of the detected points.
- **Live bar**: Calibrate, Away, Save PNG, Record motion, Go live, Hide UI. It fades after a few idle seconds if that is switched on.
- **Toasts** (top right): info fades; errors stay until dismissed.
- **Viewport**: left-drag pans, scroll zooms, right-drag orbits, double-click resets. The view is also the output framing and is saved per avatar.

### 2.2 Guided overlays

- **Calibration wizard**: pick a source, hold your hands beside your face (measures arm proportions), then hold a neutral face.
- **Expression capture**: 11 poses with the live camera, a countdown and progress. See [03 §7](03-tracking-and-calibration.md#7-calibration).

### 2.3 Expression Radial Wheel & Hand Gesture Strip (`Tab`)

- **Center Ring**: `Reset All` hub button + 8-slice Painter2D radial wheel + `All` / `Expressions` / `Costumes` category pills + `< Page >` paging.
- **Bottom Hand Gesture Strip**: `Both` / `Left` / `Right` target selector + `Auto` clear + 8 quick buttons (`Neutral`, `Fist`, `Open`, `Point`, `Peace`, `Rock`, `Gun`, `Thumb`) with `1`–`8` keyboard shortcuts.
- Supports both **VRM Expressions** (auto-populated from VRM0/1 clips) and **VRChat Avatars 3.0** toggles/menus from `.avatrack`.

### 2.4 Thumbnail / Photo Studio Mode (`[Photo]` in live bar)

Clicking `[Photo]` in the live bar opens **Photo Studio Mode** (`Ctrl + P` remains an instant PNG snapshot anywhere):
- **Pose Source**: `[Freeze live]` (`3s` / `5s` timer or instant) or `[Preset: Neutral Stand / Wave / Peace Sign / Thinking / Portrait Lean / Hands on Hips]`.
- **Expression & Gaze**: Pick any avatar expression + weight slider, plus **Look at camera** eye-gaze lock.
- **Studio Lighting**: `Look` preset (`Studio` / `Soft` / `Dramatic` / `Flat`) + `Rim light` strength slider.
- **Camera**: `FOV (10°–60°)` slider, `Save view` / `Reset view`, `Rule of thirds grid` toggle (excluded from PNG output).
- **Export**: `[Save 1080p PNG]`, `[Save 4K PNG]`, and `[Copy PNG]` (writes RGBA PNG directly to the Windows clipboard).

---

## 3. Theme

Dark (default) and Light swap at runtime through the root class `.theme-dark` or `.theme-light`. The token tables are in [DESIGN.md](../DESIGN.md#colour-tokens). Surfaces are fully opaque: translucent panels let the avatar smear through, and UI Toolkit has no backdrop blur.

---

## 4. Keyboard Shortcuts

These work while AvaTrack is focused:

| Shortcut | Action |
| :--- | :--- |
| `Space` | Away mode |
| `Tab` | Open / close Expression Radial Wheel & Hand Gesture strip |
| `1` – `8` (wheel open) | Trigger Hand Gesture override (`Neutral` .. `ThumbsUp`) |
| `Ctrl + K` | Quick calibrate (3 s) |
| `Ctrl + O` | Open avatar file |
| `Ctrl + P` | Save transparent PNG |
| `F9` | Hide or show the whole interface |
| `Esc` | Close wheel, Photo Studio, or Zen mode |
| Double-click viewport | Reset the view |

These work everywhere, also while OBS or a game is focused, and can be changed:

| Shortcut | Action | Where to change it |
| :--- | :--- | :--- |
| `Ctrl + Shift + R` | Re-center head and body | Body tab |
| `Ctrl + Shift + E` | Turn off expressions switched on by hotkeys | Body tab |
| `Ctrl + Shift + F9` | Start or stop motion recording | Output tab |
| `Alt + O` | Toggle Desktop Overlay click-through | Output tab |
| None by default | Toggle one avatar expression | Face tab, per avatar |

AvaTrack only reads these keys. The focused app still receives them.
