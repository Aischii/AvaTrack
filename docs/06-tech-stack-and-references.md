# 06 — Tech Stack, Open-Source References & Risk Register

## 1. Zero-Paid-Dependency Unity Package Stack

| Component | Package / repo | Licence | Role in AvaTrack |
| :--- | :--- | :--- | :--- |
| **Engine** | Unity `6000.6.11f1` (Built-in pipeline, Win64, DX11) | Unity licence | Host application |
| **VRM runtime and spring bones** | [UniVRM](https://github.com/vrm-c/UniVRM) `v0.131.4` | MIT | VRM 0.x/1.0 loading, MToon, spring bones |
| **Webcam tracking** | [MediaPipeUnityPlugin](https://github.com/homuler/MediaPipeUnityPlugin) `v0.16.3` | MIT | Face, pose and hand tracking |
| **Light webcam tracking** | [OpenSeeFace](https://github.com/emilianavt/OpenSeeFace) `v1.20.5` | BSD-2-Clause | Bundled `facetracker.exe` for Light mode. Not in git; its licence files ship with the build |
| **Spout2** | [KlakSpout](https://github.com/keijiro/KlakSpout) `2.0.6` | Unlicense | Transparent output to OBS |
| **Lip sync** | [uLipSync](https://github.com/hecomi/uLipSync) `v3.1.4` | MIT | Vowels from the microphone, with its sample profile |
| **Webcam capture** | Own DLL, [native/camera](../native/camera/README.md) | MIT | 30 fps MJPG through Media Foundation |
| **Virtual webcam** | Own DLL, [native/vcam](../native/vcam/README.md) | MIT | "AvaTrack Camera" on Windows 11 |
| **VMC / OSC** | Own code (`VmcReceiver`) | MIT | VMC receive |
| **iFacialMocap** | Own code (`UdpClient`) | MIT | iPhone face on port 49983 |
| **File dialogs** | Own Win32 calls (`NativeFileDialog`) | MIT | Open file and folder |
| **JSON** | Unity Newtonsoft package `3.2.1` | MIT | Profiles, manifests, recordings |
| **UI** | Unity UI Toolkit | Built in | Studio interface |
| **Start menu mannequin** | [Quaternius Universal Animation Library](https://quaternius.itch.io/universal-animation-library) | CC0 1.0 | Figure and idle/walk clips in `StartMenu/ThirdParty/Quaternius` |

---

## 2. Open-Source & Reference Ecosystem Comparison

| Reference Project | What AvaTrack Learns From It | How AvaTrack Differs |
| :--- | :--- | :--- |
| **XR Animator** (`ButzYung/SystemAnimatorOnline`) | MediaPipe + pose presets + rich webcam tracking modes | Native Unity 6 performance (no Electron/WebGL overhead) + native VRChat `.avatrack` shader/PhysBone fidelity |
| **VMagicMirror** (`malaybaku/VMagicMirror`) | Polished desktop window transparency, click-through overlay, Unity + desktop UX | Adds full webcam MediaPipe upper-body/hand tracking, iFacialMocap, and VRChat `.avatrack` support |
| **VSeeFace** (`emilianavt/VSeeFaceSDK`) | Per-avatar expression calibration & VSF-style custom bundle safety | Fully open-source Unity 6 core, MediaPipe body and hand tracking, and OpenSeeFace as an optional Light mode |
| **Avatar MoCap + VRC Avatar Viewer** | Proven 3-step checklist UX, Motion Style/Responsiveness presets, Expression Radial Wheel, Face Range sliders | Merges both apps into **one single app** with combined iPhone, webcam and VMC tracking, a virtual webcam and 4K PNG export |
| **KalidoKit** (`yeemachine/kalidokit`) | Clean geometric math for converting Pose/Hand/Face landmarks to humanoid bone rotations | Ideas only; AvaTrack has its own solver. More credits in [09](09-tracking-kit.md#credits-and-licences) |

---

## 3. Risk Register & Mitigations

| Risk | Severity | Impact | Mitigation |
| :--- | :--- | :--- | :--- |
| **Unity 2022.3 -> Unity 6 BiRP AssetBundle Shader Mismatch** | High | Custom `lilToon`/`Poiyomi` materials on `.avatrack` bundles could render magenta or break outlines | Lock both host and exporter to **Built-in Render Pipeline**. Run a **Milestone 0 smoke test** exporting real `lilToon` + `Poiyomi` avatars from Unity 2022.3 and loading them in Unity 6 BiRP before writing UI/tracking. Include shader variant warmup in the VCC exporter. |
| **Spout2 Fails Under DX12 / Vulkan** | High | `KlakSpout` only shares GPU textures reliably over Direct3D 11 | Force **Direct3D 11** as the sole Windows Graphics API in Unity 6 `ProjectSettings` (`GraphicsSettings` / `PlayerSettings`). |
| **Slow PCs can't keep up with MediaPipe** | Medium | Laggy or choppy tracking | MediaPipe runs on the CPU. The pose model drops to lite below 20 fps, Smooth and Eco cap the rate, and Light mode uses OpenSeeFace. |
| **Virtual camera depends on Windows' camera service** | Medium | A mistake in the DLL can crash AvaTrack or stop the camera from showing | Crash on start fixed (`3cd5709`). The app checks that the installed DLL matches the build. A test in real apps is still open. |
| **OpenSeeFace is a separate program** | Low | Missing files, a busy camera or port | The status line shows the error. MediaPipe is used when the files are missing. |
| **VRCPhysBone Parity Gaps** | Medium | Complex VRChat stretch/immobile/angle-limit chains behave slightly differently as UniVRM SpringBones | Tune conversion curve against 3+ reference VRChat avatars (long hair, twin-tails, pleated skirt, tail) and log any approximated properties in `manifest.json`. |
| **Win32 Transparent Overlay Driver Quirks** | Low | `DwmExtendFrameIntoClientArea` can conflict with fullscreen exclusive or certain GPU overlays | Keep Desktop Overlay as an explicit toggleable window mode (`Popup` borderless) separate from standard windowed Studio mode. |
