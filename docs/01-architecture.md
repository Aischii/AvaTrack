# 01 — System Architecture

## 1. Design Goal

**AvaTrack** consolidates what previously required two separate desktop applications (*Avatar MoCap* for webcam/iPhone tracking + *VRC Avatar Viewer* for rendering, PhysBones, expressions, and Spout2 output) into **one standalone Unity 6 executable** for **Windows x64**.

Core architectural principles:
1. **Single-Process Simplicity**: Zero VMC/OSC loopback required for normal use. Tracking, calibration, avatar physics, expression UI, and streaming outputs share direct in-memory buffers.
2. **VRChat Shader Fidelity First**: Run Unity 6 on the **Built-in Render Pipeline (BiRP)** with **Direct3D 11** default graphics API.
3. **Strict UI/Output Isolation**: Streaming outputs (Spout2, Virtual Webcam, Thumbnail PNG) render from a dedicated alpha-preserving **Avatar Capture Camera** — UI panels, gizmos, and debug overlays never leak into OBS.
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
    subgraph BgThreads ["Background / Native Threads"]
        MP["MediaPipeUnityPlugin\n(Face Landmarker + Pose + Hands)"]
        UDP["iFacialMocap UDP Listener\n(Port 49983)"]
        AUDIO["uLipSync Audio Thread\n(Burst MFCC Analyzer)"]
    end

    subgraph SyncBuffer ["Lock-Free / Double-Buffered Exchange"]
        MBUF["Latest MediaPipe Frame"]
        IBUF["Latest iFacialMocap Frame"]
        LBUF["Latest LipSync Viseme Weights"]
    end

    subgraph MainThread ["Unity Main Thread (Frame Loop)"]
        ROUTER["TrackingFusionRouter\n(Webcam / iPhone / Hybrid)"]
        CAL["Calibration & One-Euro Filter\n+ MotionStyle + Away Mode"]
        BUS["Unified 52-ARKit Face Bus\n+ UpperBody/Hand Solver"]
        ADAPTER["IAvatarAdapter\n(VRM 0/1 or .avatrack Bundle)"]
        PHYS["UniVRM Burst SpringBones\n& Hand Collider Touch"]
        FX["FX Animator & Expression Overrides"]
    end

    subgraph RenderStage ["Dual-Camera Rendering"]
        CAM_CAP["Capture Camera\n(Avatar Layer, Clear Alpha=0)"]
        CAM_UI["Studio / Preview Camera\n(Avatar + Backdrop + UI Toolkit)"]
    end

    subgraph Sinks ["Output Sinks"]
        SPOUT["Spout2 Sender (RenderTexture)"]
        VCAM["Virtual Webcam (UnityCapture)"]
        OVL["Win32 Transparent Overlay"]
        PNG["Thumbnail PNG Writer (1080p/4K)"]
    end

    MP --> MBUF
    UDP --> IBUF
    AUDIO --> LBUF
    MBUF & IBUF & LBUF --> ROUTER
    ROUTER --> CAL --> BUS --> ADAPTER
    ADAPTER --> PHYS --> FX
    FX --> CAM_CAP & CAM_UI
    CAM_CAP --> SPOUT & VCAM & PNG
    CAM_UI --> OVL
```

---

## 4. Threading & Frame Execution Order

1. **Native / Background Threads**:
   - `MediaPipeUnityPlugin` executes GPU/CPU inference asynchronously and writes landmarks + 52 face blendshapes into a double-buffered `MediaPipeSnapshot`.
   - `IFacialMocapUdpSource` parses incoming UTF-8 UDP datagrams on a dedicated `UdpClient` receive thread and writes into a swapped `IFacialMocapSnapshot`.
   - Never touch `UnityEngine.Transform`, `Material`, or `SkinnedMeshRenderer` off the main thread.
2. **Main Thread `Update()`**:
   - `TrackingFusionRouter` reads the latest snapshots according to `TrackingSourceMode` (`WebcamOnly`, `IPhoneOnly`, `Hybrid`).
   - Applies **Calibration offsets**, **Away Mode** state machine (if active, blends to idle breathing pose), **Motion Style** amplification, and **One-Euro Filter** smoothing.
   - Outputs `UnifiedFaceFrame` (52 ARKit floats + head/gaze) and `UnifiedUpperBodyFrame` (spine/chest/neck/head/arms/hands).
3. **Main Thread `LateUpdate()`** (order enforced via `[DefaultExecutionOrder]`):
   - Apply upper-body & hand humanoid bone rotations (`AvatarRigApplier`).
   - Apply `UnifiedFaceFrame` + per-avatar min/max range clamping + `uLipSync` blend via `IAvatarAdapter.ApplyFace(...)`.
   - Apply FX expression overrides / hand gesture overrides.
   - Step UniVRM Burst SpringBones (`Vrm10Runtime` / converted SpringBone job) *after* bone posing so hair/skirt/ear physics react accurately to head and hand motion.
4. **Render Stage**:
   - **Capture Camera** renders only the `Avatar` layer (plus optional Studio Prop layer) into a `RenderTexture` (`ARGB32` / `ARGBHalf`) with `Color(0, 0, 0, 0)` clear flags.
   - **Preview / Studio Camera** displays the scene in the app window alongside the **UI Toolkit** (`UIDocument`) overlay.

---

## 5. Unity Assembly Definition (`.asmdef`) Boundaries

```text
AvaTrack.Core        (No internal dependencies — interfaces, 52-ARKit enum, filters, DTOs)
  ├── AvaTrack.Tracking   (MediaPipeUnityPlugin, iFacialMocap UDP, uLipSync, Fusion Router)
  ├── AvaTrack.Avatars    (UniVRM 0.x/1.0 loader, .avatrack AssetBundle loader, Face Bus mappers)
  ├── AvaTrack.Outputs    (KlakSpout, Virtual Webcam, Win32 Transparent Overlay, PNG Exporter)
  └── AvaTrack.UI         (Depends on Core, Tracking, Avatars, Outputs — UI Toolkit controllers)
```

Keeping `AvaTrack.Core` dependency-free allows pure C# unit testing of the 52-ARKit name tables, One-Euro Filter math, calibration offsets, and JSON profile serialization without loading native MediaPipe or Spout binaries.
