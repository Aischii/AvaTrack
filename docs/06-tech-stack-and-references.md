# 06 — Tech Stack, Open-Source References & Risk Register

## 1. Zero-Paid-Dependency Unity Package Stack

| Component | Package / Repo | License | Role in AvaTrack |
| :--- | :--- | :--- | :--- |
| **Engine** | Unity 6 (`6000.x` LTS, BiRP, Win64 DX11) | Unity Personal/Pro | Core host application |
| **VRM Runtime & SpringBones** | [`vrm-c/UniVRM`](https://github.com/vrm-c/UniVRM) (`v0.128+`) | MIT | VRM 0.x/1.0 loading, MToon, Burst SpringBones |
| **Webcam AI Tracking** | [`homuler/MediaPipeUnityPlugin`](https://github.com/homuler/MediaPipeUnityPlugin) (`v0.16+`) | MIT | In-process Face (52 blendshapes), Pose & Hand tracking |
| **Spout2 OBS Output** | [`keijiro/KlakSpout`](https://github.com/keijiro/KlakSpout) | Unlicense / MIT | Zero-copy 60fps transparent DX11 Spout2 sender |
| **Audio Lip-Sync** | [`hecomi/uLipSync`](https://github.com/hecomi/uLipSync) | MIT | Burst/Jobs MFCC microphone lip-sync |
| **Virtual Webcam** | [`schellingb/UnityCapture`](https://github.com/schellingb/UnityCapture) (or MediaFoundation fork) | MIT / Public Domain | Exposes AvaTrack as a virtual webcam for Discord/Zoom |
| **Native File Picker** | [`gkngkc/UnityStandaloneFileBrowser`](https://github.com/gkngkc/UnityStandaloneFileBrowser) | MIT | Native Windows Open/Save file dialogs |
| **VMC / OSC (Optional)** | [`hecomi/uOSC`](https://github.com/hecomi/uOSC) | MIT | Optional VMC/OSC interoperability |
| **iFacialMocap Receiver** | Native C# `System.Net.Sockets.UdpClient` | Built-in .NET | Port `49983` ARKit UDP listener (zero external deps) |
| **UI System** | Unity UI Toolkit (`UXML` / `USS`) | Built-in Unity 6 | Modern Dark/Light studio UI & radial wheel |
| **Start Menu Mannequin & Motion** | [Quaternius Universal Animation Library](https://quaternius.itch.io/universal-animation-library) (Standard, v3.0) | CC0 1.0 | Grey mannequin + `Idle_Loop` / `Walk_Loop`, bundled unmodified under `StartMenu/ThirdParty/Quaternius` |

---

## 2. Open-Source & Reference Ecosystem Comparison

| Reference Project | What AvaTrack Learns From It | How AvaTrack Differs |
| :--- | :--- | :--- |
| **XR Animator** (`ButzYung/SystemAnimatorOnline`) | MediaPipe + pose presets + rich webcam tracking modes | Native Unity 6 performance (no Electron/WebGL overhead) + native VRChat `.avatrack` shader/PhysBone fidelity |
| **VMagicMirror** (`malaybaku/VMagicMirror`) | Polished desktop window transparency, click-through overlay, Unity + desktop UX | Adds full webcam MediaPipe upper-body/hand tracking, iFacialMocap, and VRChat `.avatrack` support |
| **VSeeFace** (`emilianavt/VSeeFaceSDK`) | Per-avatar expression calibration & VSF-style custom bundle safety | Fully open-source Unity 6 core, built-in MediaPipe (no OpenSeeFace external process), and Thumbnail Studio |
| **Avatar MoCap + VRC Avatar Viewer** | Proven 3-step checklist UX, Motion Style/Responsiveness presets, Expression Radial Wheel, Face Range sliders | Merges both apps into **one single app** with Hybrid tracking, Virtual Webcam, and 4K Thumbnail PNG export |
| **KalidoKit** (`yeemachine/kalidokit`) | Clean geometric math for converting Pose/Hand/Face landmarks to humanoid bone rotations | Ported/adapted to C# Burst-friendly math inside `AvaTrack.Tracking` |

---

## 3. Risk Register & Mitigations

| Risk | Severity | Impact | Mitigation |
| :--- | :--- | :--- | :--- |
| **Unity 2022.3 -> Unity 6 BiRP AssetBundle Shader Mismatch** | High | Custom `lilToon`/`Poiyomi` materials on `.avatrack` bundles could render magenta or break outlines | Lock both host and exporter to **Built-in Render Pipeline**. Run a **Milestone 0 smoke test** exporting real `lilToon` + `Poiyomi` avatars from Unity 2022.3 and loading them in Unity 6 BiRP before writing UI/tracking. Include shader variant warmup in the VCC exporter. |
| **Spout2 Fails Under DX12 / Vulkan** | High | `KlakSpout` only shares GPU textures reliably over Direct3D 11 | Force **Direct3D 11** as the sole Windows Graphics API in Unity 6 `ProjectSettings` (`GraphicsSettings` / `PlayerSettings`). |
| **MediaPipe GPU Delegate Instability on Older GPUs** | Medium | Crash or black frame when GPU delegate fails | Wrap MediaPipe initialization in a safe fallback: try GPU delegate on Windows, and automatically fall back to CPU (`Pose: Lite`) with a non-blocking status toast. |
| **VRCPhysBone Parity Gaps** | Medium | Complex VRChat stretch/immobile/angle-limit chains behave slightly differently as UniVRM SpringBones | Tune conversion curve against 3+ reference VRChat avatars (long hair, twin-tails, pleated skirt, tail) and log any approximated properties in `manifest.json`. |
| **Win32 Transparent Overlay Driver Quirks** | Low | `DwmExtendFrameIntoClientArea` can conflict with fullscreen exclusive or certain GPU overlays | Keep Desktop Overlay as an explicit toggleable window mode (`Popup` borderless) separate from standard windowed Studio mode. |
