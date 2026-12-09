# 09 — AvaTrack Tracking Kit

The goal is one tracking system instead of a source picker. The user presses **Start**. Every connected input feeds one solver, and each body part uses the best signal it has right now. Roadmap: [07 §3.4](07-roadmap.md).

## Why a kit and not more trackers

The six projects we studied run on the same kinds of models:
- Five run on MediaPipe: VRCast, Kalidokit, SysMocap, XR Animator and OpenVtuber's front end.
- OpenSeeFace and OpenVtuber use their own landmark models.

Their quality differences come from **solving**: how landmarks become bones and blendshapes, and how a bad frame is caught. The kit therefore combines inputs and solving tricks rather than adding yet another detector.

## Inputs

| Input | Gives | Strength | Weakness |
|---|---|---|---|
| MediaPipe Face Landmarker | 478 points, 52 blendshapes, head matrix | Full face from a webcam | Weak eyes and brows; breaks when a hand covers the face |
| MediaPipe Pose + Hands | 33 body points, 2 × 21 hand points | Arms, hands, fingers | Fingers guessed at the frame edge; depth is rough |
| iPhone ARKit (iFacialMocap) | 52 blendshapes, head, eyes | Best face | Needs a phone and Wi-Fi |
| OpenSeeFace *(phase 5)* | 66 points, gaze, blink | Very light CPU; separate gaze model | Face only |
| VMC protocol *(phase 4)* | Bones and blendshapes | Any device: full-body trackers, other apps | Quality depends on the sender |

## Fusion

Every input publishes **per-channel samples**:
- Channels: head, eyes/gaze, blink, mouth, brows, cheeks, torso, left arm, right arm, left hand, right hand.
- Each sample carries a confidence (0–1) and a timestamp.

Each frame, for each channel:
1. Drop samples older than 0.3 s.
2. Score = confidence × source prior. Default priors:
   - Face channels: iPhone > MediaPipe > OpenSeeFace.
   - Gaze: OpenSeeFace > MediaPipe.
   - Body and hands: VMC trackers > MediaPipe.
3. Pick the best scorer. When the winner changes, cross-fade over 0.25 s so there is no pop.
4. If nothing is fresh, hold the last value, then ease to rest (existing `TrackStabilizer` behaviour).

Advanced settings can force a source per channel. Simple mode shows only "Start".

## Solving tricks

| Trick | From | What we do |
|---|---|---|
| One Euro filter, smoothing levels | VRCast, OpenSeeFace | Adaptive smoothing: steady when still, quick when moving. Five levels. *(done)* |
| Fingertip gating | VRCast | Fingertips at the frame edge give relaxed fingers; the wrist stays tracked. *(done)* |
| Hand-over-face hold | VRCast | A hand inside the face box freezes the face for up to 2 s. *(done)* |
| Tracker modes | VRCast | Fluid / Smooth / Eco inference caps; hand search only every third frame while no hand is visible. *(done)* |
| Blink stabilizer | Kalidokit | Past a head-yaw threshold, the far eye copies the near eye. Optional no-wink. |
| Eyeball-centre gaze | OpenVtuber | Estimate each eyeball centre from face geometry, then derive gaze from the iris-to-centre vector. Steadier than the look-blendshapes. |
| PnP head cross-check | OpenVtuber | Fit stable landmarks (eye corners, nose, mouth corners, chin) to a 3D face model with solvePnP. Blend with MediaPipe's matrix, weighted by agreement. |
| Per-user expression training | OpenSeeFace | Record neutral plus expressions while moving the head, then learn thresholds. |
| Two-bone arm IK from the hand | VRCast | Already in AvaTrack; arm proportions come from the calibration wizard. |
| Mocap export | XR Animator | Record channels, export BVH and VRMA. |

## Data and datasets

We use pretrained MediaPipe models and record the user's own calibration data. The kit does not train models yet.

If phase 2 shows a channel that tuning can't fix, candidate public datasets are:
- MPIIGaze and UnityEyes for gaze (as OpenSeeFace used).
- FreiHAND and InterHand2.6M for hands.

Each needs its licence checked before use. Our own debug logs (`.avtrec`) and recordings stay local and are the regression set for the stability suite.

## Credits and licences

| Project | Licence | What we took |
|---|---|---|
| [VRCast](https://github.com/coffin299/VRCast) | Apache-2.0 | Feature ideas (gating, face hold, modes, VMC, virtual camera) |
| [OpenSeeFace](https://github.com/emilianavt/OpenSeeFace) | BSD-2-Clause | Ideas now. The binary is planned for bundling in phase 5, with its licence files. |
| [Kalidokit](https://github.com/yeemachine/kalidokit) | MIT | Blink stabilizer idea |
| [SysMocap](https://github.com/xianfei/SysMocap) | MPL-2.0 | Skeleton auto-detection idea |
| [XR Animator](https://github.com/ButzYung/SystemAnimatorOnline) | CC BY-NC-SA 4.0 | Ideas only (mocap export). No code: the licence is non-commercial. |
| [OpenVtuber](https://github.com/1996scarlet/OpenVtuber) | GPL-3.0 | Ideas only (PnP head pose, eyeball-centre gaze). No code: the licence is copyleft. |

AvaTrack's own code is MIT. Techniques are re-implemented from public descriptions, not copied.
