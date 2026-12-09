using System;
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

        /// <summary>Upper arm and forearm length as a share of shoulder width (measured by the calibration wizard).</summary>
        public float UpperArmRatio { get; set; } = 0.85f;
        public float LowerArmRatio { get; set; } = 0.78f;

        private readonly object _armLock = new object();
        private bool _armValid;
        private float _armShoulder, _armUpper, _armLower;

        /// <summary>Latest arm measurement from the pose model (metres), when both elbows and wrists were clearly visible.</summary>
        public bool TryGetArmMeasure(out float shoulderWidth, out float upperArm, out float forearm)
        {
            lock (_armLock)
            {
                shoulderWidth = _armShoulder; upperArm = _armUpper; forearm = _armLower;
                bool ok = _armValid;
                _armValid = false; // each measurement is read once
                return ok;
            }
        }

        public static void RelaxFingers(HandPoseFrame frame)
        {
            for (int i = 0; i < frame.FingerRotations.Length; i++) frame.FingerRotations[i] = Quaternion.identity;
        }

        private readonly object _handImgLock = new object();
        private Vector3 _leftKnuckleImg, _rightKnuckleImg;
        private double _leftKnuckleTime = -1, _rightKnuckleTime = -1;

        /// <summary>
        /// True when a hand seen within <paramref name="maxAge"/> s has its middle knuckle inside the face box
        /// (normalised image units, unmirrored). The face model degrades badly when a hand covers the face.
        /// </summary>
        public bool HandOverFace(Rect faceBox, double now, double maxAge = 0.3)
        {
            lock (_handImgLock)
            {
                return (now - _leftKnuckleTime <= maxAge && faceBox.Contains(new Vector2(_leftKnuckleImg.x, _leftKnuckleImg.y)))
                    || (now - _rightKnuckleTime <= maxAge && faceBox.Contains(new Vector2(_rightKnuckleImg.x, _rightKnuckleImg.y)));
            }
        }

        /// <summary>Camera image width / height, for turning normalised image points into distances.</summary>
        public float ImageAspect { get; set; } = 4f / 3f;

        // Latest shoulders from the pose stream (written by SolvePose, read by SolveHands on another thread).
        private readonly object _shoulderLock = new object();
        private bool _haveShoulders;
        private Vector2 _shoulderImgL, _shoulderImgR;   // person's left/right, aspect-corrected image units
        private float _shoulderWorldWidth;               // metres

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
            float[] w = sample.weights;
            if (sample.points != null && UseFaceKit)
            {
                Array.Copy(sample.weights, _faceWeights, _faceWeights.Length);
                w = _faceWeights;
                FaceKit.StabilizeBlink(sample.points, w);
                FaceKit.MatchEyes(w);
                FaceKit.ApplyGaze(sample.points, w);
            }
            if (!MediaPipeRigSolver.ApplyFaceData(w, m, target, sample.t, Mirror)) return false;
            if (UseFaceKit)
            {
                bool geo = FaceKit.GeometricHead(sample.points, ImageAspect, out Quaternion g);
                target.HeadRotation = _headGuard.Filter(target.HeadRotation, geo, g);
            }
            return true;
        }

        /// <summary>Tracking Kit face solving (iris gaze, blink stabilizer, matched eyes, head guard). On by default.</summary>
        public bool UseFaceKit { get; set; } = true;
        private readonly float[] _faceWeights = new float[(int)ArkitBlendshape.Count];
        private readonly FaceKit.HeadGuard _headGuard = new FaceKit.HeadGuard();
        public int HeadGlitchesRejected => _headGuard.Rejected;

        public bool SolvePose(PoseSample sample, UnifiedUpperBodyFrame target)
        {
            if (sample == null) return false;
            for (int i = 0; i < 33; i++) _posePts[i] = MediaPipeRigSolver.PoseToUnity(sample.world[i], Mirror);
            float armVis = Mathf.Min(Mathf.Min(sample.visibility[11], sample.visibility[12]),
                Mathf.Min(Mathf.Min(sample.visibility[13], sample.visibility[14]), Mathf.Min(sample.visibility[15], sample.visibility[16])));
            if (armVis > 0.6f)
            {
                lock (_armLock)
                {
                    _armShoulder = Vector3.Distance(sample.world[11], sample.world[12]);
                    _armUpper = 0.5f * (Vector3.Distance(sample.world[11], sample.world[13]) + Vector3.Distance(sample.world[12], sample.world[14]));
                    _armLower = 0.5f * (Vector3.Distance(sample.world[13], sample.world[15]) + Vector3.Distance(sample.world[14], sample.world[16]));
                    _armValid = true;
                }
            }
            if (sample.image != null)
            {
                float vis = Mathf.Min(sample.visibility[11], sample.visibility[12]);
                lock (_shoulderLock)
                {
                    _haveShoulders = vis > 0.5f;
                    _shoulderImgL = Img(sample.image[11]);
                    _shoulderImgR = Img(sample.image[12]);
                    _shoulderWorldWidth = Vector3.Distance(sample.world[11], sample.world[12]);
                }
            }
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
                // MediaPipe's "Left" is the person's left hand on our (unmirrored) frames, checked against the pose
                // model's wrists in a real log. Mirroring hands it to the avatar's right.
                if (Mirror) isLeft = !isLeft;
                if ((isLeft && gotLeft) || (!isLeft && gotRight)) continue; // two hands labelled the same: keep the first

                for (int i = 0; i < 21; i++) _handPts[i] = MediaPipeRigSolver.HandToUnity(hand.world[i], Mirror);
                if (FilterLandmarks) (isLeft ? _leftHand : _rightHand).Filter(_handPts, 21, sample.t);

                HandPoseFrame frame = isLeft ? target.LeftHand : target.RightHand;
                frame.Reset();
                if (!MediaPipeRigSolver.ApplyHandVectors(_handPts, isLeft, frame)) continue;
                frame.WristPosition = MediaPipeRigSolver.HandToUnity(hand.wristImage, Mirror);
                SolveArmFromHand(hand, isLeft, frame);
                // Fingertips cut off by the frame edge: MediaPipe guesses the fingers and they crumple. Keep the
                // wrist and arm, but show a relaxed open hand instead.
                if (hand.tipsCut) RelaxFingers(frame);
                lock (_handImgLock)
                {
                    if (isLeft) { _leftKnuckleImg = hand.middleImage; _leftKnuckleTime = sample.t; }
                    else { _rightKnuckleImg = hand.middleImage; _rightKnuckleTime = sample.t; }
                }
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

        private Vector2 Img(Vector3 p) => new Vector2(p.x * ImageAspect, p.y);

        /// <summary>
        /// Places the wrist relative to the shoulder from the camera picture (pinhole: metres per image unit at the
        /// shoulder from shoulder width, at the hand from hand size, which also gives the hand's depth), then
        /// bends the elbow with two-bone IK. Lets the arm follow a hand raised by the face when the body model can't
        /// see the elbow.
        /// </summary>
        private void SolveArmFromHand(HandSample hand, bool avatarLeft, HandPoseFrame frame)
        {
            Vector2 shL, shR;
            float shoulderWidth;
            lock (_shoulderLock)
            {
                if (!_haveShoulders) return;
                shL = _shoulderImgL; shR = _shoulderImgR; shoulderWidth = _shoulderWorldWidth;
            }
            float shImg = Vector2.Distance(shL, shR);
            Vector2 wristImg = Img(hand.wristImage), midImg = Img(hand.middleImage);
            float handImg = Vector2.Distance(wristImg, midImg);
            float handWorld = Vector3.Distance(hand.world[0], hand.world[9]);
            if (shImg < 1e-3f || handImg < 1e-3f || shoulderWidth < 0.05f || handWorld < 0.02f) return;

            // Which shoulder: the avatar's left is the person's right when mirroring.
            bool personLeft = avatarLeft != Mirror;
            Vector2 shoulder = personLeft ? shL : shR;
            Vector2 centre = new Vector2(ImageAspect * 0.5f, 0.5f);
            float sShoulder = shoulderWidth / shImg;   // metres per image unit at the shoulders' depth
            float sHand = handWorld / handImg;         // ... at the hand's depth
            float camDist = Mathf.Max(0.3f, DistanceToCameraCm / 100f);
            float toward = Mathf.Clamp(camDist * (1f - sHand / sShoulder), -0.15f, 0.7f); // hand nearer the camera

            // Camera space: x image right, y up, z towards the viewer.
            Vector3 shoulderCam = new Vector3((shoulder.x - centre.x) * sShoulder, -(shoulder.y - centre.y) * sShoulder, 0f);
            Vector3 wristCam = new Vector3((wristImg.x - centre.x) * sHand, -(wristImg.y - centre.y) * sHand, toward);
            Vector3 d = MediaPipeRigSolver.CameraToAvatar(wristCam - shoulderCam, Mirror);

            float upper = shoulderWidth * UpperArmRatio, lower = shoulderWidth * LowerArmRatio;
            float reach = (upper + lower) * 0.98f;
            float dist = d.magnitude;
            if (dist < 1e-4f) return;
            if (dist > reach) { d *= reach / dist; dist = reach; }
            Vector3 dn = d / dist;

            // Elbow hangs down, a little out from the body and back.
            float side = avatarLeft ? -1f : 1f;
            Vector3 pole = new Vector3(side * 0.35f, -1f, -0.25f);
            Vector3 perp = Vector3.ProjectOnPlane(pole, dn);
            if (perp.sqrMagnitude < 1e-6f) perp = Vector3.ProjectOnPlane(Vector3.down, dn);
            perp.Normalize();
            float cosA = Mathf.Clamp((upper * upper + dist * dist - lower * lower) / (2f * upper * dist), -1f, 1f);
            float sinA = Mathf.Sqrt(1f - cosA * cosA);
            Vector3 elbow = upper * (cosA * dn + sinA * perp);

            Vector3 upperDir = elbow.normalized;
            Vector3 lowerDir = (d - elbow).normalized;
            frame.ArmUpper = Quaternion.FromToRotation(avatarLeft ? Vector3.left : Vector3.right, upperDir);
            frame.ArmLower = Quaternion.FromToRotation(upperDir, lowerDir);
            frame.HasArm = true;
        }
    }
}
