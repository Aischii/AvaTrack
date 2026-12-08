# 02 — UI/UX Design (Easy-First Studio Interface)

## 1. UX Philosophy

Existing dual-app workflows (*Avatar MoCap* + *VRC Avatar Viewer*) overwhelm new users with nested technical settings across two windows. **AvaTrack** uses **Progressive Disclosure** built in **Unity UI Toolkit (UXML/USS)**:

- **Simple Mode (Default)**: A first-time user goes from launch to live in OBS in **under 60 seconds** using a visual **3-Step Setup Checklist** (`1. Load Avatar -> 2. Start Tracking & Calibrate -> 3. Output to OBS`).
- **Advanced Mode (1-Click Toggle)**: Unlocks per-part min/max blendshape sliders, One-Euro filter tuning, GPU/CPU inference toggles, camera FOV/lighting studio, and FX parameter debuggers.
- **Zero-Clutter Viewport**: Sidebars collapse cleanly, and streaming outputs (Spout2 / Virtual Webcam / Thumbnail PNG) **never** show UI chrome.

---

## 2. Screen & State Wireframes

### 2.1 Empty / First-Launch State

```text
+------------------------------------------------------------------------------+
| [AvaTrack]  Mode: [Simple v]  [Dark/Light]   Status: Ready      [? Guide] [_][X]|
+--------------------+---------------------------------------------------------+
| SETUP CHECKLIST    |                                                         |
|                    |                                                         |
| [1] Load Avatar    |                      ( \ _ / )                          |
|   No avatar loaded |                      (  ^.^  )                          |
|   [Select Avatar]  |                     /         \                         |
|                    |            Drop .vrm or .avatrack file here             |
| [2] Tracking       |          [ Open Avatar File ]   [ Recent (3) ]          |
|   Waiting...       |                                                         |
|   [Start Camera]   |                                                         |
|                    |                                                         |
| [3] Output         |                                                         |
|   Spout2: Off      |                                                         |
|   [Send to OBS]    |                                                         |
+--------------------+---------------------------------------------------------+
```

### 2.2 Main Studio Workspace (Active Tracking)

```text
+------------------------------------------------------------------------------+
| [AvaTrack]  Avatar: Hana.avatrack  |  Mode: [Simple | Advanced]  [Theme] [X] |
+---------------------+-----------------------------------+--------------------+
| << SETUP SIDEBAR    |         LIVE 3D VIEWPORT          | INSPECTOR DRAWER >>|
|                     |                                   | [Face][Body][Out]  |
| [v] 1. Avatar       |                                   |                    |
|   Hana_Winter       |            [3D Avatar]            | Face Source:       |
|   Detected:         |                                   |  (o) Hybrid        |
|   Perfect Sync (52) |                                   |  ( ) Webcam        |
|   [Change]          |                                   |  ( ) iPhone        |
|                     |                                   |                    |
| [v] 2. Tracking     |                                   | Motion Style:      |
|   Hybrid (iPhone +  |                                   |  [Normal|Dynamic|  |
|   Webcam Body/Hands)|                                   |   Flat|Custom]     |
|   [Calibrate 1-Click]                                   |                    |
|   [Away Mode]       |  +-----------------------------+  | Responsiveness:    |
|                     |  | [Camera] [Calib] [Express]  |  |  [Realtime|Snappy| |
| [ ] 3. Output       |  | [Photo]  [OBS]   [Settings] |  |   Smooth|Slow]     |
|   [x] Spout2 (OBS)  |  +-----------------------------+  |                    |
|   [ ] Virtual Cam   |      Floating Quick Dock          | [Open Range Sliders]|
+---------------------+-----------------------------------+--------------------+
```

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
| `Tab` | Open / Close **Expression Radial Wheel** |
| `F9` | Toggle **UI Hide / Zen Mode** |
| `Alt + O` | Toggle **Overlay Click-Through** (when in Desktop Overlay mode) |
| `Ctrl + S` | Save current **Camera View** & **Avatar Profile** |
| `Ctrl + P` | Capture **Transparent PNG Screenshot** (in Photo Studio or Live) |
