using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Tracking.MediaPipe
{
    /// <summary>
    /// Turns raw MediaPipe samples into unified frames: light 1-Euro smoothing on the landmark points, then the
    /// rig solve. One instance per stream owner; the live webcam source, the landmark recorder's replay and the
    /// jitter tests all go through this, so measurements match what runs live. Not thread-safe: call each
    /// Solve* method from one thread at a time (MediaPipe delivers each task's results serially).
    /// </summary>
    public sealed class MediaPipeFrameAssembler
    {
        private readonly LandmarkFilter _pose = new LandmarkFilter(33);
        private readonly LandmarkFilter _leftHand = new LandmarkFilter(21);
        private readonly LandmarkFilter _rightHand = new LandmarkFilter(21);
        private readonly Vector3[] _posePts = new Vector3[33];
        private readonly Vector3[] _handPts = new Vector3[21];
        private bool _hadLeft;
        private bool _hadRight;

        public bool Mirror { get; set; } = true;
        public bool FilterLandmarks { get; set; } = true;
        public bool AllowForwardBack { get; set; } = true;
        public float DistanceToCameraCm { get; set; } = 80f;

        public void Reset()
        {
            _pose.Reset();
            _leftHand.Reset();
            _rightHand.Reset();
            _hadLeft = _hadRight = false;
        }

        public bool SolveFace(FaceSample sample, UnifiedFaceFrame target)
        {
            if (sample == null) return false;
            Matrix4x4? m = null;
            if (sample.matrix != null && sample.matrix.Length == 16)
            {
                var mm = new Matrix4x4();
                for (int i = 0; i < 16; i++) mm[i] = sample.matrix[i];
                m = mm;
            }
            return MediaPipeRigSolver.ApplyFaceData(sample.weights, m, target, sample.t, Mirror);
        }

        public bool SolvePose(PoseSample sample, UnifiedUpperBodyFrame target)
        {
            if (sample == null) return false;
            for (int i = 0; i < 33; i++) _posePts[i] = MediaPipeRigSolver.PoseToUnity(sample.world[i], Mirror);
            if (FilterLandmarks) _pose.Filter(_posePts, 33, sample.t);
            return MediaPipeRigSolver.ApplyPoseWorldVectors(_posePts, target, sample.t, DistanceToCameraCm, Mirror,
                AllowForwardBack, sample.visibility);
        }

        /// <summary>Solves both hands; a side with no detection is published as not tracked (never left frozen).</summary>
        public void SolveHands(HandsSample sample, UnifiedUpperBodyFrame target)
        {
            if (sample == null) return;
            bool gotLeft = false, gotRight = false;

            foreach (HandSample hand in sample.hands)
            {
                bool isLeft = string.Equals(hand.label, "Left", System.StringComparison.OrdinalIgnoreCase);
                // MediaPipe labels hands as if the image were a mirrored selfie. Ours is not, so "Left" is the
                // person's right hand, which drives the avatar's left hand only when mirroring.
                if (!Mirror) isLeft = !isLeft;
                if ((isLeft && gotLeft) || (!isLeft && gotRight)) continue; // two hands labelled the same: keep the first

                for (int i = 0; i < 21; i++) _handPts[i] = MediaPipeRigSolver.HandToUnity(hand.world[i], Mirror);
                if (FilterLandmarks) (isLeft ? _leftHand : _rightHand).Filter(_handPts, 21, sample.t);

                HandPoseFrame frame = isLeft ? target.LeftHand : target.RightHand;
                frame.Reset();
                if (!MediaPipeRigSolver.ApplyHandVectors(_handPts, isLeft, frame)) continue;
                frame.WristPosition = MediaPipeRigSolver.HandToUnity(hand.wristImage, Mirror);
                frame.Confidence = Mathf.Clamp01(hand.score);
                frame.TimestampSeconds = sample.t;
                if (isLeft) gotLeft = true; else gotRight = true;
            }

            if (!gotLeft)
            {
                target.LeftHand.Reset();
                target.LeftHand.TimestampSeconds = sample.t;
                if (_hadLeft) _leftHand.Reset();
            }
            if (!gotRight)
            {
                target.RightHand.Reset();
                target.RightHand.TimestampSeconds = sample.t;
                if (_hadRight) _rightHand.Reset();
            }
            _hadLeft = gotLeft;
            _hadRight = gotRight;
        }
    }
}
