# 10 — Face modes (Standard, Perfect Sync, VRCFT) and Look

How the tracked face reaches an avatar, and how the studio lights toon shaders. Roadmap: [07 §3.5](07-roadmap.md).

## Face modes

Tracking always produces the 52 ARKit values, whichever input is used (webcam, OpenSeeFace, iPhone, VMC or microphone). The adapter then turns them into whatever the avatar was built for.

| Mode | Avatar has | What AvaTrack writes | Detected by |
|---|---|---|---|
| **Standard** | VRM presets or stock VRChat shapes (`A I U E O`, `Blink_L`, `Joy`, `vrc.v_aa`, …) | Synthesised expressions (`ArkitToVrmExpression`): one shared vowel, blinks, emotions, look | Always available |
| **Perfect Sync** | The 52 ARKit blendshapes (`eyeBlinkLeft`, `jawOpen`, …) | Each ARKit value straight onto its shape (`UsesDirectBlendshapes`) | ≥ 35 of 52 names on the face mesh |
| **VRCFT** | A VRCFaceTracking setup: FX animator with `…v2/…` parameters, or Unified Expressions shapes | Parameters the way VRCFaceTracking would, otherwise UE blendshapes (`VrcftDriver`) | Any `v2/` animator parameter, ≥ 8 UE shape names, or UE-only marker shapes |

**Auto** picks Perfect Sync, then VRCFT, then Standard. The Face tab can force a mode, saved per avatar in `faceMapping.modeOverride`. A mode the avatar can't do falls back to the detected one.

VRCFT is tested with synthetic avatars only. It still needs a check on a real avatar built with Jerry's templates.

**Expression hotkeys** sit on top of every mode: a key toggles one of the avatar's own expressions, stored per avatar in the profile's `hotkeys` list.

### VRCFT details

[VRCFaceTracking](https://github.com/benaclejames/VRCFaceTracking) (Apache-2.0) sends **Unified Expressions** values to VRChat avatars as expression parameters. Avatar creators wire them up with templates such as [Jerry's VRCFT Templates](https://github.com/Adjerry91/VRCFaceTracking-Templates) (MIT). `.avatrack` exports keep the FX controller, so AvaTrack can play the same role VRCFaceTracking does.

`UnifiedExpressions.Compute` maps ARKit 52 to Unified Expressions v5 names:

| Unified Expressions | From ARKit |
|---|---|
| `EyeClosed*`, `EyeSquint*`, `EyeWide*`, `EyeLook*` | `eyeBlink*`, `eyeSquint*`, `eyeWide*`, `eyeLook*` |
| `EyeLeftX/Y`, `EyeRightX/Y`, `EyeX/Y` (−1..1, X + = the person's right, Y + = up) | look in/out/up/down differences |
| `EyeLid*` (0–0.75 openness, 0.75–1 widen) | `0.75·(1 − blink) + 0.25·wide` |
| `BrowInnerUp`, `BrowOuterUp*`, `BrowLowerer*`, `BrowPinch*`, `BrowUp*`, `BrowDown*`, `BrowExpression*` | brow channels |
| `NoseSneer*`, `CheekSquint*`, `CheekPuff*` | same |
| `JawOpen`, `MouthClosed`, `JawLeft/Right/Forward`, `JawX`, `JawZ` | jaw channels, `mouthClose` |
| `LipFunnel*`, `LipPucker*`, `LipSuckUpper/Lower` | `mouthFunnel`, `mouthPucker`, `mouthRollUpper/Lower` |
| `MouthUpperUp*`, `MouthLowerDown*`, `MouthCornerPull*`, `MouthCornerSlant*`, `MouthSmile*`, `MouthFrown*`, `MouthSad*`, `MouthStretch*`, `MouthDimple*`, `MouthPress*`, `MouthUpper/LowerLeft/Right`, `MouthX`, `MouthRaiserUpper/Lower`, `MouthOpen`, `SmileSad*` | mouth channels |
| `TongueOut` | `tongueOut` |

ARKit has no source for UE's finer shapes, so these stay at 0:
- Tongue direction.
- Nasal dilation.
- Jaw clench.
- Pupil size.

Parameters:
- **Float**: any float parameter whose name contains `v2/` (`FT/v2/JawOpen`, `OSCm/Proxy/FT/v2/JawOpen`, `v2/JawOpen`). It gets the value for the name after `v2/`.
- **Binary**: bool parameters `<name>1`, `<name>2`, `<name>4`, `<name>8`, … carry the value quantised to that many bits. `<name>Negative` carries the sign.
- **Status**: `EyeTrackingActive`, `ExpressionTrackingActive` and `LipTrackingActive` are set to true.

Without any `v2/` parameters, UE-named blendshapes on the mesh with the most UE names are written directly.

## Look

AvaTrack uses Unity's Built-in pipeline. Avatars keep their own shaders:
- **lilToon** ([lilToon](https://github.com/lilxyzw/lilToon), MIT) for VRChat exports.
- **MToon** for VRM.

We don't fork shaders. The [NiloCat toon example](https://github.com/ColinLeung-NiloCat/UnityURPToonLitShaderExample) (MIT) is URP-only and can't run here. Its look mostly comes from the light setup, and `StudioLook` provides that:

- **Three lights:** key (soft shadows), fill (no shadows, cool) and a rim from behind (no shadows, white). Flat ambient.
- **Presets:**

  | Preset | Key | Fill | Rim | Ambient |
  |---|---|---|---|---|
  | Studio | 1.0 | 0.35 | 0.8 | 0.55 |
  | Soft | 0.8 | 0.55 | 0.35 | 0.70 |
  | Dramatic | 1.25 | 0.10 | 1.4 | 0.35 |
  | Flat | 0.6 | 0 | 0 | 0.85 |

- **Rim light** slider: 0–200 % of the preset's rim.
- **Shadow floor / highlight ceiling:** set lilToon's `_LightMinLimit` and `_LightMaxLimit` on every avatar material, so faces don't go grey in shadow or white in strong light.
- **Outline width:** scales `_OutlineWidth` (lilToon, MToon 0.x) and `_OutlineWidthFactor` (MToon 1.0) from each material's own value.
- **Saving and undo:** settings are global and remembered. Original material values are restored when another avatar loads.

**Not done:** bloom and colour grading need a post-processing package, which isn't in the project yet. A NiloCat-style custom shader for VRM (cel ramp, screen-space outline, face SDF shadow) is a possible later step.
