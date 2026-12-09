using UnityEngine;

namespace AvaTrack.Core.Tracking
{
    /// <summary>
    /// Presence state machine for a hand or arm that can drop out. A detection must be confident for
    /// <see cref="AcquireSamples"/> consecutive samples before it shows (no one-frame ghost hands); when it is
    /// lost the last pose is held for <see cref="HoldSeconds"/> (covers flicker), then the weight eases to the
    /// rest pose over <see cref="ReleaseSeconds"/>. Coming back eases in over <see cref="AcquireBlendSeconds"/>.
    /// </summary>
    public sealed class TrackStabilizer
    {
        public const int AcquireSamples = 3;
        public const float MinConfidence = 0.6f;
        public const float HoldSeconds = 0.3f;
        public const float ReleaseSeconds = 0.5f;
        public const float AcquireBlendSeconds = 0.15f;

        private int _confidentStreak;
        private double _lastSampleStamp = double.NaN;
        private double _lastSeenTime = double.NegativeInfinity;
        private double _lastTick = double.NaN;
        private bool _shown;

        /// <summary>0 = rest pose, 1 = tracked pose.</summary>
        public float Weight { get; private set; }

        /// <summary>True while the stored pose should still be applied (tracked, holding or easing out).</summary>
        public bool IsActive => Weight > 0f;

        public bool IsShown => _shown;

        public void Reset()
        {
            _confidentStreak = 0;
            _lastSampleStamp = double.NaN;
            _lastSeenTime = double.NegativeInfinity;
            _lastTick = double.NaN;
            _shown = false;
            Weight = 0f;
        }

        /// <summary>
        /// Advances the state. <paramref name="detected"/>/<paramref name="confidence"/>/<paramref name="sampleStamp"/>
        /// describe the latest detection; a new stamp counts as a new sample. Returns true when the caller should
        /// take the incoming pose (otherwise keep the held one).
        /// </summary>
        public bool Update(double now, bool detected, float confidence, double sampleStamp)
        {
            double dt = double.IsNaN(_lastTick) ? 0.0 : Mathf.Max(0f, (float)(now - _lastTick));
            _lastTick = now;

            bool newSample = detected && sampleStamp != _lastSampleStamp;
            bool confident = detected && confidence >= MinConfidence;

            if (newSample)
            {
                _lastSampleStamp = sampleStamp;
                _confidentStreak = confident ? _confidentStreak + 1 : 0;
            }
            else if (!detected)
            {
                _confidentStreak = 0;
            }

            if (confident && _confidentStreak >= AcquireSamples)
            {
                _shown = true;
                _lastSeenTime = now;
            }

            bool fresh = _shown && confident;
            if (fresh)
            {
                Weight = Mathf.MoveTowards(Weight, 1f, (float)(dt / AcquireBlendSeconds));
                if (Weight <= 0f) Weight = Mathf.Min(1f, (float)(dt / AcquireBlendSeconds) + 0.0001f);
                return true;
            }

            if (_shown && now - _lastSeenTime > HoldSeconds)
            {
                Weight = Mathf.MoveTowards(Weight, 0f, (float)(dt / ReleaseSeconds));
                if (Weight <= 0f) _shown = false;
            }

            return false;
        }
    }
}
