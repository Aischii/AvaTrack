using System;
using UnityEngine;

namespace AvaTrack.Core.Tracking
{
    /// <summary>
    /// Adaptive 1-Euro low-pass filter for jitter-free VTuber tracking with low latency on fast motion.
    /// </summary>
    public sealed class OneEuroFilter
    {
        private bool _initialized;
        private double _lastTime;
        private float _prevValue;
        private float _prevDeriv;

        public float MinCutoff { get; set; }
        public float Beta { get; set; }
        public float DerivCutoff { get; set; }

        public OneEuroFilter(float minCutoff = 1.5f, float beta = 0.45f, float derivCutoff = 1.0f)
        {
            MinCutoff = Mathf.Max(0.01f, minCutoff);
            Beta = Mathf.Max(0f, beta);
            DerivCutoff = Mathf.Max(0.01f, derivCutoff);
        }

        public static (float minCutoff, float beta, float derivCutoff) FromResponsiveness(ResponsivenessPreset preset)
        {
            return preset switch
            {
                ResponsivenessPreset.Realtime => (2.5f, 0.80f, 1.0f),
                ResponsivenessPreset.Snappy => (1.5f, 0.45f, 1.0f),
                ResponsivenessPreset.Smooth => (0.8f, 0.15f, 1.0f),
                ResponsivenessPreset.Slow => (0.4f, 0.05f, 1.0f),
                ResponsivenessPreset.Smoothest => (0.25f, 0.02f, 1.0f),
                _ => (1.5f, 0.45f, 1.0f)
            };
        }

        public void ApplyPreset(ResponsivenessPreset preset)
        {
            var (minCutoff, beta, derivCutoff) = FromResponsiveness(preset);
            MinCutoff = minCutoff;
            Beta = beta;
            DerivCutoff = derivCutoff;
        }

        public void Reset()
        {
            _initialized = false;
            _lastTime = 0;
            _prevValue = 0f;
            _prevDeriv = 0f;
        }

        public float Filter(float value, double timestampSeconds)
        {
            if (!_initialized)
            {
                _initialized = true;
                _lastTime = timestampSeconds;
                _prevValue = value;
                _prevDeriv = 0f;
                return value;
            }

            double dt = timestampSeconds - _lastTime;
            if (dt <= 1e-6)
            {
                return _prevValue;
            }

            _lastTime = timestampSeconds;
            float rate = (float)(1.0 / dt);

            float dValue = (value - _prevValue) * rate;
            float alphaDeriv = ComputeAlpha(rate, DerivCutoff);
            float smoothedDeriv = Mathf.Lerp(_prevDeriv, dValue, alphaDeriv);
            _prevDeriv = smoothedDeriv;

            float cutoff = MinCutoff + Beta * Mathf.Abs(smoothedDeriv);
            float alpha = ComputeAlpha(rate, cutoff);
            float filtered = Mathf.Lerp(_prevValue, value, alpha);
            _prevValue = filtered;
            return filtered;
        }

        private static float ComputeAlpha(float rate, float cutoff)
        {
            float tau = 1.0f / (2.0f * Mathf.PI * cutoff);
            float te = 1.0f / rate;
            return 1.0f / (1.0f + tau / te);
        }
    }

    public sealed class OneEuroFilterVector3
    {
        private readonly OneEuroFilter _x;
        private readonly OneEuroFilter _y;
        private readonly OneEuroFilter _z;

        public OneEuroFilterVector3(float minCutoff = 1.5f, float beta = 0.45f, float derivCutoff = 1.0f)
        {
            _x = new OneEuroFilter(minCutoff, beta, derivCutoff);
            _y = new OneEuroFilter(minCutoff, beta, derivCutoff);
            _z = new OneEuroFilter(minCutoff, beta, derivCutoff);
        }

        public void ApplyPreset(ResponsivenessPreset preset)
        {
            _x.ApplyPreset(preset);
            _y.ApplyPreset(preset);
            _z.ApplyPreset(preset);
        }

        public void Reset()
        {
            _x.Reset();
            _y.Reset();
            _z.Reset();
        }

        public Vector3 Filter(Vector3 value, double timestampSeconds)
        {
            return new Vector3(
                _x.Filter(value.x, timestampSeconds),
                _y.Filter(value.y, timestampSeconds),
                _z.Filter(value.z, timestampSeconds));
        }
    }

    /// <summary>
    /// Rotation-aware 1-Euro filter: the speed term is the angular velocity (rad/s) of the whole rotation and
    /// the output moves by slerp, so all axes share one cutoff and nothing wobbles between components
    /// (the old filter smoothed x/y/z/w separately and renormalised).
    /// </summary>
    public sealed class OneEuroFilterQuaternion
    {
        private bool _initialized;
        private double _lastTime;
        private Quaternion _prev = Quaternion.identity;
        private float _prevSpeed;

        public float MinCutoff { get; set; }
        public float Beta { get; set; }
        public float DerivCutoff { get; set; }

        public OneEuroFilterQuaternion(float minCutoff = 1.5f, float beta = 0.45f, float derivCutoff = 1.0f)
        {
            MinCutoff = Mathf.Max(0.01f, minCutoff);
            Beta = Mathf.Max(0f, beta);
            DerivCutoff = Mathf.Max(0.01f, derivCutoff);
        }

        public void ApplyPreset(ResponsivenessPreset preset)
        {
            var (minCutoff, beta, derivCutoff) = OneEuroFilter.FromResponsiveness(preset);
            MinCutoff = minCutoff;
            Beta = beta;
            DerivCutoff = derivCutoff;
        }

        public void Reset()
        {
            _initialized = false;
            _lastTime = 0;
            _prev = Quaternion.identity;
            _prevSpeed = 0f;
        }

        public Quaternion Filter(Quaternion value, double timestampSeconds)
        {
            value = Normalize(value);
            if (!_initialized)
            {
                _initialized = true;
                _lastTime = timestampSeconds;
                _prev = value;
                _prevSpeed = 0f;
                return value;
            }

            double dt = timestampSeconds - _lastTime;
            if (dt <= 1e-6) return _prev;
            _lastTime = timestampSeconds;
            float rate = (float)(1.0 / dt);

            float angleRad = Quaternion.Angle(_prev, value) * Mathf.Deg2Rad;
            float speed = angleRad * rate;
            _prevSpeed = Mathf.Lerp(_prevSpeed, speed, Alpha(rate, DerivCutoff));

            float cutoff = MinCutoff + Beta * _prevSpeed;
            _prev = Quaternion.Slerp(_prev, value, Alpha(rate, cutoff));
            return _prev;
        }

        private static float Alpha(float rate, float cutoff)
        {
            float tau = 1.0f / (2.0f * Mathf.PI * cutoff);
            return 1.0f / (1.0f + tau * rate);
        }

        private static Quaternion Normalize(Quaternion q)
        {
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return m < 1e-6f || float.IsNaN(m) ? Quaternion.identity : new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
        }
    }

    /// <summary>
    /// Soft dead zone: changes smaller than the threshold are ignored, larger ones pass through minus the
    /// threshold (no step when motion starts). Removes micro-shake while still without adding latency.
    /// </summary>
    public static class DeadZone
    {
        public static Quaternion Apply(Quaternion held, Quaternion value, float thresholdDegrees)
        {
            float angle = Quaternion.Angle(held, value);
            return angle <= thresholdDegrees ? held : Quaternion.RotateTowards(held, value, angle - thresholdDegrees);
        }

        public static Vector3 Apply(Vector3 held, Vector3 value, float threshold)
        {
            Vector3 d = value - held;
            float m = d.magnitude;
            return m <= threshold ? held : held + d * ((m - threshold) / m);
        }

        public static float Apply(float held, float value, float threshold)
        {
            float d = value - held;
            return Mathf.Abs(d) <= threshold ? held : held + d - Mathf.Sign(d) * threshold;
        }
    }

    /// <summary>Light per-point 1-Euro smoothing for raw landmark arrays (hand 21, pose 33).</summary>
    public sealed class LandmarkFilter
    {
        public const float MinCutoff = 3.0f;
        public const float Beta = 1.5f;

        private readonly OneEuroFilterVector3[] _filters;

        public LandmarkFilter(int count, float minCutoff = MinCutoff, float beta = Beta)
        {
            _filters = new OneEuroFilterVector3[count];
            for (int i = 0; i < count; i++) _filters[i] = new OneEuroFilterVector3(minCutoff, beta, 1.0f);
        }

        public int Count => _filters.Length;

        public void Reset()
        {
            foreach (OneEuroFilterVector3 f in _filters) f.Reset();
        }

        public void Filter(Vector3[] points, int count, double timestampSeconds)
        {
            int n = Mathf.Min(count, _filters.Length);
            for (int i = 0; i < n; i++) points[i] = _filters[i].Filter(points[i], timestampSeconds);
        }
    }
}
