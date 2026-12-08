# AvaTrack

**AvaTrack** is a single-app, open-source 3D VTuber tracking and avatar studio built on **Unity 6 (Built-in Render Pipeline)** for **Windows x64**. It eliminates the traditional multi-app setup (such as running *Avatar MoCap* + *VRC Avatar Viewer* or bridging separate trackers over VMC/OSC) by unifying avatar loading, webcam/iPhone tracking, physics, expressions, streaming outputs, and thumbnail photography inside one approachable interface.

---

## Key Features

- **Unified Avatar Support**
  - **VRM 0.x & 1.0**: Direct runtime loading via `UniVRM` (`MToon` / `MToon10`).
  - **VRChat Avatars (`.avatrack`)**: 1-click export from the companion **VCC Exporter SDK** (`com.avatrack.exporter`), preserving `lilToon`/`Poiyomi` shaders natively in Unity 6 BiRP, converting `VRCPhysBone` + colliders to UniVRM Burst SpringBones, and serializing Avatars 3.0 FX toggles/radial menus.
- **Flexible Tracking Modes**
  - **Webcam Only**: In-process `MediaPipeUnityPlugin` (Face Landmarker 52 blendshapes, Upper-Body Pose, and Hand Landmarks with GPU/CPU toggle).
  - **iPhone Only**: Native UDP listener for **iFacialMocap** (port `49983`, 52 ARKit blendshapes + head/gaze).
  - **Hybrid Mode**: Combines **iFacialMocap** (face & eye gaze) with **Webcam MediaPipe** (upper-body & hands) simultaneously.
  - **Audio Lip-Sync**: Real-time microphone vowel tracking via `uLipSync` (Burst/Jobs) as a fallback or blend layer.
- **Unified 52-ARKit Face Bus**
  - Auto-detects **Perfect Sync (52 ARKit)**, **VRCFT (Unified Expressions)**, or **VRM/VRChat Default** on avatar load, with saved per-avatar min/max range sliders.
- **Easy-First Studio UI (Unity UI Toolkit)**
  - Clean single-viewport workspace with a collapsible **3-step Setup Sidebar** (`1. Load Avatar -> 2. Start Tracking & Calibrate -> 3. Output to OBS`), **Simple / Advanced** mode toggle, **Modern Dark Studio** + **Light** themes, **Expression Radial Wheel**, **Away Mode**, and a **Thumbnail / Photo Studio Mode**.
- **Built-in Outputs (UI-Excluded)**
  - **Spout2** 60fps transparent capture for OBS (`KlakSpout`, Direct3D 11).
  - **Virtual Webcam** output for Discord, Zoom, and Google Meet.
  - **Transparent Borderless Desktop Overlay** (with click-through hotkey) & **Chroma-Key** background.
  - **Transparent PNG Thumbnail Export** (1080p / 1440p / 4K) with pose freeze and 3-point studio lighting.

---

## High-Level Architecture

```mermaid
flowchart LR
    subgraph Inputs ["Tracking Sources (Background / Native)"]
        MP["Webcam MediaPipe\n(Face + Pose + Hands)"]
        IFM["iFacialMocap UDP :49983\n(52 ARKit + Head + Gaze)"]
        MIC["Microphone\n(uLipSync Burst)"]
    end

    subgraph Core ["AvaTrack Core (Main Thread Lock-Free Fusion)"]
        FUSION["Tracking Fusion Router\n(Webcam / iPhone / Hybrid)"]
        CAL["Calibration + One-Euro Filter\n+ Motion Style"]
        BUS["Unified 52-ARKit Face Bus\n& Humanoid Upper-Body Solver"]
    end

    subgraph Avatars ["Avatar Runtime (Unity 6 BiRP)"]
        VRM["VRM 0.x / 1.0 Adapter\n(UniVRM)"]
        VRC["VRChat .avatrack Adapter\n(AssetBundle + Burst SpringBones + FX)"]
    end

    subgraph Outputs ["Dual-Camera Alpha Outputs (UI Excluded)"]
        SPOUT["Spout2 60fps (OBS)"]
        VCAM["Virtual Webcam"]
        OVL["Desktop Overlay / Chroma-Key"]
        THUMB["Thumbnail Studio PNG (1080p/4K)"]
    end

    MP --> FUSION
    IFM --> FUSION
    MIC --> FUSION
    FUSION --> CAL --> BUS
    BUS --> VRM
    BUS --> VRC
    VRM --> SPOUT & VCAM & OVL & THUMB
    VRC --> SPOUT & VCAM & OVL & THUMB
```

---

## Documentation Suite

| Document | Focus |
| :--- | :--- |
| [01 — System Architecture](docs/01-architecture.md) | Unity 6 BiRP rationale, dual-camera capture isolation, threading model, and `.asmdef` boundaries |
| [02 — UI/UX Design](docs/02-ui-ux-design.md) | Single-viewport wireframes, 3-step onboarding, Simple/Advanced mode, Radial Wheel, and UXML/USS theme tokens |
| [03 — Tracking & Calibration](docs/03-tracking-and-calibration.md) | MediaPipeUnityPlugin, iFacialMocap UDP, Hybrid fusion, uLipSync, One-Euro Filter, Away Mode, and 52-ARKit Face Bus |
| [04 — VRChat VCC Exporter](docs/04-vrchat-vcc-exporter.md) | `.avatrack` archive format, `com.avatrack.exporter`, `VRCPhysBone` -> Burst SpringBone conversion, and FX menu export |
| [05 — Outputs & Thumbnail Studio](docs/05-outputs-and-thumbnail-studio.md) | Alpha-preserving dual-camera pipeline, Spout2 (DX11), Virtual Webcam, Desktop Overlay, and 4K PNG Photo Studio |
| [06 — Tech Stack & References](docs/06-tech-stack-and-references.md) | Zero-paid-dependency package manifest, GitHub reference comparison, and Risk Register |
| [07 — Roadmap](docs/07-roadmap.md) | Phased delivery milestones (M0 Spike -> M4 Release Polish) with explicit exit criteria |
| [08 — Collaborative Rooms](docs/08-collab-and-multi-user.md) | Multi-user shared-3D collab design: relay, wire protocol, rooms/slots, stage & camera, deployment |

---

## Repository Structure

```text
AvaTrack/
├── README.md
├── .gitignore
├── docs/                                   # Design & architecture documentation
├── schemas/                                # Draft 2020-12 JSON schemas (.avatrack & profiles)
├── scripts/
│   ├── download-mediapipe-models.ps1       # Fetches the official .task models
│   └── run-unity-verify.ps1                # Runs an Editor verification suite in batch mode
├── unity-app/                              # Unity 6 (BiRP, Windows x64, DX11) host project
│   ├── artifacts/verification/             # Suite reports (gitignored)
│   └── Assets/AvaTrack/
│       ├── Core/                           # Pure contracts, 52-ARKit bus, One-Euro filter, profile DTOs
│       │   └── Avatars/                    # Face-tier detection, range mapping, ARKit→VRM, .avatrack IO
│       ├── Tracking/                       # MediaPipe, iFacialMocap, uLipSync & fusion runtime (M1)
│       ├── Avatars/                        # VRM loader/adapter (M2); .avatrack bundle adapter (pending)
│       ├── Outputs/                        # KlakSpout, VirtualCam, Overlay, Thumbnail capture (M3)
│       ├── UI/                             # UI Toolkit UXML layouts & USS Dark/Light stylesheets (M3)
│       └── Editor/                         # M0/M1/M2 verification suites
└── vcc-exporter/                           # Unity 2022.3 VCC/VPM package (com.avatrack.exporter)
    └── Packages/com.avatrack.exporter/
```

---

## Project Status

| Milestone | State |
| :--- | :--- |
| **M0 — Technical Validation Spike** | ✅ Complete & verified (DX11 transparent Spout2 + `lilToon` bundle in Unity 6 BiRP) |
| **M1 — Tracking Pipeline & Hybrid Fusion** | ✅ Complete & verified (MediaPipe native inference, iFacialMocap UDP, fusion router, uLipSync) |
| **M2 — Avatar Loaders & Face Bus** | ✅ VRM path **and** `.avatrack` runtime path complete & verified; VCC exporter blocked on the VRCHAT SDK |
| **M3 — Studio UI & Outputs** | ⬜ Not started |
| **M4 — Hardening & Release** | ⬜ Not started |
| **M5 — Collaborative Rooms** | 📋 Planned ([design](docs/08-collab-and-multi-user.md)) |
| **M6 — Video Compositing Collab** | 📋 Planned, not built |

Every completed milestone is backed by an automated suite. Run them with:

```powershell
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M2VerificationSuite.RunAll
./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M2BundleVerificationSuite.RunAll
```

Reports land in `unity-app/artifacts/verification/`. See [docs/07-roadmap.md](docs/07-roadmap.md) for the full breakdown.

The **VCC Exporter plugin** is scaffolded but not yet implemented: `vcc-exporter/` currently has no VRChat SDK dependency, so the `VRCAvatarDescriptor`/`VRCPhysBone`-facing Editor Window cannot compile until that dependency is added (see the M2 blocker in the roadmap).

