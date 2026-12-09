using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Core.Avatars
{
    /// <summary>
    /// VRM 1.0 preset expression weights synthesized from the 52-ARKit face bus.
    /// These map 1:1 onto <c>ExpressionPreset</c> names used by UniVRM's runtime expression API.
    /// </summary>
    public struct VrmExpressionWeights
    {
        public float BlinkLeft;
        public float BlinkRight;
        public float Blink;
        public float Aa;
        public float Ih;
        public float Ou;
        public float Ee;
        public float Oh;
        public float Happy;
        public float Angry;
        public float Sad;
        public float Relaxed;
        public float Surprised;
        public float LookUp;
        public float LookDown;
        public float LookLeft;
        public float LookRight;

        public void ClampAll()
        {
            BlinkLeft = Mathf.Clamp01(BlinkLeft);
            BlinkRight = Mathf.Clamp01(BlinkRight);
            Blink = Mathf.Clamp01(Blink);
            Aa = Mathf.Clamp01(Aa);
            Ih = Mathf.Clamp01(Ih);
            Ou = Mathf.Clamp01(Ou);
            Ee = Mathf.Clamp01(Ee);
            Oh = Mathf.Clamp01(Oh);
            Happy = Mathf.Clamp01(Happy);
            Angry = Mathf.Clamp01(Angry);
            Sad = Mathf.Clamp01(Sad);
            Relaxed = Mathf.Clamp01(Relaxed);
            Surprised = Mathf.Clamp01(Surprised);
            LookUp = Mathf.Clamp01(LookUp);
            LookDown = Mathf.Clamp01(LookDown);
            LookLeft = Mathf.Clamp01(LookLeft);
            LookRight = Mathf.Clamp01(LookRight);
        }
    }

    /// <summary>
    /// Tier 3 of docs/03 §7: turns 52 ARKit channels into VRM/VRChat-default expression + viseme weights.
    /// Pure math, no Unity scene access — verified independently of any avatar.
    /// </summary>
    public static class ArkitToVrmExpression
    {
        public static VrmExpressionWeights Synthesize(UnifiedFaceFrame frame)
        {
            var w = new VrmExpressionWeights();
            if (frame == null)
            {
                return w;
            }

            float blinkL = W(frame, ArkitBlendshape.EyeBlinkLeft);
            float blinkR = W(frame, ArkitBlendshape.EyeBlinkRight);
            float jawOpen = W(frame, ArkitBlendshape.JawOpen);
            float funnel = W(frame, ArkitBlendshape.MouthFunnel);
            float pucker = W(frame, ArkitBlendshape.MouthPucker);
            float smileL = W(frame, ArkitBlendshape.MouthSmileLeft);
            float smileR = W(frame, ArkitBlendshape.MouthSmileRight);
            float frownL = W(frame, ArkitBlendshape.MouthFrownLeft);
            float frownR = W(frame, ArkitBlendshape.MouthFrownRight);
            float stretchL = W(frame, ArkitBlendshape.MouthStretchLeft);
            float stretchR = W(frame, ArkitBlendshape.MouthStretchRight);
            float browDownL = W(frame, ArkitBlendshape.BrowDownLeft);
            float browDownR = W(frame, ArkitBlendshape.BrowDownRight);
            float browInnerUp = W(frame, ArkitBlendshape.BrowInnerUp);
            float browOuterUpL = W(frame, ArkitBlendshape.BrowOuterUpLeft);
            float browOuterUpR = W(frame, ArkitBlendshape.BrowOuterUpRight);
            float eyeWideL = W(frame, ArkitBlendshape.EyeWideLeft);
            float eyeWideR = W(frame, ArkitBlendshape.EyeWideRight);
            float squintL = W(frame, ArkitBlendshape.EyeSquintLeft);
            float squintR = W(frame, ArkitBlendshape.EyeSquintRight);

            float smileAvg = (smileL + smileR) * 0.5f;
            float frownAvg = (frownL + frownR) * 0.5f;
            float stretchAvg = (stretchL + stretchR) * 0.5f;

            // --- Blink: VRM has side-specific and combined presets.
            w.BlinkLeft = blinkL;
            w.BlinkRight = blinkR;
            w.Blink = Mathf.Max(blinkL, blinkR);

            // --- Visemes (A / I / U / E / O), shaped the way uLipSync -> VRM adapters conventionally do.
            // A = open jaw, U = puckered, O = funneled, I = widened, E = stretched/half-open.
            // One mouth, one vowel at a time: how far the mouth opens sets the total, the lip shape decides how
            // it splits between the five, so they never stack up to several shapes at full strength.
            float round = Mathf.Max(pucker, funnel);
            float wide = Mathf.Max(stretchAvg, smileAvg * 0.5f);
            float amount = Mathf.Clamp01(Mathf.Max(jawOpen, Mathf.Max(round * 0.9f, wide * 0.5f)));
            float sA = jawOpen * (1f - round) * (1f - wide);
            float sO = funnel * (0.3f + jawOpen);
            float sU = pucker * (1.2f - jawOpen);
            float sI = wide * (1f - jawOpen);
            float sE = wide * jawOpen;
            float sum = sA + sO + sU + sI + sE;
            if (sum > 1e-4f && amount > 0f)
            {
                float k = amount / sum;
                w.Aa = Mathf.Clamp01(sA * k);
                w.Oh = Mathf.Clamp01(sO * k);
                w.Ou = Mathf.Clamp01(sU * k);
                w.Ih = Mathf.Clamp01(sI * k);
                w.Ee = Mathf.Clamp01(sE * k);
            }

            // --- Emotions.
            w.Happy = Mathf.Clamp01(smileAvg * 0.75f + (squintL + squintR) * 0.125f);
            w.Angry = Mathf.Clamp01((browDownL + browDownR) * 0.4f + frownAvg * 0.25f);
            w.Sad = Mathf.Clamp01(frownAvg * 0.6f + browInnerUp * 0.45f);
            // Surprise needs raised brows or wide eyes; an open mouth only strengthens it (talking is not surprise).
            float browsUp = Mathf.Max(browInnerUp, (browOuterUpL + browOuterUpR) * 0.5f);
            float wideEyes = (eyeWideL + eyeWideR) * 0.5f;
            w.Surprised = Mathf.Clamp01((browsUp * 0.7f + wideEyes * 0.3f) * (0.6f + 0.4f * jawOpen));

            // Relaxed is the residual calm state: only meaningful when the face is not doing anything else.
            float arousal = Mathf.Max(Mathf.Max(w.Happy, w.Angry), Mathf.Max(w.Sad, w.Surprised));
            w.Relaxed = Mathf.Clamp01(0.35f * (1f - arousal));

            // --- Gaze: VRM looks are whole-head-eye presets, so combine the two eyes that agree.
            w.LookUp = Avg(frame, ArkitBlendshape.EyeLookUpLeft, ArkitBlendshape.EyeLookUpRight);
            w.LookDown = Avg(frame, ArkitBlendshape.EyeLookDownLeft, ArkitBlendshape.EyeLookDownRight);
            w.LookLeft = AvgBoth(
                W(frame, ArkitBlendshape.EyeLookOutLeft),
                W(frame, ArkitBlendshape.EyeLookInRight));
            w.LookRight = AvgBoth(
                W(frame, ArkitBlendshape.EyeLookOutRight),
                W(frame, ArkitBlendshape.EyeLookInLeft));

            w.ClampAll();
            return w;
        }

        private static float W(UnifiedFaceFrame frame, ArkitBlendshape shape) => frame.GetWeight(shape);

        private static float Avg(UnifiedFaceFrame frame, ArkitBlendshape a, ArkitBlendshape b)
        {
            return (frame.GetWeight(a) + frame.GetWeight(b)) * 0.5f;
        }

        private static float AvgBoth(float a, float b) => (a + b) * 0.5f;
    }
}
