# 03 — Tracking & Calibration

How tracking works today. Design ideas and credits are in [09 — Tracking Kit](09-tracking-kit.md); how a face reaches an avatar is in [10 — Face Modes & Look](10-face-modes-and-look.md).

Every source ends up as the same two frames: `UnifiedFaceFrame` (52 ARKit values, head, eyes) and `UnifiedUpperBodyFrame` (spine to fingers).

## 1. Sources

Setup tab → **Tracking source**:

| Choice | Face | Body and hands |
| :--- | :--- | :--- |
| **Auto** (default, `Hybrid` in code) | VMC, else iPhone, else webcam | VMC, else webcam, else follows the head and breathes |
| **Webcam only** | Webcam | Webcam |
| **iPhone only** | iPhone | Follows the head and breathes |

- An iPhone frame counts as fresh for 0.15 s; VMC for 0.5 s.
- A change between the webcam and another source cross-fades over 0.25 s. A change between iPhone and VMC does not fade yet.
- When face and body both run, the face drives the head, and the neck takes about a third of the turn.
- The Status tab shows which face source is in use.

## 2. Webcam (MediaPipe)

- **Capture:** `NativeCamera` opens the webcam through Media Foundation and prefers MJPG, which USB 2.0 cameras need for 720p at 30 fps. If it can't open the camera or gets no frames within 3 s, Unity's `WebCamTexture` takes over. Sizes: 640 × 480, 1280 × 720 (default) and 1920 × 1080.
- **Models:** Face Landmarker (478 points, 52 blendshapes, head matrix), Pose Landmarker and Hand Landmarker, all on the CPU. Pose uses the full model and drops to lite if it stays below 20 fps.
- **Tracker mode** (Body tab):

  | Mode | Tracking rate | Notes |
  | :--- | :--- | :--- |
  | Fluid | Every camera frame | Most CPU |
  | Smooth (default) | Up to 30 per second | Looks for hands less often while none are visible |
  | Eco | Up to 20 per second | Same hand saving |
  | Light (OpenSeeFace) | Camera rate, as CPU allows | Face only, see §3 |

- **Face clean-up** (`FaceKit`):
  - Gaze comes partly from the iris position between the eye corners and lids.
  - When the head turns far, the hidden eye copies the visible eye's blink.
  - Eyes within 0.25 of each other blink together. Deliberate winks still pass.
  - A one-frame head jump over 15° that the face points don't confirm is rejected.
- **Hands:** fingers are solved from metric hand points. When fingertips leave the picture, the fingers relax and the wrist stays tracked. A hand in front of the face holds the last good face for up to 2 s. A lost hand is held 0.3 s, then eases to rest.
- **Arms:** solved from the body points, or from the hand position when the elbow is hidden. The calibration wizard measures arm proportions.

### Camera warnings

The Setup tab warns when the camera:
- looks like a virtual or infrared camera, judged by its name.
- shows an almost black picture (covered lens) or a very dark one.
- sends less than 60 % of the frame rate it promised.

## 3. Light mode (OpenSeeFace)

AvaTrack starts the bundled `facetracker.exe` on the chosen camera, reads its UDP packets on port 11573, and stops it with tracking. It gives the head, blinks, gaze, brows and mouth. There are no hands or arms, and the camera preview stays empty because OpenSeeFace owns the camera.

Starting takes about four seconds. The straight-ahead pose settles over the first 15 tracked frames.

## 4. iPhone (iFacialMocap)

The Status tab shows this PC's address and port 49983. Enter it in iFacialMocap on a phone on the same Wi-Fi. `IFacialMocapParser` accepts the `-`, `&` and `=` separators that different app versions use, and converts iOS angles to Unity.

## 5. VMC receive

Status tab → **Receive VMC** (on by default, port 39539, changeable). Works with the Auto source only.

| Message | Used for |
| :--- | :--- |
| `/VMC/Ext/Blend/Val` and `/Apply` | ARKit names one to one; VRM presets (`A`, `Blink_L`, `Joy`, …) spread onto matching ARKit shapes |
| `/VMC/Ext/Bone/Pos` | Head, neck, spine, chest, shoulders, upper and lower arms (rotation only) |

Finger and hand bones, the root position and VMC *sending* are not supported yet.

## 6. Microphone lip sync

On by default when a microphone exists (`LipSyncBlendMode.VowelBlend`):
- uLipSync estimates A, I, U, E and O. They shape the mouth, and the camera's jaw value sets how far it opens.
- Silence leaves the camera's mouth alone.
- If the face is lost while you talk, the last face is held and the mic moves the mouth.

The Face tab has the device, gain, noise gate and a level meter. It uses uLipSync's sample voice profile, not one trained on the user.

## 7. Calibration

| Step | Where | What it stores |
| :--- | :--- | :--- |
| **Calibration wizard** | Setup step 3 | Source, arm proportions (hands beside the face), neutral face and pose |
| **Quick calibrate** | `Ctrl+K`, and automatically when tracking starts | Neutral head, spine and face, averaged over 3 s |
| **Re-center** | Body tab, `Ctrl+Shift+R` | Neutral head and spine, at once |
| **Auto re-zero** | Body tab, off by default | Slowly moves the neutral head to a pose held for about 10 s |
| **Expression capture** | Face tab | How far each of your face shapes goes |

**Expression capture** asks for 11 poses: neutral, smile, sad, angry, surprised, A, I, U, E, O and eyes closed. Each has 2 s to get ready and 3 s to hold, about 55 s in all. The 90th percentile of each ARKit channel becomes its maximum, so your full smile reads 1.0. Channels that never pass 0.15 keep the full range. The result is saved per person and used with every avatar.

## 8. Smoothing and motion

**Responsiveness** sets a One Euro filter on every rotation and blendshape, steady when still and quick when moving:

| Preset | `minCutoff` | `beta` | Feel |
| :--- | :--- | :--- | :--- |
| Realtime | 2.5 | 0.80 | Closest to you, most jitter |
| Snappy (default) | 1.5 | 0.45 | Crisp |
| Smooth | 0.8 | 0.15 | Calm |
| Slow | 0.4 | 0.05 | Gentle |
| Smoothest | 0.25 | 0.02 | Calmest, most delay |

A small dead zone keeps the avatar still when you are: 0.3° for the head, 0.5° for the eyes, 1.5 mm for head position and 0.015 for blendshapes. Frames are interpolated between camera frames.

**Motion style:**

| Style | Torso | Forward and back |
| :--- | :--- | :--- |
| Normal | 1.0× | 1.0× |
| Dynamic | 1.25× | 1.15× |
| Flat | 0.85× | 0.25× |

**Head movement** (Body tab, 50–200 %, default 120 %) scales head turns, tilts and nods.

**Away mode** (`Space`) blends over 0.4 s to a breathing, blinking idle pose. Tracking keeps running.

## 9. Face limits and strength

- **Face strength** scales webcam expressions only.
- **Limits for this avatar** cap eyelids, eye movement, brows, mouth open and smile/mouth sides. They are saved per avatar.

## 10. Recordings and logs

Advanced mode, Status tab. Both save points and values only, never video:
- **Record still / Record moving:** 20 s of raw tracking points in `Documents/AvaTrack/Recordings`.
- **Debug log:** raw points, what the avatar received, and events, in `Documents/AvaTrack/Logs`. Stops after 30 minutes.

The stability suite replays both. They are test data. To export your motion for other apps, use [motion capture](05-outputs-and-thumbnail-studio.md#22-motion-capture).
