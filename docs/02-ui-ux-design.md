# 02 — UI/UX Design (Easy-First Studio Interface)

## 1. UX Philosophy

Existing dual-app workflows (*Avatar MoCap* + *VRC Avatar Viewer*) overwhelm new users with nested technical settings across two windows. **AvaTrack** uses **Progressive Disclosure** built in **Unity UI Toolkit (UXML/USS)**:

- **Simple Mode (Default)**: A first-time user goes from launch to live in OBS in **under 60 seconds** using a visual **3-Step Setup Checklist** (`1. Load Avatar -> 2. Start Tracking & Calibrate -> 3. Output to OBS`).
- **Advanced Mode (1-Click Toggle)**: Unlocks per-part min/max blendshape sliders, One-Euro filter tuning, GPU/CPU inference toggles, camera FOV/lighting studio, and FX parameter debuggers.
- **Zero-Clutter Viewport**: Sidebars collapse cleanly, and streaming outputs (Spout2 / Virtual Webcam / Thumbnail PNG) **never** show UI chrome.

---

## 2. Screen & State Wireframes

Layout reference: VTube Studio's model-first screen. The avatar fills the whole window and every piece of chrome floats over it; there are no docked panels and no top bar.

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
- The Avatar card has **Back to menu**. While the menu is open the avatar is hidden and viewport input and shortcuts pause; **Back to studio** returns to the view as it was.
- The mannequin, idle and walk clips are Quaternius' *Universal Animation Library* (CC0). The stage sits on its own layer (29), which the capture camera culls, so it never reaches OBS or PNG output.

### 2.1 Empty / First-Launch State

```text
+------------------------------------------------------------------------------+
| +-----------------+                                                          |
| | Get set up    x |                                                          |
| | (1) Load avatar |              +---------------------------+               |
| |     [Open file] |              |     Load your avatar      |               |
| | (2) Tracking    |              |     .vrm or .avatrack     |               |
| |   [Start camera]|              |    [ Open Avatar File ]   |               |
| | (3) Send to OBS |              |  RECENT  Hana.avatrack    |               |
| |       [Go live] |              +---------------------------+               |
| +-----------------+                                                          |
|                                                                              |
|          ( Avatar )( Tracking )( Output )( Settings ) | ( Calib )( Away )     |
|                                                  ( Photo )( Go live )( Hide ) |
+------------------------------------------------------------------------------+
```

### 2.2 Main Studio Workspace (Active Tracking)

```text
+------------------------------------------------------------------------------+
| [* Setup 2/3]                                         [ Loaded Hana      ]   |
|                                                       [ ! Error ...    x ]   |
|                                                                              |
|                             ( 3D avatar fills                                |
|                               the whole window )                             |
|                    +----------------------+                                  |
|                    | Tracking           x |   one card at a time,            |
|                    | SOURCE  [Webcam   v] |   opens above its icon           |
|                    | [Start camera][Calib]|                                  |
|                    | MOTION  [Normal   v] |                                  |
|                    +----------------------+                                  |
|        ( A )( T*)( O )( S )  |  ( Calib )( Away )( Photo )( Live )( Hide )   |
+------------------------------------------------------------------------------+
```

- **Bottom bar** (centre): setup icons open cards (**Avatar**, **Tracking**, **Output**, **Settings**); after the divider are live actions (**Calibrate**, **Away**, **Photo**, **Go live**, **Hide UI**). Every icon has a tooltip. Icons are SVG line icons tinted by the theme.
- **Cards**: opaque, rounded, one open at a time; clicking the icon again, the ×, `Esc` or the viewport closes them.
- **Checklist** (top-left): open on first launch, collapses to a `Setup n/3` pill once output is live; the pill reopens it.
- **Toasts** (top-right): status messages. Info toasts replace each other and fade after 3.5 s; errors stay until dismissed.
- **Settings card**: Simple/Advanced, Dark/Light, "Hide controls when idle", shortcut list.
- **Auto-hide**: with an avatar loaded and no card open, chrome fades after 4 s without input; any input brings it back. `F9` hides everything.
- **Viewport**: left-drag pans, scroll zooms, right-drag orbits, double-click resets to auto-framing. Outputs render from this camera, so the view is also the OBS/PNG framing. A moved view is saved per avatar (`camera.isCustom` in the avatar profile) and restored on load.

### 2.3 Expression Radial Wheel & Hand Gesture Strip (`Tab` or Dock Button)

Inspired by VRChat / VRC Avatar Viewer's intuitive radial menu:
- **Center Ring**: `Reset All` / `Close` / `Costumes` / `Expressions` / `Advanced FX`.
- **Bottom Hand Gesture Strip**: Left & Right quick-toggle icons (`Neutral`, `Fist`, `Open`, `Point`, `Peace`, `Rock`, `FingerGun`, `ThumbsUp`) + keyboard hotkey badges (`1`–`8`).
- Supports both **VRM Expressions** (auto-populated from VRM0/1 clips) and **VRChat Avatars 3.0** toggles/menus from `.avatrack`.

### 2.4 Thumbnail / Photo Studio Mode

Clicking `[Photo]` switches the bottom dock into **Photo Studio Bar**:
- **Pose Source**: `[Freeze Live Tracking]` or `[Pose Preset: Wave / Peace / Portrait / Idle]`
- **Expression Override**: Pick any expression + adjust blend weight slider
- **Studio Lighting**: `Key Light` intensity/angle, `Rim Light` color/intensity, `Ambient`
- **Camera**: `FOV (10°–60°)` slider, `Save View` / `Restore View`, `Rule of Thirds Grid` toggle
- **Export**: `[Save Transparent PNG (1080p)]` / `[Save 4K PNG]` — saves directly with a clean alpha channel for YouTube/Twitch thumbnails.

---

## 3. Simple vs. Advanced Disclosure Matrix

| Feature Area | Simple Mode (Default) | Advanced Mode |
| :--- | :--- | :--- |
| **Avatar Setup** | File picker + Recent cards + Auto-detected face badge | Shader/PhysBone summary, Bone mapping override, Parameter Debug overlay |
| **Camera / Webcam** | Device dropdown + `720p 30fps` recommended badge + `[Start]` | Resolution (`480p`/`720p`/`1080p`), FPS (`30`/`60`), Distance slider (`40–150 cm`), GPU/CPU inference toggle, Pose model (`Lite`/`Standard`) |
| **iFacialMocap** | Local IP display (`192.168.x.x:49983`) + `[Connect]` | Custom UDP port, connection packet rate & latency monitor |
| **Calibration** | Single `[1-Click Calibrate]` button (3s countdown) | Separate Body Neutral, Neutral Face (1s), and Expression Range (10s) captures + Clear button |
| **Body Motion** | Style (`Normal` / `Dynamic` / `Flat`) + Responsiveness (`Snappy` / `Smooth`) | Mirror toggle, Z-depth forward/back toggle, custom One-Euro `minCutoff` & `beta` sliders |
| **Face Range** | Auto-tuned defaults | Per-group Min/Max range sliders (`Eyelids`, `Gaze`, `Brows`, `Cheeks`, `Mouth Open`, `Mouth Lateral`), Mirror eyes toggle |
| **Lip Sync** | Mic dropdown + On/Off toggle | Sensitivity threshold, Smoothness, Viseme gain curve |
| **Outputs** | `[Start Spout2 (OBS)]`, `[Start Virtual Cam]`, `[Desktop Overlay]` | Resolution (`1080p`/`1440p`/`4K`), Transparent vs Chroma-Key color, Overlay click-through hotkey, VMC/OSC ports |

---

## 4. UI Toolkit Styling & Theme Tokens

Two USS theme sheets swap cleanly at runtime via root class `.theme-dark` (default) or `.theme-light`:

| Token | Dark Studio (Default) | Light Workspace |
| :--- | :--- | :--- |
| `--bg-viewport` | `#12151C` | `#E7EBF2` |
| `--bg-surface` (cards, bar, toasts — opaque) | `#1A1F2B` | `#FFFFFF` |
| `--bg-hover` (fields, hover, secondary buttons) | `#262D3D` | `#EEF1F6` |
| `--border-subtle` | `rgba(255, 255, 255, 0.08)` | `rgba(15, 23, 42, 0.08)` |
| `--border-strong` (surface outlines) | `rgba(255, 255, 255, 0.14)` | `rgba(15, 23, 42, 0.16)` |
| `--text-primary` | `#F1F5F9` | `#0F172A` |
| `--text-muted` | `#94A3B8` | `#64748B` |
| `--accent-primary` | `#3B82F6` (Studio Blue) | `#2563EB` |
| `--accent-live` | `#22C55E` (Live Green) | `#16A34A` |
| `--accent-warn` | `#F59E0B` | `#D97706` |

Surfaces are fully opaque: translucent panels let the avatar smear through them, and UI Toolkit has no backdrop blur.

--- | :--- | :--- |
| `--bg-viewport` | `#12151C` | `#E7EBF2` |
| `--bg-panel` | `rgba(24, 28, 38, 0.92)` | `rgba(255, 255, 255, 0.94)` |
| `--bg-card` | `#1F2533` | `#F4F6FA` |
| `--border-subtle` | `rgba(255, 255, 255, 0.08)` | `rgba(15, 23, 42, 0.10)` |
| `--text-primary` | `#F1F5F9` | `#0F172A` |
| `--text-muted` | `#94A3B8` | `#64748B` |
| `--accent-primary` | `#3B82F6` (Studio Blue) | `#2563EB` |
| `--accent-active` | `#22C55E` (Live Green) | `#16A34A` |
| `--accent-warn` | `#F59E0B` | `#D97706` |

---

## 5. Essential Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Space` | Toggle **Away Mode** (blends smoothly to idle pose) |
| `Ctrl + K` | Trigger **1-Click Quick Recenter / Calibrate** |
| `Tab` | Open / Close **Expression Radial Wheel** (planned) |
| `Esc` | Close the open card |
| `Ctrl + O` | Open avatar file |
| Double-click viewport | Reset view to auto-framing |
| `F9` | Toggle **UI Hide / Zen Mode** |
| `Alt + O` | Toggle **Overlay Click-Through** (when in Desktop Overlay mode) |
| `Ctrl + S` | Save current **Camera View** & **Avatar Profile** |
| `Ctrl + P` | Capture **Transparent PNG Screenshot** (in Photo Studio or Live) |
