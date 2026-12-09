using System.Collections.Generic;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Core.Avatars
{
    /// <summary>
    /// ARKit 52 → VRCFaceTracking Unified Expressions (docs.vrcft.io, v5). Produces both the UE blendshape
    /// names (for avatars with UE shapes on the mesh) and the v2 parameter names VRCFaceTracking sends
    /// (for avatars whose FX animator reads FT/v2/... parameters). See docs/10-face-modes-and-look.md.
    /// </summary>
    public static class UnifiedExpressions
    {
        /// <summary>Fills <paramref name="values"/> (cleared first) with UE shape and v2 parameter values.</summary>
        public static void Compute(UnifiedFaceFrame f, Dictionary<string, float> values)
        {
            values.Clear();
            float W(ArkitBlendshape s) => f.GetWeight(s);
            void Set(string name, float v) => values[name] = v;
            void Pair(string baseName, ArkitBlendshape left, ArkitBlendshape right)
            {
                Set(baseName + "Left", W(left));
                Set(baseName + "Right", W(right));
                Set(baseName, (W(left) + W(right)) * 0.5f);
            }
            void Both(string baseName, float v) { Set(baseName + "Left", v); Set(baseName + "Right", v); Set(baseName, v); }

            // ---- Eyes
            Pair("EyeClosed", ArkitBlendshape.EyeBlinkLeft, ArkitBlendshape.EyeBlinkRight);
            Pair("EyeSquint", ArkitBlendshape.EyeSquintLeft, ArkitBlendshape.EyeSquintRight);
            Pair("EyeWide", ArkitBlendshape.EyeWideLeft, ArkitBlendshape.EyeWideRight);
            Set("EyeLookOutLeft", W(ArkitBlendshape.EyeLookOutLeft)); Set("EyeLookOutRight", W(ArkitBlendshape.EyeLookOutRight));
            Set("EyeLookInLeft", W(ArkitBlendshape.EyeLookInLeft)); Set("EyeLookInRight", W(ArkitBlendshape.EyeLookInRight));
            Set("EyeLookUpLeft", W(ArkitBlendshape.EyeLookUpLeft)); Set("EyeLookUpRight", W(ArkitBlendshape.EyeLookUpRight));
            Set("EyeLookDownLeft", W(ArkitBlendshape.EyeLookDownLeft)); Set("EyeLookDownRight", W(ArkitBlendshape.EyeLookDownRight));

            // Gaze: X is + toward the person's right, Y is + up, both -1..1.
            float lx = W(ArkitBlendshape.EyeLookInLeft) - W(ArkitBlendshape.EyeLookOutLeft);
            float rx = W(ArkitBlendshape.EyeLookOutRight) - W(ArkitBlendshape.EyeLookInRight);
            float ly = W(ArkitBlendshape.EyeLookUpLeft) - W(ArkitBlendshape.EyeLookDownLeft);
            float ry = W(ArkitBlendshape.EyeLookUpRight) - W(ArkitBlendshape.EyeLookDownRight);
            Set("EyeLeftX", lx); Set("EyeRightX", rx); Set("EyeLeftY", ly); Set("EyeRightY", ry);
            Set("EyeX", (lx + rx) * 0.5f); Set("EyeY", (ly + ry) * 0.5f);
            // EyeLid: 0..0.75 openness, 0.75..1 widen.
            float lidL = 0.75f * (1f - W(ArkitBlendshape.EyeBlinkLeft)) + 0.25f * W(ArkitBlendshape.EyeWideLeft);
            float lidR = 0.75f * (1f - W(ArkitBlendshape.EyeBlinkRight)) + 0.25f * W(ArkitBlendshape.EyeWideRight);
            Set("EyeLidLeft", lidL); Set("EyeLidRight", lidR); Set("EyeLid", (lidL + lidR) * 0.5f);

            // ---- Brows
            Both("BrowInnerUp", W(ArkitBlendshape.BrowInnerUp));
            Pair("BrowOuterUp", ArkitBlendshape.BrowOuterUpLeft, ArkitBlendshape.BrowOuterUpRight);
            Pair("BrowLowerer", ArkitBlendshape.BrowDownLeft, ArkitBlendshape.BrowDownRight);
            Set("BrowPinchLeft", W(ArkitBlendshape.BrowDownLeft) * 0.5f); Set("BrowPinchRight", W(ArkitBlendshape.BrowDownRight) * 0.5f);
            Pair("BrowDown", ArkitBlendshape.BrowDownLeft, ArkitBlendshape.BrowDownRight);
            Set("BrowUpLeft", Mathf.Max(W(ArkitBlendshape.BrowInnerUp), W(ArkitBlendshape.BrowOuterUpLeft)));
            Set("BrowUpRight", Mathf.Max(W(ArkitBlendshape.BrowInnerUp), W(ArkitBlendshape.BrowOuterUpRight)));
            Set("BrowUp", (values["BrowUpLeft"] + values["BrowUpRight"]) * 0.5f);
            Set("BrowExpressionLeft", values["BrowUpLeft"] - W(ArkitBlendshape.BrowDownLeft));
            Set("BrowExpressionRight", values["BrowUpRight"] - W(ArkitBlendshape.BrowDownRight));

            // ---- Nose, cheeks
            Pair("NoseSneer", ArkitBlendshape.NoseSneerLeft, ArkitBlendshape.NoseSneerRight);
            Pair("CheekSquint", ArkitBlendshape.CheekSquintLeft, ArkitBlendshape.CheekSquintRight);
            Both("CheekPuff", W(ArkitBlendshape.CheekPuff));

            // ---- Jaw
            Set("JawOpen", W(ArkitBlendshape.JawOpen));
            Set("MouthClosed", W(ArkitBlendshape.MouthClose));
            Set("JawLeft", W(ArkitBlendshape.JawLeft)); Set("JawRight", W(ArkitBlendshape.JawRight));
            Set("JawForward", W(ArkitBlendshape.JawForward));
            Set("JawX", W(ArkitBlendshape.JawRight) - W(ArkitBlendshape.JawLeft));
            Set("JawZ", W(ArkitBlendshape.JawForward));

            // ---- Lips
            float funnel = W(ArkitBlendshape.MouthFunnel), pucker = W(ArkitBlendshape.MouthPucker);
            foreach (string part in new[] { "Upper", "Lower" })
            {
                Both("LipFunnel" + part, funnel);
                Both("LipPucker" + part, pucker);
            }
            Set("LipFunnel", funnel); Set("LipPucker", pucker);
            Both("LipSuckUpper", W(ArkitBlendshape.MouthRollUpper));
            Both("LipSuckLower", W(ArkitBlendshape.MouthRollLower));
            Set("LipSuck", (W(ArkitBlendshape.MouthRollUpper) + W(ArkitBlendshape.MouthRollLower)) * 0.5f);

            // ---- Mouth
            Pair("MouthUpperUp", ArkitBlendshape.MouthUpperUpLeft, ArkitBlendshape.MouthUpperUpRight);
            Pair("MouthLowerDown", ArkitBlendshape.MouthLowerDownLeft, ArkitBlendshape.MouthLowerDownRight);
            Pair("MouthCornerPull", ArkitBlendshape.MouthSmileLeft, ArkitBlendshape.MouthSmileRight);
            Set("MouthCornerSlantLeft", W(ArkitBlendshape.MouthSmileLeft) * 0.5f); Set("MouthCornerSlantRight", W(ArkitBlendshape.MouthSmileRight) * 0.5f);
            Pair("MouthSmile", ArkitBlendshape.MouthSmileLeft, ArkitBlendshape.MouthSmileRight);
            Pair("MouthFrown", ArkitBlendshape.MouthFrownLeft, ArkitBlendshape.MouthFrownRight);
            Pair("MouthSad", ArkitBlendshape.MouthFrownLeft, ArkitBlendshape.MouthFrownRight);
            Pair("MouthStretch", ArkitBlendshape.MouthStretchLeft, ArkitBlendshape.MouthStretchRight);
            Pair("MouthDimple", ArkitBlendshape.MouthDimpleLeft, ArkitBlendshape.MouthDimpleRight);
            Pair("MouthPress", ArkitBlendshape.MouthPressLeft, ArkitBlendshape.MouthPressRight);
            Set("MouthUpperLeft", W(ArkitBlendshape.MouthLeft)); Set("MouthLowerLeft", W(ArkitBlendshape.MouthLeft));
            Set("MouthUpperRight", W(ArkitBlendshape.MouthRight)); Set("MouthLowerRight", W(ArkitBlendshape.MouthRight));
            Set("MouthLeft", W(ArkitBlendshape.MouthLeft)); Set("MouthRight", W(ArkitBlendshape.MouthRight));
            Set("MouthX", W(ArkitBlendshape.MouthRight) - W(ArkitBlendshape.MouthLeft));
            Set("MouthRaiserUpper", W(ArkitBlendshape.MouthShrugUpper));
            Set("MouthRaiserLower", W(ArkitBlendshape.MouthShrugLower));
            Set("MouthOpen", (values["MouthUpperUp"] + values["MouthLowerDown"]) * 0.5f);
            Set("SmileSadLeft", W(ArkitBlendshape.MouthSmileLeft) - W(ArkitBlendshape.MouthFrownLeft));
            Set("SmileSadRight", W(ArkitBlendshape.MouthSmileRight) - W(ArkitBlendshape.MouthFrownRight));
            Set("SmileSad", (values["SmileSadLeft"] + values["SmileSadRight"]) * 0.5f);

            // ---- Tongue
            Set("TongueOut", W(ArkitBlendshape.TongueOut));
        }

        /// <summary>
        /// The UE / v2 key an avatar name refers to: strips any prefix up to "v2/" (FT/v2/, OSCm/Proxy/FT/v2/)
        /// and returns null for names that aren't face tracking parameters.
        /// </summary>
        public static string ParameterKey(string parameterName)
        {
            if (string.IsNullOrEmpty(parameterName)) return null;
            int i = parameterName.LastIndexOf("v2/", System.StringComparison.Ordinal);
            return i < 0 ? null : parameterName.Substring(i + 3);
        }

        /// <summary>Tracking-status booleans VRCFaceTracking sets on avatars.</summary>
        public static readonly string[] StatusParameters = { "EyeTrackingActive", "ExpressionTrackingActive", "LipTrackingActive" };

        /// <summary>
        /// Binary parameters: bit <paramref name="bit"/> (1, 2, 4, …) of a value quantised to <paramref name="bitCount"/> bits.
        /// The sign goes to a separate "Negative" bool.
        /// </summary>
        public static bool BinaryBit(float value, int bit, int bitCount)
        {
            int steps = (1 << bitCount) - 1;
            int q = Mathf.RoundToInt(Mathf.Clamp01(Mathf.Abs(value)) * steps);
            return (q & bit) != 0;
        }
    }
}
