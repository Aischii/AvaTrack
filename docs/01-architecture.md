# 01 — System Architecture

## 1. Design Goal

**AvaTrack** consolidates what previously required two separate desktop applications (*Avatar MoCap* for webcam/iPhone tracking + *VRC Avatar Viewer* for rendering, PhysBones, expressions, and Spout2 output) into **one standalone Unity 6 executable** for **Windows x64**.

Core architectural principles:
1. **Single-App Simplicity**: Normal use needs no second app and no VMC/OSC loopback. Tracking, calibration, physics, UI and outputs share memory in one process. Two parts run outside it by design: OpenSeeFace (a child process AvaTrack starts and stops, only in Light mode) and the virtual camera source (loaded by Windows' camera service).
2. **VRChat Shader Fidelity First**: Run Unity 6 on the **Built-in Render Pipeline (BiRP)** with **Direct3D 11** default graphics API.
3. **Strict UI/Output Isolation**: Outputs (Spout2, AvaTrack Camera, PNG) render from a dedicated alpha-preserving **Avatar Capture Camera** — UI panels, gizmos, and debug overlays never leak into OBS.
4. **Zero-Allocation Hot Path**: Tracking consumers read latest thread-safe snapshots into pre-allocated structs/arrays on the main thread before `LateUpdate` physics and rendering.

---

## 2. Why Unity 6 Built-in Render Pipeline (BiRP) + Direct3D 11

| Decision | Rationale |
| :--- | :--- |
| **Built-in Render Pipeline (BiRP)** | VRChat avatars rely heavily on `lilToon` and `Poiyomi` compiled for BiRP. AssetBundles built in Unity 2022.3 LTS (VRChat SDK) hardcode shader pass tags and render pipeline assumptions; loading BiRP AssetBundles inside a URP Unity 6 host causes magenta/broken materials unless every shader is rewritten/remapped. BiRP preserves 100% shader fidelity out of the box and is supported by `UniVRM`, `MediaPipeUnityPlugin`, and `KlakSpout`. |
| **Direct3D 11 (Windows x64)** | `KlakSpout` (Spout2 GPU texture sharing) requires Direct3D 11 on Windows (DX12 requires D3D11on12 interop and often breaks Spout2 sharing). Locking Windows player Graphics API to `Direct3D11` ensures reliable 60fps zero-copy OBS capture. |
| **.NET Standard 2.1 / .NET 8 Scripting** | Required by modern `UniVRM` (`v0.128+`) and `MediaPipeUnityPlugin` (`v0.16+`) in Unity 6. |

---

## 3. End-to-End Data Flow

```mermaid
flowchart TB
    subgraph Bg ["Background threads and processes"]
        CAM["NativeCamera\n(Media Foundation)"]
        MP["MediaPipe\n(face, pose, hands)"]
        OSF["OpenSeeFace process\n(Light mode, UDP 11573)"]
        UDP["iFacialMocap\n(UDP 49983)"]
        VMC["VmcReceiver\n(UDP 39539)"]
        AUDIO["uLipSync\n(microphone)"]
    end

    subgraph MainThread ["Unity main thread"]
        ROUTER["TrackingFusionRouter\nsource choice, calibration, head range,\nlip sync, smoothing, away, interpolation"]
        HOST["AvaTrackAvatarHost"]
        ADAPTER["IAvatarAdapter\n(VRM or .avatrack)"]
        PHYS["Spring bones"]
    end

    CAP["Capture camera (no UI)"]
    VIEW["Viewport camera + UI Toolkit"]
    SPOUT["Spout2"]
    PNG["PNG"]
    SHM["Shared memory"]
    FS["Windows camera service\nAvaTrackVirtualCamera.dll"]

    CAM --> MP --> ROUTER
    OSF --> ROUTER
    UDP --> ROUTER
    VMC --> ROUTER
    AUDIO --> ROUTER
    ROUTER --> HOST --> ADAPTER --> PHYS
    PHYS --> CAP
    PHYS --> VIEW
    CAP --> SPOUT
    CAP --> PNG
    CAP --> SHM --> FS
```

---

## 4. Threading & Frame Execution Order

1. **Background threads** never touch Unity objects. Each source keeps its newest frame behind a lock, and the main thread copies it out:
   - MediaPipe runs on the CPU and returns landmarks and blendshapes by callback.
   - `IFacialMocapUdpSource`, `VmcReceiver` and `OpenSeeFaceSource` each have a UDP receive thread.
   - uLipSync analyses the microphone through Unity's audio filter chain. Its output is muted.
2. **Once per frame**, `TrackingFusionRouter.Tick` runs in this order:
   1. Pick the face source, then the body source.
   2. Feed a running expression capture or calibration, then re-center and auto re-zero.
   3. Apply calibration and the head movement range, and split the head turn between neck and head.
   4. Shape webcam faces (strength curve, eye-open correction) and cross-fade source changes.
   5. Blend in the microphone, then the motion style.
   6. Smooth, apply Away mode, and interpolate between camera frames.
3. **The avatar host** applies the frame through the adapter before spring bones and rendering, so hair and ears react to the pose of the same frame.
4. **Rendering**: the capture camera draws the avatar without UI or guides; the viewport camera draws it with the backdrop and UI. The virtual camera reads the capture texture back asynchronously at up to 30 fps.

---

## 5. Unity Assembly Definition (`.asmdef`) Boundaries

```text
AvaTrack.Core        (no internal dependencies: interfaces, 52 ARKit names, filters, profiles, archives)
  ├── AvaTrack.Tracking   (MediaPipe, OpenSeeFace, iFacialMocap, VMC, uLipSync, calibration, fusion)
  ├── AvaTrack.Avatars    (VRM and .avatrack adapters, VRCFT driver, spring bones)
  ├── AvaTrack.Outputs    (capture camera, Spout2, virtual camera, PNG)
  ├── AvaTrack.UI         (studio and start menu; depends on all of the above)
  └── AvaTrack.Editor     (test suites, scene and player builder)
```

Keeping `AvaTrack.Core` dependency-free allows pure C# unit testing of the 52-ARKit name tables, One-Euro Filter math, calibration offsets, and JSON profile serialization without loading native MediaPipe or Spout binaries.
