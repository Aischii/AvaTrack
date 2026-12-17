# AvaTrack

**AvaTrack** is a single-app, open-source 3D VTuber tracking and avatar studio built on **Unity 6 (Built-in Render Pipeline)** for **Windows x64**. It eliminates the traditional multi-app setup (such as running *Avatar MoCap* + *VRC Avatar Viewer* or bridging separate trackers over VMC/OSC) by unifying avatar loading, webcam/iPhone tracking, physics, expressions, streaming outputs, and thumbnail photography inside one approachable interface.

---

## Key Features

- **Avatars**
  - **VRM 0.x and 1.0**, loaded at runtime with UniVRM.
  - **VRChat avatars (`.avatrack`)**, exported from a VRChat project with the companion package `com.avatrack.exporter`. Keeps lilToon/Poiyomi shaders and FX toggles, and converts PhysBones to spring bones.
  - **Three face modes**, detected per avatar and overridable: Standard, Perfect Sync (52 ARKit shapes) and VRCFT (Unified Expressions).
- **Tracking**
  - **Auto source**: VMC, iPhone and webcam run together, and AvaTrack switches to the best one that is sending. Webcam only and iPhone only can be forced.
  - **Webcam**: face, upper body, arms, hands and fingers with MediaPipe; native 30 fps capture.
  - **Light mode**: OpenSeeFace, face only, for the lowest CPU use.
  - **iPhone**: iFacialMocap on UDP port 49983.
  - **VMC receive**: face and upper body from other trackers on UDP port 39539.
  - **Microphone lip sync**: the mic picks the vowel and the camera sets how far the mouth opens.
- **Fitting it to you**
  - Calibration wizard, one-click calibration, re-center and automatic re-zero.
  - Expression capture that learns how far your own face moves.
  - Head movement, face strength and per-avatar limit sliders.
  - Global hotkeys for expressions and re-centering that work while another app is focused.
- **Studio**
  - The avatar fills the window; one side panel holds four setup steps and five tabs. Dark and light themes.
  - Look presets with key, fill and rim lights, plus lilToon/MToon light limits and outline width.
- **Outputs** (the interface is never captured)
  - **Spout2** to OBS with transparency, 720p to 4K.
  - **AvaTrack Camera**, a Windows 11 virtual webcam for Discord, Zoom, Meet, Teams and browsers. *New; not yet confirmed in a real call.*
  - **Transparent PNG**, 720p to 4K.
  - **Motion capture**: record the avatar and save `.vrma` (VRM Animation) and `.bvh` (Blender and other 3D tools).

Not built yet: the expression radial wheel, the desktop overlay and the photo studio mode. See [Project Status](#project-status).

---

## Getting started (from source)

Needs Windows x64 and Unity `6000.6.11f1`. The virtual camera needs Windows 11.

```powershell
./scripts/download-mediapipe-models.ps1   # MediaPipe face, pose and hand models
```

```powershell
./scripts/fetch-openseeface.ps1           # optional, about 126 MB: the Light tracker mode
```

The MediaPipe Unity package (`com.github.homuler.mediapipe-0.16.3.tgz`) isn't in git either. Download it from the [MediaPipeUnityPlugin releases](https://github.com/homuler/MediaPipeUnityPlugin/releases) into `unity-app/Packages/Local/`.

Then build the player:

```powershell
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M3StudioSceneBuilder.BuildPlayer
```

The app lands in `unity-app/Builds/AvaTrack/AvaTrack.exe`. In the app: load an avatar, start the camera, run the calibration, then **Go live** and add a Spout2 source named "AvaTrack" in OBS.

---

## High-Level Architecture

```mermaid
flowchart LR
    subgraph Inputs ["Tracking inputs"]
        MP["Webcam: MediaPipe\n(face + body + hands)"]
        OSF["Webcam: OpenSeeFace\n(Light mode, face only)"]
        IFM["iPhone: iFacialMocap\nUDP 49983"]
        VMC["VMC senders\nUDP 39539"]
        MIC["Microphone\n(uLipSync)"]
    end

    subgraph Core ["AvaTrack core"]
        FUSION["TrackingFusionRouter\n(Auto / Webcam / iPhone)"]
        CAL["Calibration, expression range,\nsmoothing, motion style, away"]
        BUS["52 ARKit face values\n+ upper-body pose"]
    end

    subgraph Avatars ["Avatar runtime"]
        VRM["VRM 0.x / 1.0"]
        VRC[".avatrack (VRChat)"]
    end

    CAP["Capture camera\n(no UI)"]
    SPOUT["Spout2 (OBS)"]
    VCAM["AvaTrack Camera"]
    PNG["Transparent PNG"]

    MP --> FUSION
    OSF --> FUSION
    IFM --> FUSION
    VMC --> FUSION
    MIC --> FUSION
    FUSION --> CAL --> BUS
    BUS --> VRM --> CAP
    BUS --> VRC --> CAP
    CAP --> SPOUT
    CAP --> VCAM
    CAP --> PNG
```

---

## Documentation Suite

| Document | Focus |
| :--- | :--- |
| [01 — System Architecture](docs/01-architecture.md) | Unity 6 and Built-in pipeline rationale, data flow, threading, assemblies |
| [02 — UI/UX Design](docs/02-ui-ux-design.md) | Start menu, side panel, tabs, shortcuts, planned screens |
| [03 — Tracking & Calibration](docs/03-tracking-and-calibration.md) | Sources, webcam pipeline, iPhone, VMC, Light mode, lip sync, calibration, smoothing |
| [04 — VRChat VCC Exporter](docs/04-vrchat-vcc-exporter.md) | `.avatrack` format, export pipeline, PhysBone conversion |
| [05 — Outputs & Thumbnail Studio](docs/05-outputs-and-thumbnail-studio.md) | Capture camera, Spout2, AvaTrack Camera, PNG, motion capture, planned overlay and photo studio |
| [06 — Tech Stack & References](docs/06-tech-stack-and-references.md) | Packages and licences, reference projects, risks |
| [07 — Roadmap](docs/07-roadmap.md) | What is done, what is next, what still needs a hands-on test |
| [08 — Collaborative Rooms](docs/08-collab-and-multi-user.md) | Planned multi-user collab: relay, protocol, rooms, deployment |
| [09 — Tracking Kit](docs/09-tracking-kit.md) | How the inputs combine, solving tricks, credits |
| [10 — Face Modes & Look](docs/10-face-modes-and-look.md) | Standard, Perfect Sync and VRCFT; studio lighting |
| [11 — UI Redesign Plan](docs/11-ui-redesign.md) | Agreed plan and mockup for the new settings window, bar and setup |
| [DESIGN.md](DESIGN.md) | Visual design system for the studio UI |

---

## Repository Structure

```text
AvaTrack/
├── README.md, DESIGN.md, LICENSE
├── docs/                          # Design and architecture documentation
├── schemas/                       # JSON schemas (.avatrack manifest, avatar profile)
├── scripts/
│   ├── download-mediapipe-models.ps1
│   ├── fetch-openseeface.ps1
│   └── run-unity-verify.ps1       # Runs a test suite or build in batch mode
├── native/
│   ├── camera/                    # Media Foundation webcam capture DLL
│   └── vcam/                      # AvaTrack Camera, the virtual webcam DLL
├── unity-app/                     # Unity 6 host project (Built-in pipeline, DX11)
│   ├── ThirdParty/                # OpenSeeFace download (not in git)
│   └── Assets/AvaTrack/
│       ├── Core/                  # Contracts, face bus, filters, profiles, .avatrack IO
│       ├── Tracking/              # MediaPipe, OpenSeeFace, iFacialMocap, Vmc, Audio, Calibration, Fusion
│       ├── Avatars/               # VRM and .avatrack adapters, VRCFT driver, spring bones
│       ├── Outputs/               # Capture camera, Spout2, virtual camera, PNG
│       ├── UI/                    # Start menu, studio, layouts, styles, icons
│       └── Editor/                # Test suites and the scene/player builder
└── vcc-exporter/                  # Unity 2022.3 package com.avatrack.exporter
```

---

## Project Status

| Milestone | State |
| :--- | :--- |
| **M0 — Technical validation** | Done |
| **M1 — Tracking pipeline** | Done |
| **M2 — Avatars and face bus** | Done in tests. Exporting real VRChat avatars with the real SDK is still to be tried. |
| **M3 — Studio, tracking kit and outputs** | Mostly done. Left: radial wheel, desktop overlay, photo studio. |
| **M4 — Hardening and release** | Not started |
| **M5 — Collaborative rooms** | Planned ([design](docs/08-collab-and-multi-user.md)) |
| **M6 — Video compositing collab** | Planned |

Several newer features pass their automated tests but haven't been tried on real hardware or in real apps. The [roadmap](docs/07-roadmap.md#next-steps) lists them with the next steps.

Run a suite with:

```powershell
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M3VerificationSuite.RunAll
```

The other suites are in the [roadmap](docs/07-roadmap.md#how-to-run-the-verification-suites). Reports land in `unity-app/artifacts/verification/`.

## Licence

AvaTrack is [MIT](LICENSE). Bundled and referenced projects keep their own licences; see [docs/06](docs/06-tech-stack-and-references.md) and [docs/09](docs/09-tracking-kit.md#credits-and-licences).
