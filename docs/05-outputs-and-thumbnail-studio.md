# 05 — Outputs, Streaming & Thumbnail Studio

## 1. Capture camera

Every output comes from a separate capture camera (`CaptureRig`), not from the window:

- It follows the viewport camera, so the view you set is the framing your viewers get.
- It skips the UI, guide and start-menu layers.
- It renders into an `ARGB32` texture with anti-aliasing at 720p, 1080p, 1440p or 4K.
- It clears to transparent, or to green, blue, a solid colour or grey. Resolution and background are in the Output tab in Advanced mode.

---

## 2. Outputs

| Output | State | How it works |
| :--- | :--- | :--- |
| **Spout2 (OBS)** | Done | KlakSpout shares the texture on the GPU with transparency. Sender name "AvaTrack". Needs Direct3D 11 and the Spout2 plugin in OBS. |
| **Transparent PNG** | Done | `Ctrl + P` renders off-screen at the output size and saves to `Pictures/AvaTrack/`. |
| **AvaTrack Camera** | Built, not yet confirmed in an app | Windows 11 virtual webcam, see §2.1 |
| **Motion capture** | Built, not yet tried in a live session | Saves `.vrma` and `.bvh`, see §2.2 |
| **Transparent desktop overlay** | Built (`DesktopOverlayController`); borderless `WS_EX_TOPMOST` + `Alt + O` click-through needs live Windows player test | Borderless always-on-top transparent window with `Alt + O` click-through and avatar drag |
| **VMC / OSC sending** | Planned | AvaTrack receives VMC today ([03 §5](03-tracking-and-calibration.md#5-vmc-receive)) but doesn't send it |

### 2.1 AvaTrack Camera

A webcam for Discord, Zoom, Meet, Teams and browsers: 1280 × 720 at 30 fps.

1. Output tab → **Install AvaTrack Camera**. One Windows admin prompt copies the DLL to `%ProgramData%\AvaTrack` and registers it.
2. **Turn on**. The camera exists while AvaTrack runs, and the on/off choice is remembered.
3. Pick "AvaTrack Camera" in the other app.

- Video calls have no transparency. Pick a background in Advanced mode first.
- After an AvaTrack update the card may show **Update AvaTrack Camera**. It asks for admin again and briefly stops Windows' camera services to replace the file.
- **Uninstall** unregisters and removes the DLL.
- Other output sizes are stretched to 16:9.

If the camera doesn't start, the card shows Windows' error code. How the DLL works: [native/vcam](../native/vcam/README.md).

### 2.2 Motion capture

Output tab → **Record**, the red dot in the live bar, or `Ctrl + Shift + F9`. Tracking must be running. Stopping saves two files to `Documents/AvaTrack/Motion`, at 30 (default) or 60 frames per second:

| File | Contents | For |
| :--- | :--- | :--- |
| `.vrma` (VRM Animation 1.0) | Body, fingers, gaze, expressions | VRM viewers and apps, Unity with UniVRM |
| `.bvh` | Body and fingers | Blender, Maya, MotionBuilder and others |

- It records the avatar after every filter, so mirroring, calibration, motion style, away mode and expression hotkeys are all in the result.
- The skeleton is stored as a T-pose, so the motion fits other humanoid avatars. Avatars that rest in an A-pose are straightened first.
- The face is saved as the VRM presets (emotions, vowels, blinks), which every VRM avatar has. The 52 ARKit values are not saved.
- The hips stay in place, because tracking covers the upper body only.
- A recording stops and saves at 10 minutes, when another avatar loads, or when the app closes.
- BVH is in centimetres. In Blender's BVH import, set **Scale** to 0.01.

---

## 3. Thumbnail / Photo Studio Mode

Clicking `[Photo]` in the live bar opens **Photo Studio Mode** (`Ctrl + P` stays a quick snapshot anywhere):

1. **Freeze / Pose Control**:
   - **Freeze Live Frame**: Instant `[Freeze live]` or `3s` / `5s` countdown timer.
   - **Built-in Pose Presets**: `Neutral Stand`, `Wave`, `Peace Sign`, `Thinking`, `Portrait Lean`, `Hands on Hips`.
2. **Expression & Eye Gaze Override**:
   - Pick any expression + adjust blend strength (`0–100%`) and toggle **Look at camera** (`PhotoPosePresets.ApplyLookAtCamera`).
3. **Studio Lighting**:
   - `Look` preset (`Studio` / `Soft` / `Dramatic` / `Flat`) + `Rim light` intensity slider synced with `StudioLook`.
4. **Camera Framing**:
   - `FOV` slider (`10°–60°`), viewport pan/orbit/zoom, `Rule of thirds grid` guide overlay (culled from PNG output), and `[Save view]` / `[Reset view]`.
5. **High-Res PNG Export & Clipboard**:
   - `[Save 1080p PNG]`, `[Save 4K PNG]`, and `[Copy PNG]` (copies transparent RGBA PNG directly to the Windows clipboard via `WindowsClipboard`).
