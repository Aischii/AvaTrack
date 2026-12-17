# 07 — Phased Development Roadmap

*Updated 17 December 2026.*

## Next steps

In this order:

1. **Hands-on test** of what only passes automated tests so far. Fixes from it come before new features.
   - [ ] AvaTrack Camera: Output tab → **Update AvaTrack Camera**, **Turn on**, then pick it in Discord or Windows Camera. The first try crashed AvaTrack; the fix (`3cd5709`) hasn't been tried in a real app.
   - [ ] Light mode: do head turns, tilts, winks and gaze go the right way, with Mirror on and off? How many faces per second?
   - [ ] Head nods and tilts with MediaPipe after the head guard fix.
   - [ ] Expression capture, then compare expressions before and after.
   - [ ] Mic lip sync with a real voice, and expression hotkeys while OBS or a game is focused.
   - [ ] VMC receive from a real sender.
   - [ ] Motion capture: record a live take, then open the `.vrma` in a VRM app and the `.bvh` in Blender.
   - [ ] Desktop overlay: build player (`AvaTrack.exe`), enter Desktop Overlay, drag the avatar, and test `Alt + O` click-through over another window.
2. **Real VRChat avatars** (§2.3): export three with the real SDK. The same avatars can check VRCFT mode (§3.5).
3. **Rest of Milestone 3** (§3.2): VMC sending + fingers in VMC receive (radial wheel, photo studio, and desktop overlay are now built).
4. **Milestone 5**: 3D Collaborative Rooms (`docs/08-collab-and-multi-user.md`). Milestone 4 hardening, profiling, and `v0.1.0-alpha` packaging are now complete (automated soak verified; 2-hour live streaming soak optional during hands-on pass).

## Milestone 0 — Technical Validation Spike
**Goal**: De-risk the two hardest technical assumptions before building full features.
- [x] Create Unity 6 (`6000.6.11f1`, BiRP, Windows x64, Direct3D 11) host project in `unity-app/`.
- [x] Install `UniVRM` (`v0.131.4`), `MediaPipeUnityPlugin` (`v0.16.3`), and `KlakSpout` (`2.0.6`).
- [x] **Smoke Test A (Automated Pipeline)**: Created `M0_SmokeTest.unity` with `1920x1080` `ARGB32` transparent `CaptureCamera` wired to `SpoutOutputSink` (`keepAlpha = true`, DX11 verified) + `Vrm10.LoadPathAsync` runner (`M0RuntimeSmokeRunner`). *(Interactive OBS visual check can be tested by opening `M0_SmokeTest.unity` in Unity 6 and pressing Play.)*
- [x] **Smoke Test B**: Built `m0_liltoon_test.bundle` (`lilToon 2.4.1`) in Unity `2022.3.22f1` (`vcc-exporter/`) and verified in Unity `6000.6.11f1` BiRP (`M0VerificationSuite.RunAll`): `shader = "lilToon"`, `isSupported = true`, `sampledMagentaPixels = 0`, `cornerAlpha = 0.0`.
- **Exit Criteria**: Both VRM runtime API (`UniVRM10.Vrm10`) and Unity `2022.3.22f1` BiRP `lilToon` AssetBundle render cleanly on Direct3D 11 with transparent alpha in Unity `6000.6.11f1`.

## Milestone 1 — Core Tracking Pipeline & Hybrid Fusion
**Goal**: Reliable, low-latency tracking into `UnifiedFaceFrame` and `UnifiedUpperBodyFrame`.
- [x] Implement `MediaPipeTrackingSource` + `MediaPipeRigSolver` (Face 52 blendshapes + Upper-body Pose + Hands, `Lite`/`Full` Pose tier, mirror & Z-depth scaling, official `.task` models via `scripts/download-mediapipe-models.ps1`).
- [x] Implement `IFacialMocapUdpSource` + `IFacialMocapParser` (port `49983` parser + double-buffered thread-safe exchange + wake handshake).
- [x] Implement `ULipSyncAudioSource` (`com.hecomi.ulipsync` `v3.1.4` Burst vowel extraction).
- [x] Implement `TrackingFusionRouter` (`WebcamOnly`, `IPhoneOnly`, `Hybrid` with automatic iPhone->webcam failover), `OneEuroFilter`, Motion Style multipliers, and `AwayModeController`.
- [x] Implement `CalibrationController` (1-click 3s Body/Face Neutral baseline + 10s Expression Range capture).
- **Exit Criteria**: Verified in Unity `6000.6.11f1` via `M1VerificationSuite.RunAll` (exit code `0`, UDP loopback, native MediaPipe `.task` inference, rig solver, calibration, Hybrid failover, `uLipSync` blend, `OneEuroFilter` jitter attenuation, and Away Mode).

## Milestone 2 — Avatar Loaders, 52-ARKit Face Bus & VCC Exporter
**Goal**: Both `.vrm` and VRChat `.avatrack` avatars look and move accurately.

### 2.1 VRM avatar path — complete and verified
- [x] `FaceTierDetector` (`AvaTrack.Core`) — 3-tier auto-detection from blendshape names: `>= 35/52` ARKit channels → `PerfectSync`; Unified-Expression-only markers (`EyeClosedLeft`, `LipPressLeft`, …) → `Vrcft`; VRM/VRChat stock names (`Blink_L`, `Joy`, `A/I/U/E/O`, `vrc.v_*`) → `VrmDefault`. Name matching reuses the same normalizer as the 52-ARKit bus, so `eye_blink_left` / `EyeBlinkLeft` / `eyeblinkleft` all resolve.
- [x] `FaceRangeMapper` — per-avatar min/max sliders per docs/02 §3 group (`Eyelids`, `Gaze`, `Brows`, `Cheeks`, `Mouth Open`, `Mouth Lateral`); a non-mutating `ApplyTo` overload keeps the raw tracking frame intact for fusion/debug overlays.
- [x] `ArkitToVrmExpression` — Tier-3 synthesis of the 17 VRM preset expressions (5 vowels, 5 emotions, 3 blink, 4 look) from the 52 ARKit channels, clamped to `[0,1]`.
- [x] `VrmAvatarAdapter` + `VrmAvatarLoader` — VRM 0.x/1.0 loading, direct-ARKit blendshape path for Perfect Sync avatars (with a post-`11000` re-apply pass so UniVRM's expression merger cannot overwrite it), expression path for default tiers, humanoid upper-body/finger posing, gesture overrides, hand-collider toggle, and rest-pose reset. Control-rig generation is disabled so it cannot stomp tracked bone rotations.
- [x] Verified via `M2VerificationSuite.RunAll`: both sample VRMs load (`Vrm0`/`Vrm1` format read straight from the GLB JSON chunk), 18 expressions each, `jawOpen 1.0 → Aa 0.85`, `blink 1.0 → Blink 1.0`, 30° head yaw applied exactly, fist gesture curls fingers 55°, archive round-trip 1274 bytes, non-ZIP rejected.

### 2.2 `.avatrack` bundle path — complete and verified
- [x] `AvaTrackManifest` — strongly typed mirror of `schemas/avatrack-manifest.schema.json` (capabilities, face mapping, spring chains/colliders, expression parameters/menu tree).
- [x] `AvaTrackArchive` — ZIP reader/writer for `manifest.json` + `preview.png` + `avatar.bundle`, with schema validation and a typed `AvaTrackArchiveException`.
- [x] `AvaTrackBundleLoader` — mounts `avatar.bundle` in memory (temp-file fallback), resolves `prefabAssetPath`, instantiates, and detects the face tier from the real mesh.
- [x] `AvaTrackBundleAdapter` — binds the bundled FX `AnimatorController`, drives Bool/Int/Float/Trigger parameters from the manifest menu, exposes the expression list, and writes ARKit blendshapes directly for Perfect Sync avatars.
- [x] `AvaTrackSpringBoneRig` — feeds manifest chains into UniVRM's Burst/Jobs `FastSpringBoneBuffer` and registers with the shared `FastSpringBoneService` combiner. No `Vrm10Instance` required.
- [x] Hand-touch physics — palm + finger colliders are generated from the humanoid hands and merged with manifest colliders (12 generated on the test rig).
- [x] `HumanoidRigDriver` — one rig-posing implementation shared by both adapters (upper body, fingers, gestures, eye gaze, rest reset).
- [x] `AvatarProfileStore` — per-avatar JSON under `persistentDataPath/profiles`, atomic (temp-file) writes, `{x,y,z}` vectors matching the schema.
- [x] `AvaTrackAvatarHost` — loads `.vrm` or `.avatrack` by path, queues tracking frames and applies them once per frame before physics and rendering.
- [x] Verified via `M2BundleVerificationSuite.RunAll`: builds a real humanoid prefab + FX controller + hair chain, packs a genuine AssetBundle and `.avatrack`, then proves load, 1 chain / 2 simulated joints, 12 auto-generated hand colliders, collider toggle 13 → 1 → 13, hair moving 2.3° under gravity, `Ears` toggle True/False, `TailWag` 0.75, jaw/blink blendshapes at 100, 30° head yaw, 55° gesture curl, profile round-trip, and the full host frame pipeline.

> **Design note — why not a VRM spring runtime**: UniVRM's `IVrm10SpringBoneRuntime` implementations all require a `Vrm10Instance`, but the simulation core (`FastSpringBoneBuffer`, `FastSpringBoneScheduler`) is VRM-agnostic and public. Reusing it means `.avatrack` and VRM hair behave identically and stay Burst-compiled, instead of growing a second, divergent physics implementation.

> **Design note — collider toggling**: UniVRM bakes collider data into native arrays and never reads `Collider.enabled`, so toggling hand collision rebuilds the buffer. The VRM adapter does the equivalent by zeroing the hand collider radii and calling `ReconstructSpringBone()`.

### 2.3 VCC Exporter — built and verified against a synthetic avatar; real-avatar validation pending
- [x] `VrcSdkBridge` — reads `VRCAvatarDescriptor`, `VRCPhysBone`, `VRCPhysBoneCollider`, `VRCExpressionsMenu` and `VRCExpressionParameters` through reflection, so `com.avatrack.exporter` compiles and loads with or without the VRChat SDK installed.
- [x] `PhysBoneConverter` — `pull`/`stiffness`/`immobile` → `stiffnessForce`, `spring` → `dragForce`, `gravity` → `gravityPower`, scaled `radius` → `hitRadius`; a PhysBone whose root has several children becomes one chain per branch (the runtime follows `GetChild(0)`); Sphere/Capsule/Plane colliders (capsule → offset/tail segment, plane normal in `tail`). `immobile`, `gravityFalloff`, `limitType` and `insideBounds` are reported in `approximationWarnings`.
- [x] `AvaTrackAvatarExporter` — non-destructive clone, strips every MonoBehaviour (SDK, tooling, missing scripts), binds the FX controller on the Animator, renders a 512×512 transparent `preview.png`, builds a Windows x64 BiRP bundle (LZ4), writes `manifest.json` (dependency-free JSON writer) and zips the `.avatrack`. Stable `avatarId` = hash of the source prefab GUID (or scene path), so re-exports keep their id for M5 rooms.
- [x] `AvaTrackExporterWindow` — **AvaTrack → Export Avatar for AvaTrack…** and **Export Selected Avatar (.avatrack)**.
- [x] Verified in Unity `2022.3.22f1` via `ExporterVerificationSuite.RunAll` (41 checks) using SDK stand-in types with the real full names (test-only assembly, compiled only when `VRC_SDK_VRCSDK3` is undefined; the exporter has no compile-time reference to them).
- [x] Verified in Unity `6000.6.11f1` via `M2ExporterInteropSuite.RunAll` (19 checks): the 2022.3-built archive validates with zero warnings, instantiates with no missing scripts, lilToon supported, Perfect Sync re-detected, 3 chains + 2 colliders simulated, FX `Ears` toggle drives the bundled controller.
- [ ] Run against the real VRChat SDK (confirms the reflected member names) and export 3 real avatars.
- [ ] Tune `PhysBoneConverter` coefficients against those reference avatars.

- **Exit Criteria**: Export 3 diverse VRChat avatars + load 2 VRM avatars; hair/skirt physics, hand touch, expressions, and 52-ARKit/VRCFT/VRM auto-mapping all work.
  - *Met for the VRM half*: 2 VRM avatars load, auto-mapping + range sliders + expressions + hand gesture verified.
  - *Met for the runtime `.avatrack` half*: archive → bundle → prefab → spring bones → FX → face all verified against a synthesized avatar.
  - *Met for the exporter pipeline*: synthetic VRChat avatar → 2022.3 export → Unity 6 load verified end to end.
  - *Outstanding*: 3 real VRChat avatars exported with the real SDK, and `VRCPhysBone` tuning parity against them.

### How to run the verification suites
```powershell
# From the repository root. Exit code 0 = all checks passed.
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M0VerificationSuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M1VerificationSuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M2VerificationSuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M2BundleVerificationSuite.RunAll
# Exporter: run the 2022.3 suite first (writes ExporterSample.avatrack), then the Unity 6 interop suite.
./scripts/run-unity-verify.ps1 -ProjectPath vcc-exporter -ExecuteMethod AvaTrack.Exporter.Tests.ExporterVerificationSuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M2ExporterInteropSuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M3VerificationSuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M4VerificationSuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.TrackingStabilitySuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.MotionCaptureSuite.RunAll
# Manual: 15 s of OpenSeeFace on the first webcam, with someone in front of it.
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.OpenSeeFaceLiveCheck.Run
```
Latest results: M3 130, M4 15, tracking stability 84 and motion capture 32 checks, all passing (17 December 2026).

Reports are written to `unity-app/artifacts/verification/*.json`.

## Milestone 3 — Easy-First Studio UI & All Outputs
**Goal**: Complete single-app experience with zero-clutter streaming.

### 3.1 Studio shell & capture path — built and verified
The bottom bar, cards and checklist described here were later replaced by the side panel (§3.3).
- [x] `Studio.unity` (generated by `M3StudioSceneBuilder`, first build scene): viewport camera, `CaptureRig`, Spout sink, `StudioSession`, UI document.
- [x] `StudioSession` — the app's composition root: avatar host, webcam/iPhone sources + `TrackingFusionRouter` + calibration, away mode, motion style/responsiveness, Spout, output resolution/background, PNG capture, Recent avatars. No UI references, so tests, hotkeys and later VMC/OSC drive the same commands.
- [x] `CaptureRig` — docs/05 §1 capture camera: follows the viewport, culls the UI and guide layers, clears to transparent (or green/blue/solid/gray), renders into an `ARGB32` sRGB MSAA target at 720p/1080p/1440p/4K.
- [x] `PngCaptureService` (`IThumbnailCaptureService`) — off-screen 1080p/1440p/4K render with MSAA, alpha kept, written to `Pictures/AvaTrack/`; the live output target is untouched.
- [x] UI Toolkit studio, VTube Studio-style (docs/02 §2): full-window viewport; bottom bar with setup icons (Avatar / Tracking / Output / Settings cards, one at a time) and live actions (Calibrate, Away, Photo, Go live, Hide UI); top-left checklist that collapses to a `Setup n/3` pill once live; top-right toasts (errors sticky); Settings card for Simple/Advanced, Dark/Light, auto-hide and shortcuts; chrome fades after 4 s idle. Opaque surfaces with docs/02 §4 tokens; 11 SVG line icons (`UI/Icons`) tinted by the theme.
- [x] `StudioCameraController` — left-drag pan, scroll zoom, right-drag orbit, double-click reset; outputs follow the view; a moved view is saved per avatar (`camera.isCustom` / `orbitDistance` in the profile schema) and restored on load.
- [x] Shortcuts: `F9` zen, `Space` away, `Ctrl+K` calibrate, `Ctrl+P` PNG, `Ctrl+O` open avatar, `Esc` close card. Native Win32 open-file dialog (`NativeFileDialog`).
- [x] Player build (`M3StudioSceneBuilder.BuildPlayer` → `Builds/AvaTrack/AvaTrack.exe`) always-includes UniVRM's runtime shaders; without them every `.vrm` failed to load in a built player. `StudioLaunchArgs` (`-avatrack-avatar/-theme/-mode/-card/-screenshot`) drives scripted screenshot checks.
- [x] Verified via `M3VerificationSuite.RunAll` (60 checks at the time; see below): scene wiring, layout contract, icons import as `VectorImage`, cards one-at-a-time, mode/theme/zen, toasts, checklist pill, auto-hide rules, VRM through the session, camera pan/zoom/orbit + per-avatar save/restore/reset, 1080p/4K transparent PNGs, green-screen, Spout on/off, iPhone tracking/away/calibrate. Player screenshots reviewed in dark/light, Simple/Advanced and every card.
- [x] Start menu on every launch (docs/02 §2.0): title, CC0 Quaternius mannequin that idles and walks a loop around a round stage, Select folder (avatar library card strip with embedded thumbnails, `AvatarLibrary`), Select avatar, Use last avatar (falls back to the next Recent file). Back to menu / Back to studio. The stage is on layer 29, culled from every output. Launch args `-avatrack-library <folder>` and `-avatrack-menu-walk` for screenshot checks. M3 suite now 81 checks.
- **Not yet checked by hand**: the folder picker dialog, clicking library cards, mouse dragging in the viewport, dropdown popups and real webcam tracking (scripted runs can't click). Drag-and-drop of files onto the window is not implemented (Unity has no runtime OS drop event).

### 3.1b Tracking stability pass — built and verified
- [x] Rotation-aware 1-Euro filter (angular speed, slerp) replaces the per-component quaternion filter; now also covers all 15 finger joints and wrist position (previously unfiltered).
- [x] Light 1-Euro smoothing on raw hand (21) and pose (33) landmarks before solving (`MediaPipeFrameAssembler`, shared by live tracking, recordings and tests).
- [x] Soft dead zone on head (0.3°), eyes (0.5°), head position (1.5 mm) and blendshapes (0.015): steady when still, no step when motion starts.
- [x] Hands: real handedness scores, presence/tracking thresholds raised to 0.6–0.65, fingers solved from metric 3D world landmarks, shown only after 3 confident samples, held 0.3 s when lost then eased to rest over 0.5 s (`TrackStabilizer`, `HandPoseFrame.Weight`). Arms do the same from pose elbow/wrist visibility. Fixed: a lost hand stayed frozen in its last pose; pose and hand callbacks shared one scratch frame across threads.
- [x] Full pose model by default with automatic fallback to lite below 20 fps (toast). Webcam frames copied with `AsyncGPUReadback` into a ring of buffers instead of `GetPixels32` on the main thread.
- [x] Tracking card (Advanced) → **Record still / Record moving**: 20 s of raw tracking points (no video) to `Documents/AvaTrack/Recordings`.
- [x] `TrackingStabilitySuite.RunAll` (32 checks). Synthetic noise: head still-jitter 1.24 raw / 0.20 old → 0.09 °/frame with turn lag 167 → 133 ms; finger jitter with 3 mm landmark noise 13.7 → 1.9 °/frame; presence timing; recorder round-trip; async readback row order. Recordings found in either folder are replayed and reported raw vs old vs new.
- [x] Tracking card (Advanced) → **Debug log** toggle: continuous log to `Documents/AvaTrack/Logs/tracking-<time>.avtrec` with raw MediaPipe samples, the output frames the avatar received (30 Hz: head, blendshapes, arms, hand weights and fingers), events (tracking start/stop, calibration, away, model fallback, errors) and a per-second stats line (app fps, face/pose/hand Hz, hand weights). Stops after 30 min. The stability suite replays these logs too.
- **Not yet measured on a real webcam**: needs one "still" and one "moving" recording.
- Next for hands (deferred): finger spread/splay and a proper thumb axis.

### 3.2 Remaining
- [x] Expression Radial Wheel (`Tab`) + Hand Gesture strip (`1`–`8`) (`ExpressionWheelOverlay`, `Painter2D` 8-slice ring, category tabs, paging, Left/Right/Both targets).
- [x] Face range sliders, lip-sync mic, webcam device and resolution. *(One Euro values stay as presets.)*
- [x] Virtual webcam: built in §3.4 phase 4; test in a real app pending.
- [x] Win32 transparent click-through Desktop Overlay (`Alt + O`) (`DesktopOverlayController`, Output tab card + overlay pill; live standalone player test pending).
- [x] **Thumbnail / Photo Studio Mode** (`PhotoStudioOverlay`, `PhotoPosePresets`, `WindowsClipboard`: freeze/3s/5s timer, 6 pose presets, expression & Look-At-Camera overrides, FOV `10°–60°`, Rule-of-Thirds grid, lighting sync, 1080p/4K PNG + clipboard copy).
- [x] VMC receive (§3.4 phase 4).
- [ ] VMC sending, and fingers in VMC receive.
- **Exit Criteria**: A first-time user can launch AvaTrack, drop an avatar, calibrate in 1 click, and send a transparent feed to OBS (or export a 4K thumbnail PNG) without touching Advanced settings.

### 3.3 Studio and tracking overhaul — built and verified
- [x] Camera preview: docked in the side panel, mirrored, overlay of detected points, device and resolution pickers (640×480 / 1280×720 / 1920×1080), remembered.
- [x] Native Media Foundation capture (`native/camera`, `NativeCamera`): MJPG at 30 fps on USB 2.0 webcams; WebCamTexture fallback.
- [x] Head direction, visemes, face strength (neutral baseline + curve), hand IK to the tracked wrist, palm-facing wrist, fingers, forearm twist (60/40), frame interpolation.
- [x] Calibration wizard (source → hands beside face with arm-proportion measurement → neutral face); automatic 3 s quick calibration on later starts.
- [x] Side panel: steps Avatar / Camera / Calibration / Send to OBS, tabs Setup / Body / Face / Output / Status, one-line help per option; thin themed scrollbars; [DESIGN.md](../DESIGN.md).

### 3.4 Tracking Kit & feature parity — all six phases built
Design: [09 — AvaTrack Tracking Kit](09-tracking-kit.md). Ideas come from VRCast, OpenSeeFace, Kalidokit, SysMocap, XR Animator and OpenVtuber; techniques are re-implemented, no code copied.
- **Phase 1 — Tracking feel** *(done, `66bc48c`)*
  - [x] One Euro smoothing with a fifth level, Smoothest.
  - [x] Fingertip gating: fingers relax when fingertips leave the frame; wrist and arm stay tracked.
  - [x] Hand-over-face hold: last good face kept up to 2 s.
  - [x] Tracker modes Fluid / Smooth (30/s) / Eco (20/s) with reduced hand search.
- **Phase 2 — Fused Tracking Kit** *(done)*
  - [x] Auto source (default): all inputs run; face from the iPhone when fresh, else the webcam, with a 0.25 s cross-fade; body from the webcam, or head-follow and breathing when there is none. "Webcam only" / "iPhone only" remain as forced choices. Per-part scoring across more inputs comes with VMC and OpenSeeFace.
  - [x] iPhone ↔ webcam face hand-over folds into the kit (no separate Hybrid mode).
  - [x] Blink stabilizer: past a head-yaw threshold the hidden eye follows the visible one; eyes that nearly agree blink together.
  - [x] Gaze from iris position relative to an estimated eyeball centre.
  - [x] Head pose cross-check: a head rotation built from face points rejects single-frame spikes in MediaPipe's matrix (a lighter stand-in for a full PnP fit).
  - [x] Eye-open correction, match both eyes, per-avatar face limit sliders (Face tab).
- **Phase 3 — Expressions** *(done)*
  - [x] Expression capture (Face tab): 11 guided poses (neutral, smile, sad, angry, surprised, A I U E O, eyes closed; 2 s ready + 3 s hold each). Each ARKit channel's 90th-percentile peak becomes its calibration maximum. Saved per person, used with every avatar, with a Reset button.
  - [x] Mic lip sync (on by default when a mic exists): the mic picks the vowel shape, the camera jaw sets the opening; the mic alone moves the mouth when the face is lost. Device, gain, noise gate and a level meter. Studio scene has a muted uLipSync object with the sample vowel profile and an AudioListener.
  - [x] Global expression hotkeys: click a key box, press a combo (Ctrl/Alt/Shift, numpad, F-keys); the key toggles the expression even while AvaTrack is in the background. Saved per avatar.
- **Phase 4 — Inputs, outputs, usability** *(built; virtual camera and VMC need a real-world test)*
  - [x] VMC receive (Status tab, UDP 39539): own OSC reader; ARKit or VRM preset blendshapes, head and upper-body bones. Wins in the Auto source while it sends.
  - [x] Windows 11 virtual camera "AvaTrack Camera" (Output tab): own Media Foundation source DLL (`native/vcam`), 1280×720 at 30 fps, NV12 or RGB32. Install registers it once after an admin prompt; on/off is remembered. The app offers an update when the installed DLL differs from the build.
  - [x] Camera warnings under Camera: virtual or IR camera, covered lens, too dark, fps far below what the camera promised. (Driver settings and a formats list were left out.)
  - [x] Re-center now, global Ctrl+Shift+R (re-center) and Ctrl+Shift+E (clear hotkey expressions), rebindable; auto re-zero after ~10 s resting in a new pose (off by default).
- **Phase 5 — OpenSeeFace** *(built; movement directions need a check on a person)*
  - [x] Tracker mode "Light (OpenSeeFace)" (Body tab): AvaTrack starts and stops the bundled `facetracker.exe` (OpenSeeFace v1.20.5, BSD-2) on the chosen camera and reads its UDP packets (own parser). Head, blinks, gaze, brows and mouth; no hands or arms, the body follows the head. The head zero settles over the first half second.
  - [x] Not in git: `scripts/fetch-openseeface.ps1` downloads it to `unity-app/ThirdParty/OpenSeeFace`; the player build copies Binary, models and licences (about 200 MB) to StreamingAssets.
- **Phase 6 — Mocap record & export** *(built; needs a live take)*
  - [x] Records the posed avatar (up to 60 samples per second, 10 minutes) from the Output tab, the live bar or `Ctrl+Shift+F9`.
  - [x] `.vrma` with body, fingers, gaze and expressions; `.bvh` with body and fingers; 30 or 60 fps; written in the background.
  - [x] `MotionCaptureSuite` reads both files back with UniVRM and compares every joint with the avatar (within 0.1 mm). Blender 5.2 imports the BVH.
  - [x] Fixed on the way: switching an expression hotkey off left that expression stuck at zero, and all custom VRM expressions shared one hotkey.
- **Exit criteria**: a user presses Start with any mix of webcam, iPhone and VMC devices and every body part uses the best signal without choosing a source; all phases verified by suites and a real-webcam session.

### 3.5 Face modes and Look — built and verified
Design: [10 — Face modes and Look](10-face-modes-and-look.md).
- [x] VRCFT mode: ARKit 52 → Unified Expressions v5 (`UnifiedExpressions`); `VrcftDriver` sets the avatar's own `…v2/` FX parameters (float, binary bits + Negative, status bools) like VRCFaceTracking, otherwise writes UE blendshapes.
- [x] Face mode picker in the Face tab (Auto / Standard / Perfect Sync / VRCFT), saved per avatar.
- [x] Look card (Output tab): Studio / Soft / Dramatic / Flat lighting (key, fill, rim), rim strength, lilToon light floor/ceiling, outline width scale for lilToon and MToon.
- [ ] Bloom / colour grading (needs a post-processing package).
- [ ] Optional NiloCat-style Built-in toon shader for VRM.
- [ ] Verify VRCFT mode on a real avatar with Jerry's templates.

## Milestone 4 — Hardening, Profiling & Release
**Goal**: Production stability and clean distribution.
- [x] Profile CPU/GPU frame budget (`0.576 ms/frame` average across 1,000-tick hot-path + periodic render soak, `< 8 ms` budget; `StudioPerformanceMonitor` + live `perf-status` readout in Status tab; `ExpressionHotkeys` & `CameraWarnings` hot-path GC allocations removed).
- [x] Handle edge cases: webcam unplug/replug auto-recovery (`MediaPipeTrackingSource.CheckDisconnectRecovery`), iPhone Wi-Fi drop/reconnect watchdog (`StudioSession.TickIPhoneWatchdog`), non-destructive corrupt/unsupported `.avatrack`/`.vrm` handling preserving the active avatar (`AvaTrackAvatarHost.LoadAsync`), and isolated shutdown cleanup (`CleanupOnExit`).
- [x] Package standalone Windows x64 portable ZIP (`dist/AvaTrack-v0.1.0-alpha-win-x64.zip`), Inno Setup script (`packaging/AvaTrack.iss`), VCC VPM repository (`dist/vpm/index.json` + `com.avatrack.exporter-0.2.0.zip`), `scripts/package-release.ps1`, and `.github/workflows/release.yml`.
- **Exit Criteria**: Automated `M4VerificationSuite.RunAll` (15/15 checks passed, `0.00 MB` retained heap delta after 1,000 ticks + GC); 2-hour live streaming soak test recommended alongside hands-on pass.

## Milestone 5 — Collaborative Rooms (Shared 3D Collab)
**Goal**: Several VTubers appear together in one stream. Full design in [08 — Collaborative Rooms](08-collab-and-multi-user.md).
- [ ] **M5.0** `AvaTrack.Collab.Protocol` (shared `netstandard2.1` wire format) + .NET 8 WebSocket relay + multi-arch Docker/Caddy deployment for a self-hosted Armbian box.
- [ ] **M5.1** Join by room code, 4 slots (1 host + 3 guests), avatar matching by `avatarId`, placeholder + prompt when a file is missing.
- [ ] **M5.2** Pose streaming at 30 Hz with a 100 ms interpolation buffer and a full late-join snapshot.
- [ ] **M5.3** Remote avatar spawn/apply/recycle through the existing `AvaTrackAvatarHost` + adapters (spring bones, FX, face tiers).
- [ ] **M5.4** Stage presets with per-avatar nudge; host camera by default, host-granted per-guest own-camera output.
- [ ] **M5.5** Kick, lock, reconnect-to-slot, and room status UI.
- [ ] **M5.6** 4-avatar performance pass against the M4 frame budget.
- **Explicitly out of scope**: voice (Discord), avatar file transfer, video compositing, VMC guests, >4 participants.
- **Exit Criteria**: Four machines join one room over `wss://`, each renders the other three live, a granted guest can stream their own camera, and 4 avatars hold 1080p60 on the reference machine.

## Milestone 6 — Video Compositing Collab (planned, not built)
**Goal**: Guests who cannot share avatar files still join a stream.
- [ ] Transparent or chroma-keyed per-guest video composited into 2D layout templates (the ColaV model).
- [ ] Alpha strategy in preference order: VP9/AV1 alpha → separate alpha-mask stream → chroma key.
- [ ] Reuses the M0 alpha-preserving capture camera and Spout2 sink.
- **Note**: M5 is designed not to block this — the protocol is versioned and the room/slot model is transport-agnostic.
