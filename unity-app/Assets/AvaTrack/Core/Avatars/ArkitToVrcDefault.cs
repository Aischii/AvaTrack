using AvaTrack.Core.Tracking;

namespace AvaTrack.Core.Avatars
{
    /// <summary>
    /// Tier-3 mapping for VRChat-style avatars that expose stock blendshapes
    /// (<c>Blink_L</c>, <c>Joy</c>, <c>A</c>/<c>I</c>/<c>U</c>/<c>E</c>/<c>O</c>, <c>vrc.v_*</c>) instead of
    /// the full ARKit 52. Reuses the already-computed <see cref="VrmExpressionWeights"/> so the
    /// translation lives in one place.
    /// </summary>
    public static class ArkitToVrcDefault
    {
        /// <summary>
        /// Resolves a stock blendshape name to its synthesized weight.
        /// Returns false when the name is not part of the default expression set.
        /// </summary>
        public static bool TryGetWeight(string blendshapeName, in VrmExpressionWeights weights, out float weight)
        {
            weight = 0f;
            if (string.IsNullOrWhiteSpace(blendshapeName))
            {
                return false;
            }

            switch (ArkitBlendshapeNames.NormalizeName(blendshapeName))
            {
                case "blinkl":
                case "blinkleft":
                case "eyeblinkleft":
                    weight = weights.BlinkLeft;
                    return true;

                case "blinkr":
                case "blinkright":
                case "eyeblinkright":
                    weight = weights.BlinkRight;
                    return true;

                case "blink":
                case "eyeblink":
                    weight = weights.Blink;
                    return true;

                case "joy":
                case "happy":
                    weight = weights.Happy;
                    return true;

                case "angry":
                    weight = weights.Angry;
                    return true;

                case "sorrow":
                case "sad":
                    weight = weights.Sad;
                    return true;

                case "fun":
                    // VRChat's "Fun" reads as a relaxed, upbeat idle.
                    weight = weights.Relaxed;
                    return true;

                case "relaxed":
                    weight = weights.Relaxed;
                    return true;

                case "a":
                case "aa":
                case "vrc.vaa":
                case "vrc.va":
                case "vrcvaa":
                case "vrcva":
                    weight = weights.Aa;
                    return true;

                case "i":
                case "ih":
                case "vrc.vih":
                case "vrc.vi":
                case "vrcvih":
                case "vrcvi":
                    weight = weights.Ih;
                    return true;

                case "u":
                case "ou":
                case "vrc.vou":
                case "vrc.vu":
                case "vrcvou":
                case "vrcvu":
                    weight = weights.Ou;
                    return true;

                case "e":
                case "ee":
                case "vrc.vee":
                case "vrc.ve":
                case "vrcvee":
                case "vrcve":
                    weight = weights.Ee;
                    return true;

                case "o":
                case "oh":
                case "vrc.voh":
                case "vrc.vo":
                case "vrcvoh":
                case "vrcvo":
                    weight = weights.Oh;
                    return true;

                default:
                    return false;
            }
        }
    }
}
