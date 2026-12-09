# AvaTrack native camera (Windows Media Foundation)

`avatrack_camera.cpp` builds `unity-app/Assets/Plugins/x86_64/AvaTrackCamera.dll`, used by
`NativeCamera.cs` / `MediaPipeTrackingSource`. It opens the webcam in its best native format for the size
and fps asked (preferring compressed MJPG, which USB 2.0 cameras need for 720p at 30 fps), lets Media
Foundation decode to RGB32, and keeps the newest frame as top-down RGBA. If it can't open the camera or
gets no frames within 3 s, the app falls back to Unity's WebCamTexture.

Build (llvm-mingw, static so it only depends on Windows DLLs):

```
x86_64-w64-mingw32-g++ -O2 -std=c++17 -shared -static -o ../../unity-app/Assets/Plugins/x86_64/AvaTrackCamera.dll avatrack_camera.cpp -lmfplat -lmf -lmfreadwrite -lmfuuid -lole32 -lshlwapi -luuid
```

`camtest.cpp` is a console check: lists cameras and measures real fps at 1280x720 and 640x480
(close any app using the camera first).
