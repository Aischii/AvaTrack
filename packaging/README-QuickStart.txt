AvaTrack — Quick Start Guide
============================

1. Load an Avatar
   - On the start menu, pick a folder of .vrm / .avatrack files or click "Select avatar".
   - VRChat creators: add the companion VPM package (com.avatrack.exporter) in
     VRChat Creator Companion (VCC) and export your avatar to a .avatrack bundle.

2. Start Tracking & Calibrate
   - Webcam: Pick your camera in Setup -> Start camera, then run the Calibration wizard.
   - iPhone (iFacialMocap): Point iFacialMocap on the same Wi-Fi to the IP:49983 shown in Status.
   - Auto source uses iPhone for face/gaze when active and webcam for upper-body & hands.
   - Low-CPU option: Body tab -> Tracker mode -> Light (OpenSeeFace).

3. Send to OBS or Discord
   - OBS (recommended): Output tab -> Send to OBS (or Go Live icon). In OBS Studio, add a
     Spout2 source named "AvaTrack" (transparent alpha background).
   - Discord / Zoom / Meet: Output tab -> Install AvaTrack Camera (one-time admin prompt),
     pick a solid/green background under Advanced -> Background, then click Turn on.
   - Desktop Overlay: Output tab -> Enter desktop overlay. Drag the avatar to move it;
     press Alt+O to toggle click-through.

4. Shortcuts & Tools
   - Tab            Open Expression Radial Wheel & Hand Gesture Strip (keys 1-8)
   - Photo icon     Open Thumbnail / Photo Studio Mode (pose freeze, presets, FOV, 4K PNG, Copy PNG)
   - Ctrl + P       Save quick transparent PNG to Pictures/AvaTrack/
   - Space          Toggle Away Mode
   - Ctrl + K       Quick 3-second neutral calibration
   - F9 / Esc       Hide or restore all UI chrome
