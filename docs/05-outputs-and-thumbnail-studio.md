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
| **Transparent desktop overlay** | Planned | Borderless always-on-top window with `Alt + O` click-through |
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

---

## 3. Thumbnail / Photo Studio Mode — planned

Not built yet. Available today: transparent PNG up to 4K, a saved view per avatar, and the lighting presets in the Look card ([10](10-face-modes-and-look.md#look)). The rest of this section is the design.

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
