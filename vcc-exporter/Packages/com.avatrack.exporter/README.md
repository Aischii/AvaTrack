# AvaTrack VRChat Exporter (`com.avatrack.exporter`)

This Unity 2022.3 LTS Editor package runs inside a creator's existing **VRChat Creator Companion (VCC)** project to export avatars into `.avatrack` archives for the standalone Unity 6 **AvaTrack** app.

## Menu Flow

1. Open your VRChat avatar project in **Unity 2022.3 LTS** via VCC.
2. Add `com.avatrack.exporter` via VCC VPM repository or local package folder.
3. Select the avatar in the scene and click **`AvaTrack -> Export Avatar for AvaTrack...`** (or **`Export Selected Avatar (.avatrack)`**).
4. The exporter clones the avatar non-destructively, converts `VRCPhysBone` chains/colliders to Burst SpringBone metadata, extracts FX/Expressions menus and 52-ARKit/VRCFT/VRM blendshape metadata into `manifest.json`, builds `avatar.bundle` (Windows x64 BiRP), and packs everything with `preview.png` into `<AvatarName>.avatrack`.

The VRChat SDK is read through reflection, so the package also compiles without it (exporting then skips FX, menus and visemes). PhysBone features AvaTrack cannot reproduce are listed in the manifest's `approximationWarnings`.

See [04 — VRChat VCC Exporter](../../../docs/04-vrchat-vcc-exporter.md) and [avatrack-manifest.schema.json](../../../schemas/avatrack-manifest.schema.json) for full specifications.
