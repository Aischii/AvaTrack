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

    public sealed class OneEuroFilterQuaternion
    {
        private bool _initialized;
        private Quaternion _prev = Quaternion.identity;
        private readonly OneEuroFilter _x;
        private readonly OneEuroFilter _y;
        private readonly OneEuroFilter _z;
        private readonly OneEuroFilter _w;

        public OneEuroFilterQuaternion(float minCutoff = 1.5f, float beta = 0.45f, float derivCutoff = 1.0f)
        {
            _x = new OneEuroFilter(minCutoff, beta, derivCutoff);
            _y = new OneEuroFilter(minCutoff, beta, derivCutoff);
            _z = new OneEuroFilter(minCutoff, beta, derivCutoff);
            _w = new OneEuroFilter(minCutoff, beta, derivCutoff);
        }

        public void ApplyPreset(ResponsivenessPreset preset)
        {
            _x.ApplyPreset(preset);
            _y.ApplyPreset(preset);
            _z.ApplyPreset(preset);
            _w.ApplyPreset(preset);
        }

        public void Reset()
        {
            _initialized = false;
            _prev = Quaternion.identity;
            _x.Reset();
            _y.Reset();
            _z.Reset();
            _w.Reset();
        }

        public Quaternion Filter(Quaternion value, double timestampSeconds)
        {
            if (!_initialized)
            {
                _initialized = true;
                _prev = value.normalized;
            }

            // Ensure shortest-path quaternion hemisphere continuity
            if (Quaternion.Dot(_prev, value) < 0f)
            {
                value = new Quaternion(-value.x, -value.y, -value.z, -value.w);
            }

            var filtered = new Quaternion(
                _x.Filter(value.x, timestampSeconds),
                _y.Filter(value.y, timestampSeconds),
                _z.Filter(value.z, timestampSeconds),
                _w.Filter(value.w, timestampSeconds)).normalized;

            _prev = filtered;
            return filtered;
        }
    }
}
