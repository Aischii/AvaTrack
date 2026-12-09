using System.Collections.Generic;
using System.Globalization;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Tracking.Calibration
{
    /// <summary>
    /// Per-user expression capture (docs/09, phase 3): guided poses, each with a short "get ready" and a
    /// recording window. For every ARKit channel it learns the user's own peak (90th percentile of the pose
    /// windows), so a full smile on this face reaches 1.0 instead of, say, 0.6. Results are raw-space maxima for
    /// <see cref="CalibrationData.ObservedFaceMax"/>; the resting face (minimum) stays with quick calibration.
    /// </summary>
    public sealed class ExpressionCapture
    {
        public sealed class Pose
        {
            public string Name; public string Hint;
            public Pose(string name, string hint) { Name = name; Hint = hint; }
        }

        public static readonly Pose[] Poses =
        {
            new Pose("Neutral", "Relax your face and look at the camera."),
            new Pose("Smile", "Big smile. Move your head a little while holding it."),
            new Pose("Sad", "Sad face: mouth corners down, inner brows up."),
            new Pose("Angry", "Angry: frown and pull your brows down."),
            new Pose("Surprised", "Surprised: brows up, eyes wide, mouth open."),
            new Pose("A", "Say a long \"Aaa\" (mouth wide open)."),
            new Pose("I", "Say a long \"Iii\" (lips stretched)."),
            new Pose("U", "Say a long \"Uuu\" (lips pushed forward)."),
            new Pose("E", "Say a long \"Eee\"."),
            new Pose("O", "Say a long \"Ooo\" (round lips)."),
            new Pose("Eyes closed", "Close both eyes fully."),
        };

        public const float ReadySeconds = 2f, RecordSeconds = 3f;
        /// <summary>A learned peak below this is ignored (that channel keeps the full 0..1 range).</summary>
        public const float MinUsefulPeak = 0.15f;

        private readonly List<float>[] _samples = new List<float>[(int)ArkitBlendshape.Count];
        private readonly float[] _peaks = new float[(int)ArkitBlendshape.Count];
        private double _poseStart;

        public bool IsRunning { get; private set; }
        public bool IsDone { get; private set; }
        public int PoseIndex { get; private set; }
        public bool IsRecording { get; private set; }
        public Pose CurrentPose => IsRunning ? Poses[PoseIndex] : null;
        /// <summary>Seconds left in the current ready or recording window.</summary>
        public float SecondsLeft { get; private set; }
        public float[] Peaks => _peaks;

        public ExpressionCapture()
        {
            for (int i = 0; i < _samples.Length; i++) _samples[i] = new List<float>(64);
        }

        public void Begin(double now)
        {
            IsRunning = true; IsDone = false; PoseIndex = 0;
            System.Array.Clear(_peaks, 0, _peaks.Length);
            StartPose(now);
        }

        public void Cancel() { IsRunning = false; IsRecording = false; }

        private void StartPose(double now)
        {
            _poseStart = now;
            IsRecording = false;
            foreach (List<float> l in _samples) l.Clear();
        }

        /// <summary>Feed every raw (uncalibrated) face frame; advances through the poses by time.</summary>
        public void Feed(UnifiedFaceFrame raw, double now)
        {
            if (!IsRunning) return;
            double t = now - _poseStart;
            IsRecording = t >= ReadySeconds;
            SecondsLeft = (float)(IsRecording ? ReadySeconds + RecordSeconds - t : ReadySeconds - t);
            if (IsRecording && raw != null && raw.IsValid)
            {
                for (int i = 0; i < _samples.Length; i++) _samples[i].Add(raw.Blendshapes[i]);
            }
            if (t < ReadySeconds + RecordSeconds) return;

            if (PoseIndex > 0) // the neutral pose only sets the user at ease; minima come from quick calibration
            {
                for (int i = 0; i < _samples.Length; i++)
                {
                    float p = Percentile(_samples[i], 0.9f);
                    if (p > _peaks[i]) _peaks[i] = p;
                }
            }
            PoseIndex++;
            if (PoseIndex >= Poses.Length) { IsRunning = false; IsRecording = false; IsDone = true; return; }
            StartPose(now);
        }

        public static float Percentile(List<float> values, float q)
        {
            if (values.Count == 0) return 0f;
            var sorted = new List<float>(values);
            sorted.Sort();
            return sorted[Mathf.Clamp(Mathf.RoundToInt(q * (sorted.Count - 1)), 0, sorted.Count - 1)];
        }

        /// <summary>Writes learned peaks into the calibration maxima; channels without a useful peak keep 1.</summary>
        public static void ApplyPeaks(float[] peaks, CalibrationData data)
        {
            if (peaks == null) return;
            for (int i = 0; i < peaks.Length && i < data.ObservedFaceMax.Length; i++)
            {
                data.ObservedFaceMax[i] = peaks[i] >= MinUsefulPeak && peaks[i] > data.ObservedFaceMin[i] + 0.05f ? peaks[i] : 1f;
            }
        }

        public static string Serialize(float[] peaks)
        {
            var parts = new string[peaks.Length];
            for (int i = 0; i < peaks.Length; i++) parts[i] = peaks[i].ToString("0.###", CultureInfo.InvariantCulture);
            return string.Join(",", parts);
        }

        public static float[] Deserialize(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string[] parts = text.Split(',');
            if (parts.Length != (int)ArkitBlendshape.Count) return null;
            var peaks = new float[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out peaks[i])) return null;
            return peaks;
        }
    }
}
