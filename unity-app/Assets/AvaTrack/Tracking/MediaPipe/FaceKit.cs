using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Tracking.MediaPipe
{
    /// <summary>
    /// Tracking Kit face solving from MediaPipe face points (docs/09): gaze from the iris inside the eye opening,
    /// a blink stabilizer for a far-turned eye, and a head-pose cross-check that rejects single-frame glitches.
    /// Works on the unmirrored image; results are expressed as ARKit weights so mirroring stays in one place.
    /// </summary>
    public static class FaceKit
    {
        /// <summary>Face mesh indices kept per sample (needs the iris model: 478 points).</summary>
        public static readonly int[] KeyIndices =
        {
            33, 133, 159, 145, 468,   // person's right eye: outer, inner, upper lid, lower lid, iris centre
            263, 362, 386, 374, 473,  // person's left eye: outer, inner, upper lid, lower lid, iris centre
            1, 152, 10,               // nose tip, chin, forehead
        };

        public const int ROuter = 0, RInner = 1, RUpper = 2, RLower = 3, RIris = 4;
        public const int LOuter = 5, LInner = 6, LUpper = 7, LLower = 8, LIris = 9;
        public const int Nose = 10, Chin = 11, Forehead = 12;

        /// <summary>Share of the look weights taken from the iris geometry (the rest stays MediaPipe's).</summary>
        public const float GazeGeometryShare = 0.6f;
        public const float HorizontalGain = 2.2f, VerticalGain = 3.4f;

        /// <summary>
        /// Iris offset inside each eye (x: + = toward image right = the person's left; y: + = down), in half eye widths.
        /// </summary>
        public static void IrisOffsets(Vector3[] k, out Vector2 right, out Vector2 left)
        {
            right = Offset(k[ROuter], k[RInner], k[RUpper], k[RLower], k[RIris]);
            left = Offset(k[LOuter], k[LInner], k[LUpper], k[LLower], k[LIris]);
        }

        private static Vector2 Offset(Vector3 outer, Vector3 inner, Vector3 upper, Vector3 lower, Vector3 iris)
        {
            float half = Mathf.Max(1e-4f, Mathf.Abs(inner.x - outer.x) * 0.5f);
            float cx = (outer.x + inner.x) * 0.5f;
            float cy = (upper.y + lower.y) * 0.5f;
            return new Vector2((iris.x - cx) / half, (iris.y - cy) / half);
        }

        /// <summary>Blends iris-derived look weights into <paramref name="w"/> while the eyes are open.</summary>
        public static void ApplyGaze(Vector3[] k, float[] w)
        {
            if (k == null || w == null) return;
            IrisOffsets(k, out Vector2 r, out Vector2 l);
            float h = (r.x + l.x) * 0.5f * HorizontalGain;   // eyes move together; averaging halves the noise
            float v = (r.y + l.y) * 0.5f * VerticalGain;

            // Looking to the person's left: left eye looks out, right eye looks in.
            float toLeft = Mathf.Clamp01(h), toRight = Mathf.Clamp01(-h);
            float down = Mathf.Clamp01(v), up = Mathf.Clamp01(-v);
            Blend(w, ArkitBlendshape.EyeLookOutLeft, toLeft, ArkitBlendshape.EyeBlinkLeft);
            Blend(w, ArkitBlendshape.EyeLookInRight, toLeft, ArkitBlendshape.EyeBlinkRight);
            Blend(w, ArkitBlendshape.EyeLookInLeft, toRight, ArkitBlendshape.EyeBlinkLeft);
            Blend(w, ArkitBlendshape.EyeLookOutRight, toRight, ArkitBlendshape.EyeBlinkRight);
            Blend(w, ArkitBlendshape.EyeLookDownLeft, down, ArkitBlendshape.EyeBlinkLeft);
            Blend(w, ArkitBlendshape.EyeLookDownRight, down, ArkitBlendshape.EyeBlinkRight);
            Blend(w, ArkitBlendshape.EyeLookUpLeft, up, ArkitBlendshape.EyeBlinkLeft);
            Blend(w, ArkitBlendshape.EyeLookUpRight, up, ArkitBlendshape.EyeBlinkRight);
        }

        private static void Blend(float[] w, ArkitBlendshape look, float geo, ArkitBlendshape blink)
        {
            if (w[(int)blink] > 0.5f) return; // closing eye: the iris is hidden, keep the model's value
            w[(int)look] = Mathf.Lerp(w[(int)look], geo, GazeGeometryShare);
        }

        /// <summary>
        /// When the head turns far, the far eye is foreshortened and MediaPipe flickers its blink: copy the near eye.
        /// The far eye is the one that looks narrower in the image (no yaw sign needed).
        /// </summary>
        public static void StabilizeBlink(Vector3[] k, float[] w, float narrowRatio = 0.6f)
        {
            if (k == null || w == null) return;
            float wr = Vector2.Distance(k[ROuter], k[RInner]);
            float wl = Vector2.Distance(k[LOuter], k[LInner]);
            if (wr <= 0f || wl <= 0f) return;
            if (wr / wl < narrowRatio) w[(int)ArkitBlendshape.EyeBlinkRight] = w[(int)ArkitBlendshape.EyeBlinkLeft];
            else if (wl / wr < narrowRatio) w[(int)ArkitBlendshape.EyeBlinkLeft] = w[(int)ArkitBlendshape.EyeBlinkRight];
        }

        /// <summary>Eyes this close together are treated as one value, so they never half-wink by accident.</summary>
        public const float MatchEyesWithin = 0.25f;

        public static void MatchEyes(float[] w)
        {
            float l = w[(int)ArkitBlendshape.EyeBlinkLeft], r = w[(int)ArkitBlendshape.EyeBlinkRight];
            if (Mathf.Abs(l - r) >= MatchEyesWithin) return;
            float avg = (l + r) * 0.5f;
            w[(int)ArkitBlendshape.EyeBlinkLeft] = w[(int)ArkitBlendshape.EyeBlinkRight] = avg;
        }

        /// <summary>
        /// Webcam blink rarely reaches 1 and hovers above 0 when open: anything under 0.1 is open, 0.6+ is closed.
        /// Applied after calibration (resting eyes are already near zero).
        /// </summary>
        public static float EyeOpenCorrection(float blink) => Mathf.Clamp01((blink - 0.1f) / 0.5f);

        /// <summary>Head rotation from face points (landmark space; only its frame-to-frame change is used).</summary>
        public static bool GeometricHead(Vector3[] k, float aspect, out Quaternion rotation)
        {
            rotation = Quaternion.identity;
            if (k == null) return false;
            Vector3 P(int i) => new Vector3(k[i].x * aspect, k[i].y, k[i].z * aspect);
            Vector3 across = P(LOuter) - P(ROuter);
            Vector3 down = P(Chin) - P(Forehead);
            Vector3 forward = Vector3.Cross(across, down);
            if (forward.sqrMagnitude < 1e-10f || down.sqrMagnitude < 1e-10f) return false;
            rotation = Quaternion.LookRotation(forward, -down);
            return true;
        }

        /// <summary>
        /// Rejects head-rotation spikes: a jump of more than <see cref="SpikeDegrees"/> in one frame that the head
        /// built from the face points doesn't show at all is a glitch, so only a fifth of it is taken. Ordinary
        /// motion, including nods (which barely change the 2D points), always passes.
        /// </summary>
        public sealed class HeadGuard
        {
            private Quaternion _prevModel, _prevGeo, _prevOut;
            private bool _have;
            public int Rejected { get; private set; }
            public const float SpikeDegrees = 15f;

            public Quaternion Filter(Quaternion model, bool haveGeo, Quaternion geo)
            {
                if (!_have || !haveGeo)
                {
                    _have = haveGeo;
                    _prevModel = model; _prevGeo = geo; _prevOut = model;
                    return model;
                }
                float dModel = Quaternion.Angle(_prevModel, model);
                float dGeo = Quaternion.Angle(_prevGeo, geo);
                _prevModel = model;
                _prevGeo = geo;
                Quaternion result = model;
                if (dModel > SpikeDegrees && dGeo < 2f)
                {
                    result = Quaternion.Slerp(_prevOut, model, 0.2f);
                    Rejected++;
                }
                _prevOut = result;
                return result;
            }

            public void Reset() => _have = false;
        }
    }
}
