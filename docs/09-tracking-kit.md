# 09 — AvaTrack Tracking Kit

The goal is one tracking system instead of a source picker. The user presses **Start**. Every connected input feeds one router, which uses the best one that is sending. Phases 1–5 are built; phase 6 (motion capture export) is next. How to use it: [03](03-tracking-and-calibration.md). Roadmap: [07 §3.4](07-roadmap.md).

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
| OpenSeeFace (Light mode) | 68 points, gaze, blink, head | Very light CPU | Face only; owns the camera, so it replaces MediaPipe instead of joining it |
| VMC protocol | Blendshapes, head, spine, arms | Any device or app that sends VMC | Quality depends on the sender; no fingers yet |

## Fusion

**Built:** a fixed priority per part, in the Auto source.

| Part | First | Then | Last |
|---|---|---|---|
| Face and head | VMC | iPhone | Webcam (MediaPipe, or OpenSeeFace in Light mode) |
| Body and arms | VMC | Webcam | Follow the head and breathe |
| Hands | Webcam, unless VMC drives the body | | Relaxed |
| Mouth | Microphone picks the vowel, the face source sets the opening | Face source | Microphone alone when the face is lost |

Switching between the webcam and another face source cross-fades over 0.25 s. Lost hands and arms are held briefly and then eased to rest (`TrackStabilizer`).

**Later idea, not built:** score every channel (gaze, blink, mouth, each arm) by confidence and source, so one face could mix iPhone eyes with VMC brows. It needs cases where the fixed order picks wrong.

## Solving tricks

| Trick | From | What we do |
|---|---|---|
| One Euro filter, smoothing levels | VRCast, OpenSeeFace | Adaptive smoothing: steady when still, quick when moving. Five levels. *(done)* |
| Fingertip gating | VRCast | Fingertips at the frame edge give relaxed fingers; the wrist stays tracked. *(done)* |
| Hand-over-face hold | VRCast | A hand inside the face box freezes the face for up to 2 s. *(done)* |
| Tracker modes | VRCast | Fluid / Smooth / Eco inference caps; hand search only every third frame while no hand is visible. *(done)* |
| Blink stabilizer | Kalidokit | When one eye looks much narrower than the other, it copies the near eye's blink. Eyes within 0.25 of each other blink together. *(done)* |
| Iris gaze | OpenVtuber | Gaze from the iris position against the eye corners and lids, mixed 60/40 with MediaPipe's look values. *(done)* |
| Head cross-check | OpenVtuber | A head rotation built from face points rejects one-frame jumps over 15° that the points don't confirm. Lighter than a full PnP fit. *(done)* |
| Per-user expression range | OpenSeeFace | 11 guided poses; each ARKit channel's peak becomes its maximum. Ranges only, no trained classifier. *(done)* |
| Vowels from the mic | VRCast | The mic picks A I U E O, the camera jaw sets the opening. *(done)* |
| Auto re-zero | Own | A pose held for about 10 s slowly becomes the neutral. *(done)* |
| Two-bone arm IK from the hand | VRCast | Arm proportions come from the calibration wizard. *(done)* |
| Mocap export | XR Animator | Record the avatar's motion, export BVH and VRMA. *(phase 6, next)* |

## Data and datasets

We use pretrained MediaPipe models and record the user's own calibration data. The kit does not train models yet.

If a channel can't be fixed by tuning, candidate public datasets are:
- MPIIGaze and UnityEyes for gaze (as OpenSeeFace used).
- FreiHAND and InterHand2.6M for hands.

Each needs its licence checked before use. Our own debug logs (`.avtrec`) and recordings stay local and are the regression set for the stability suite.

## Credits and licences

| Project | Licence | What we took |
|---|---|---|
| [VRCast](https://github.com/coffin299/VRCast) | Apache-2.0 | Feature ideas (gating, face hold, modes, VMC, virtual camera) |
| [OpenSeeFace](https://github.com/emilianavt/OpenSeeFace) | BSD-2-Clause | Expression-range idea, and the unmodified `facetracker.exe` with its models, bundled with the licence files. AvaTrack's packet reader is its own code. |
| [Kalidokit](https://github.com/yeemachine/kalidokit) | MIT | Blink stabilizer idea |
| [SysMocap](https://github.com/xianfei/SysMocap) | MPL-2.0 | Skeleton auto-detection idea |
| [XR Animator](https://github.com/ButzYung/SystemAnimatorOnline) | CC BY-NC-SA 4.0 | Ideas only (mocap export). No code: the licence is non-commercial. |
| [OpenVtuber](https://github.com/1996scarlet/OpenVtuber) | GPL-3.0 | Ideas only (head pose check, iris gaze). No code: the licence is copyleft. |

AvaTrack's own code is MIT. Techniques are re-implemented from public descriptions, not copied.
