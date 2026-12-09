using UnityEngine;

namespace AvaTrack.Core.Tracking
{
    /// <summary>
    /// Tones webcam expressions down: values near rest read as 0, small values are softened, full
    /// expressions still reach 100%, then a user strength scales the result.
    /// </summary>
    public static class FaceShaping
    {
        public const float Knee = 0.06f;
        public const float Exponent = 1.35f;

        public static float Shape(float value, float strength)
        {
            if (value <= Knee) return 0f;
            float x = Mathf.Clamp01((value - Knee) / (1f - Knee));
            return Mathf.Clamp01(Mathf.Pow(x, Exponent) * strength);
        }

        public static void Apply(float[] blendshapes, float strength)
        {
            for (int i = 0; i < blendshapes.Length; i++) blendshapes[i] = Shape(blendshapes[i], strength);
        }
    }
}
