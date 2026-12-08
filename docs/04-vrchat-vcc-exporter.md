# 04 — VRChat VCC Exporter (`com.avatrack.exporter`) & `.avatrack` Format

## 1. Purpose

VRChat avatars cannot be dropped raw into a standalone Unity 6 runtime because:
1. Their Unity project dependencies (`VRChat SDK - Avatars`, `lilToon`, `Poiyomi`) live inside a **Unity 2022.3 LTS** VCC project.
2. `VRCPhysBone` runtime physics simulation belongs to the VRChat client DLLs and does not execute in third-party standalone builds.

The **AvaTrack VCC Exporter** (`com.avatrack.exporter`) solves this cleanly with a **1-click "Export for AvaTrack"** menu inside the creator's existing VRChat Unity 2022.3 project.

---

## 2. The `.avatrack` Archive Format

An `.avatrack` file is a standard **ZIP archive** (uncompressed or fast-Deflate) containing three entries:

```text
MyAvatar.avatrack (ZIP)
├── manifest.json       # Validated against schemas/avatrack-manifest.schema.json
├── preview.png         # 512x512 transparent thumbnail rendered at export time
└── avatar.bundle       # Windows x64 BiRP AssetBundle containing the prepared avatar prefab
```

> **Security Note**: Unlike closed encrypted formats, `.avatrack` is an open, inspectable bundle for creators' own avatars, strictly loading prefab/mesh/material/animator assets — no arbitrary user C# scripts execute at runtime.

---

## 3. Export Pipeline (Inside Unity 2022.3 VCC)

When the user selects an avatar root (`VRCAvatarDescriptor`) and clicks **Export `.avatrack`**:

1. **Non-Destructive Clone**: Clones the avatar into a temporary hidden scene object (never mutates the creator's original prefab/scene).
2. **Strip VRChat-Only Runtime Components**:
   - Reads `VRCAvatarDescriptor` metadata (viseme mesh, lip-sync blendshapes, eye bones, eyelids, FX `AnimatorController`, `VRCExpressionsMenu`, `VRCExpressionParameters`) into `manifest.json` *before* stripping VRChat SDK components.
   - Removes `VRCAvatarDescriptor`, `PipelineManager`, and any non-whitelisted VRChat SDK scripts so the Unity 6 runtime loads cleanly with zero missing-script warnings.
3. **Convert `VRCPhysBone` -> UniVRM Burst SpringBones**:
   - Inspects every `VRCPhysBone` and `VRCPhysBoneCollider` on the clone.
   - Generates equivalent `AvaTrackSpringChain` / UniVRM `VRM10SpringBoneJoint` metadata + collider definitions (Sphere, Capsule, Plane) mapped to the humanoid's hands/head/chest so hand-touch collision works identically out of the box.
4. **Bake FX / Expressions Menu Metadata**:
   - Walks `VRCExpressionsMenu` recursively (toggles, radial puppets, submenus) and records parameter names, types (`Bool`, `Int`, `Float`), and default values into `manifest.json`.
   - Includes the avatar's **FX `AnimatorController`** inside `avatar.bundle` so runtime toggles (ears, glasses, outfits, emotes) drive materials, blendshapes, and GameObject toggles inside AvaTrack.
5. **Detect Face Blendshape Tier**:
   - Scans skinned meshes on the avatar and records detected capability (`PerfectSync`, `Vrcft`, `VrmDefault`) plus exact blendshape names in `manifest.json`.
6. **Build AssetBundle & Render Preview**:
   - Builds `avatar.bundle` targeting `BuildTarget.StandaloneWindows64` (Built-in Render Pipeline) with shaders (`lilToon`, `Poiyomi`, `Standard`, etc.) explicitly included in the bundle.
   - Captures a 512x512 front-bust `preview.png` and packages `manifest.json`, `preview.png`, and `avatar.bundle` into `<AvatarName>.avatrack`.

---

## 4. `VRCPhysBone` -> Burst SpringBone Conversion Table

| `VRCPhysBone` Property | UniVRM SpringBone Mapping | Notes |
| :--- | :--- | :--- |
| `rootTransform` + child chain | SpringBone joint chain | Respects `ignoreTransforms` & `endpointPosition` |
| `pull` (`0..1`) | `stiffnessForce` | Scaled curve (`pull * 2.0f` baseline, tuned via golden test avatars) |
| `spring` (`0..1`) | `dragForce` (inverse damping) | Higher `spring` -> lower damping for bouncier motion |
| `gravity` (`-1..1`) & `gravityFalloff` | `gravityPower` & `gravityDir = (0, -1, 0)` | Preserves upward/floaty hair when `gravity < 0` |
| `radius` | Joint `hitRadius` | Used for hand/head collider contact |
| `VRCPhysBoneCollider` (Sphere/Capsule) | `SpringBoneCollider` (Sphere/Capsule) | Auto-attaches hand palm/finger colliders if avatar lacks hand colliders |
| `immobile` / `limitType` | Joint stiffness boost / angle clamp | Logged in `manifest.json` conversion report if approximated |

---

## 5. Unity 2022.3 -> Unity 6 BiRP Compatibility Checklist

- **Always test with Milestone 0 Smoke Test**: Verify `lilToon` (latest 1.x/2.x) and `Poiyomi` (8.x/9.x) AssetBundles built in Unity 2022.3.22f1 load without missing shaders or broken outlines in Unity 6 BiRP.
- **Keep `ShaderVariantCollection` / Shader Warmup**: Include referenced shader keywords in the bundle so outlines, matcaps, and rim lighting do not get stripped during export.
- **Audio & Particle Safety**: Mute or cap particle/audio sources by default at load time unless explicitly triggered by an FX toggle.
