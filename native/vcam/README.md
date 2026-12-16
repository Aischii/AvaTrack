# AvaTrack virtual camera (Windows 11 Media Foundation)

`avatrack_vcam.cpp` builds `unity-app/Assets/Plugins/x86_64/AvaTrackVirtualCamera.dll`. The DLL has two roles:

- **Camera source** (COM class `{B3F3A1C2-6E0D-4C55-9A7E-2F1D4E8A7C31}`): the Windows Camera Frame Server
  loads it once it is registered. The service asks the class for `IMFActivate`, and the activator creates the
  media source. It serves 1280×720 at 30 fps as NV12 or RGB32, read from the shared memory
  `Global\AvaTrackVirtualCamera`, and shows a plain dark picture while AvaTrack sends nothing.
- **App side** (`avcam_*` exports): AvaTrack creates the session camera "AvaTrack Camera" with
  `MFCreateVirtualCamera` while it runs and writes RGBA frames into the shared memory.

Install (the Output tab's button does this after one admin prompt): copy the DLL to
`%ProgramData%\AvaTrack\` (the camera service can't read most user folders), then `regsvr32` it.
Uninstall: `regsvr32 /u`, then delete the file. After changing the DLL, install again: the service uses the copy in
ProgramData, not the one in the build. The app compares the two and offers **Update**.

Build (llvm-mingw):

```
x86_64-w64-mingw32-g++ -O2 -std=c++17 -shared -static -o AvaTrackVirtualCamera.dll avatrack_vcam.cpp avatrack_vcam.def -lmfplat -lmfuuid -lole32 -loleaut32 -luuid -ladvapi32
```

`vcamtest.cpp` loads the source straight from the DLL (no registration needed), writes a red frame and checks
three NV12 samples come out with the right colour.

`vcamstart.cpp` starts the real camera for 8 seconds through the app exports and prints the result code. It needs
the camera installed.

**Status:** the source produces correct frames in `vcamtest`. Starting it through Windows with the current DLL
hasn't been confirmed yet.

The `IMFVirtualCamera` table in the source is declared by hand because the toolchain has no `mfvirtualcamera.h`.
Keep its method order; a wrong order crashed the app once.
