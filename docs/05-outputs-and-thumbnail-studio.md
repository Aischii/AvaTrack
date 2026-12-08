# 05 — Outputs, Streaming & Thumbnail Studio

## 1. Dual-Camera Alpha-Preserving Pipeline

Every streaming output in AvaTrack renders from a dedicated **Capture Camera** rather than the main application window:

- **Layer Separation**:
  - `Avatar` layer (+ `StudioProps` layer) -> visible to both **Capture Camera** and **Studio Viewport Camera**.
  - `Gizmos` / `Guides` / `RuleOfThirds` / `CameraPreview` -> visible **only** to the **Studio Viewport Camera**.
  - **UI Toolkit** (`UIDocument`) renders only to the screen overlay, never into the Capture `RenderTexture`.
- **Clean Alpha Channel**:
  - Capture Camera clears with `CameraClearFlags.SolidColor` and `Color(0, 0, 0, 0)`.
  - Uses `RenderTextureFormat.ARGB32` (with sRGB read/write enabled) so semi-transparent hair strands, eye highlights, and toon outlines preserve clean alpha without dark edge halos.

---

## 2. Streaming Output Modes

| Output | Mechanism | Target Apps | Notes |
| :--- | :--- | :--- | :--- |
| **Spout2 (Primary OBS Output)** | `keijiro/KlakSpout` `SpoutSender` | OBS Studio (`obs-spout2-plugin`), Streamlabs, VSeeFace | Zero-copy GPU sharing at 60fps (`1080p` / `1440p` / `4K`), transparent alpha supported. **Requires Direct3D 11**. |
| **Virtual Webcam** | `UnityCapture` (or MediaFoundation virtual cam) | Discord, Zoom, Google Meet, Browser calls | Exposes a standard selectable camera device (`AvaTrack Virtual Camera`). Composites over user's chosen background color/gradient if target app lacks alpha support. |
| **Transparent Desktop Overlay** | Win32 `WS_EX_LAYERED` + `DwmExtendFrameIntoClientArea` + `WS_EX_TOPMOST` | Desktop / Window Capture | Makes the app background transparent on Windows desktop; `Alt + O` toggles `WS_EX_TRANSPARENT` click-through so mouse clicks pass through to games/apps behind the avatar. |
| **Chroma-Key / Solid / Studio Backdrop** | Studio Viewport Camera clear color / skybox | OBS Window Capture / Virtual Cam | One-click presets: `Transparent`, `OBS Green (#00FF00)`, `OBS Blue (#0000FF)`, `Studio Soft Gray`, `Custom Hex`. |
| **VMC / VRChat OSC (Optional)** | `uOSC` sender/receiver | XR Animator, VSeeFace, external OSC tools | Disabled by default in Simple Mode; available under Advanced -> Interop (`39539` VMC / `9000` OSC). |

---

## 3. Thumbnail / Photo Studio Mode

Designed so creators can produce clean **YouTube/Twitch thumbnails** directly inside AvaTrack without opening Blender or Unity Editor:

1. **Freeze / Pose Control**:
   - **Freeze Live Frame**: Captures your current tracked pose + expression at the exact moment you press `Freeze` (or on a `3s` / `5s` timer).
   - **Built-in Pose Presets**: `Neutral Stand`, `Wave`, `Peace Sign`, `Thinking`, `Portrait Lean`, `Hands on Hips`.
2. **Expression & Eye Gaze Override**:
   - Dial in smile/wink/blush weights and optionally lock eyes to **Look At Camera** (`Gaze Target = Main Capture Camera`).
3. **3-Point Studio Lighting Rig**:
   - **Key Light** (intensity, warm/cool color temp, azimuth/elevation).
   - **Fill Light** (soft shadow lift).
   - **Rim Light** (accent color + intensity to make the character pop off dark/bright YouTube thumbnails).
4. **Camera Framing**:
   - `FOV` slider (`10°` telephoto portrait look to `50°` dynamic wide shot), pan/orbit/zoom, `Rule of Thirds` guide overlay (excluded from PNG output), and **Save / Restore Camera View**.
5. **High-Res PNG Export**:
   - Off-screen Capture Camera renders at **`1920x1080`**, **`2560x1440`**, or **`3840x2160` (4K)** with `MSAA 4x/8x` and writes a lossless **RGBA PNG** directly to `Pictures/AvaTrack/` (plus optional "Copy to Clipboard" button).
