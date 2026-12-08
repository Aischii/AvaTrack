# 03 — Tracking, Calibration & Unified 52-ARKit Face Bus

## 1. Tracking Source Modes

AvaTrack supports three first-class tracking topologies via `ITrackingFusionRouter`:

| Mode | Face & Eye Gaze | Upper Body & Hands | Audio Lip-Sync | Best For |
| :--- | :--- | :--- | :--- | :--- |
| **`WebcamOnly`** | MediaPipe Face Landmarker (52 ARKit blendshapes) | MediaPipe Pose + Hand Landmarkers | Optional `uLipSync` blend | Single-webcam setup, zero extra hardware |
| **`IPhoneOnly`** | iFacialMocap UDP (`49983`) 52 ARKit + Head + Gaze | Head-driven neck/chest micro-sway + Gesture hotkeys | Optional `uLipSync` blend | High-precision facial mocap for bust-up streaming |
| **`Hybrid`** | **iFacialMocap** (TrueDepth 52 ARKit + Gaze) | **Webcam MediaPipe** (Shoulders, Spine, Arms, Fingers) | Optional `uLipSync` blend | Maximum quality: iPhone face precision + webcam hand/body freedom |

---

## 2. Webcam Pipeline (`homuler/MediaPipeUnityPlugin`)

- **Tasks Used**:
  1. `FaceLandmarker` with `output_face_blendshapes = true` (outputs 52 ARKit-compatible scores `[0..1]`, plus facial transformation matrix for head rotation/position).
  2. `PoseLandmarker` (`Lite` or `Full/Standard` model selectable; default `Full` on GPU, `Lite` fallback on CPU). Extracts shoulders, elbows, wrists, hips, and torso lean.
  3. `HandLandmarker` (21 landmarks per hand -> mapped to 15 finger bone curl/spread angles per hand, avoiding unnatural twist via biomechanical clamp limits).
- **Camera Preview Widget**:
  - Toggleable `Show camera preview` (off by default to save privacy/GPU; renders lightweight wireframe face/shoulder skeleton overlay when disabled, matching the clean feedback style of *Avatar MoCap*).
- **Distance-to-Camera Scaling**:
  - User slider (`40 cm` – `150 cm`, default `80 cm`) scales Z-depth forward/backward reach so hand and head lean feel natural without clipping through the chest.

---

## 3. iFacialMocap UDP Protocol (`Port 49983`)

- **Connection Flow**:
  1. Display AvaTrack PC's local LAN IPv4 address + port `49983` directly in the UI.
  2. Send optional handshake wake packet (`iFacialMocap_sahuasouryya92108`) or listen passively on UDP `49983`.
- **Packet Format Parsing**:
  - Incoming ASCII/UTF-8 packets contain pipe-delimited (`|`) entries:
    - Blendshapes: `browInnerUp-0.25|eyeBlinkLeft-0.98|...` or `key=value` / `key&value` depending on iOS app version (parser normalizes `-`, `&`, and `=` separators, clamping `0..100` -> `0f..1f` or `0f..1f` directly).
    - Head & Eye transforms: `=head#rx,ry,rz,px,py,pz|rightEye#rx,ry,rz|leftEye#rx,ry,rz`.
- **Coordinate Conversion**:
  - Convert iOS right-handed Euler angles to Unity left-handed quaternion space, relative to the user's calibrated neutral head orientation.

---

## 4. Hybrid Tracking Fusion Rules

When `TrackingSourceMode.Hybrid` is active:
1. **Face Blendshapes & Eye Gaze**: 100% sourced from **iFacialMocap** (if packet age `< 150 ms`; otherwise gracefully falls back to MediaPipe face if webcam is running).
2. **Head Rotation**: Sourced from **iFacialMocap** by default (crisper yaw/pitch/roll), anchored smoothly onto the **MediaPipe Spine/Chest** chain so the head rotates naturally with torso lean.
3. **Torso, Arms, and Hands**: Sourced from **MediaPipe Pose + Hands**.
4. **Lip-Sync Blend (Optional)**: If mic `uLipSync` is enabled, user can pick **Tracking Only**, **Mic Priority**, or **Additive Blend** (e.g., `max(trackerJawOpen, micJawOpen)`).

---

## 5. Guided Calibration Flows

### 5.1 Quick 1-Click Calibration (3 Seconds)
- User looks comfortably at the camera/monitor with hands relaxed.
- Captures:
  - `NeutralHeadRotation` & `NeutralHeadPosition`
  - `NeutralSpinePitch/Roll` & shoulder width baseline
  - `NeutralFaceOffsets` (1-second average of resting eyelids, brows, and mouth)

### 5.2 Full Facial Expression Range Calibration (10 Seconds, Webcam Mode)
- Inspired by *Avatar MoCap*'s expression calibration:
  1. **Step A (1s)**: Capture neutral relaxed face.
  2. **Step B (10s)**: Guided prompt asks user to blink, open mouth wide, smile, frown, look left/right, and stick out tongue (if supported).
  3. Records observed `[minObserved, maxObserved]` per blendshape and normalizes webcam output `[minObserved..maxObserved] -> [0..1]`, solving weak smile/blink detection across different webcams and lighting.

---

## 6. Smoothing, Motion Styles & Away Mode

### 6.1 Adaptive One-Euro Filter
Each joint rotation and blendshape passes through a **One-Euro Filter** (`OneEuroFilter.cs`), which stays rock-steady when still (low `minCutoff`) and responds instantly during fast motion (higher `beta`):

| Responsiveness Preset | `minCutoff` (Hz) | `beta` | `dCutoff` (Hz) | Feel |
| :--- | :--- | :--- | :--- | :--- |
| **`Realtime`** | `2.5` | `0.80` | `1.0` | Virtually zero lag, tracks micro-twitches |
| **`Snappy`** (Default) | `1.5` | `0.45` | `1.0` | Crisp, expressive, low jitter |
| **`Smooth`** | `0.8` | `0.15` | `1.0` | Broadcast-smooth, hides webcam noise |
| **`Slow`** | `0.4` | `0.05` | `1.0` | Very gentle, cinematic drift |

### 6.2 Motion Style Presets
- **`Normal`**: `1.0x` torso/head scale, balanced shoulder follow.
- **`Dynamic`**: `1.25x` torso/head amplification for lively anime VTuber energy.
- **`Flat`**: Dampens Z-depth forward/back translation (`0.25x`) to keep bust-up framing locked in OBS.
- **`Custom`**: User-defined multipliers for head, torso lean, and Z-depth.

### 6.3 Away Mode (`Space`)
- Pressing **Away Mode** smoothly lerps (`0.4s` ease-out) from live tracking to a gentle **Idle Breathing Pose** (hands resting down, subtle chest breath + auto-blink every `3–5s`) without stopping the camera/iPhone connection. Pressing again resumes live tracking seamlessly.

---

## 7. Unified 52-ARKit Face Bus & 3-Tier Avatar Auto-Mapping

Internally, AvaTrack normalizes **every** face tracker into `UnifiedFaceFrame` (the canonical **52 ARKit blendshapes**). When an avatar loads, `IAvatarAdapter` inspects its meshes/expression clips and automatically chooses the best tier:

| Priority | Detected Avatar Standard | Detection Heuristic | Mapping Behavior |
| :--- | :--- | :--- | :--- |
| **Tier 1** | **Perfect Sync (52 ARKit)** | `>= 35` of the 52 ARKit blendshapes matched (case/underscore/CamelCase normalized, e.g. `eyeBlinkLeft`, `EyeBlinkLeft`, `eye_blink_left`). | Direct 1:1 mapping across all 52 channels + per-avatar min/max range sliders (`Eyelids`, `Gaze`, `Brows`, `Cheeks`, `Mouth Open`, `Mouth Lateral`). |
| **Tier 2** | **VRCFT (Unified Expressions)** | Unified Expressions parameters/blendshapes detected (e.g., `EyeClosedLeft`, `JawOpen`, `MouthSmileLeft`, `CheekPuff`). | Built-in translation table converts the 52 ARKit channels -> VRCFT Unified Expressions weights/parameters. |
| **Tier 3** | **VRM / VRChat Default** | Only standard VRM (`Blink_L`, `Blink_R`, `Joy`, `Angry`, `Sorrow`, `Fun`, `A/I/U/E/O`) or VRChat visemes (`vrc.v_aa`, `vrc.v_oh`, etc.) found. | Synthesizes VRM/VRChat expressions & 5-vowel visemes from ARKit channels (`jawOpen`+`mouthFunnel` -> `aa/oh`, `mouthSmile` -> `Joy`, `eyeBlink` -> `Blink_L/R`, etc.) + bone eye-look fallback. |
