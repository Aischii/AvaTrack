using System.Collections.Generic;
using AvaTrack.Core.Tracking;
using Mediapipe.Tasks.Components.Containers;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using Mediapipe.Tasks.Vision.HandLandmarker;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using UnityEngine;

namespace AvaTrack.Tracking.MediaPipe
{
    /// <summary>
    /// Converts MediaPipe Face, Pose, and Hand landmark outputs into AvaTrack's unified avatar space.
    /// </summary>
    public static class MediaPipeRigSolver
    {
        // MediaPipe Pose 33-landmark indices
        private const int PoseNose = 0;
        private const int PoseLeftEar = 7;
        private const int PoseRightEar = 8;
        private const int PoseLeftShoulder = 11;
        private const int PoseRightShoulder = 12;
        private const int PoseLeftElbow = 13;
        private const int PoseRightElbow = 14;
        private const int PoseLeftWrist = 15;
        private const int PoseRightWrist = 16;
        private const int PoseLeftHip = 23;
        private const int PoseRightHip = 24;

        public static bool ApplyFaceResult(
            FaceLandmarkerResult result,
            UnifiedFaceFrame target,
            double timestampSeconds,
            bool mirror = true)
        {
            if (target == null || result.faceBlendshapes == null || result.faceBlendshapes.Count == 0)
            {
                return false;
            }

            List<Category> categories = result.faceBlendshapes[0].categories;
            if (categories == null || categories.Count == 0)
            {
                return false;
            }

            var weights = new float[(int)ArkitBlendshape.Count];
            for (int i = 0; i < categories.Count; i++)
            {
                Category cat = categories[i];
                if (ArkitBlendshapeNames.TryParseName(cat.categoryName, out ArkitBlendshape shape))
                {
                    weights[(int)shape] = cat.score;
                }
            }

            Matrix4x4? matrix = result.facialTransformationMatrixes != null && result.facialTransformationMatrixes.Count > 0
                ? result.facialTransformationMatrixes[0]
                : (Matrix4x4?)null;
            return ApplyFaceData(weights, matrix, target, timestampSeconds, mirror);
        }

        /// <summary>Face solve from raw data: ARKit-indexed weights (camera view, not mirrored) and the transform matrix.</summary>
        public static bool ApplyFaceData(
            float[] arkitWeights,
            Matrix4x4? matrix,
            UnifiedFaceFrame target,
            double timestampSeconds,
            bool mirror = true)
        {
            if (target == null || arkitWeights == null) return false;

            target.Clear();
            for (int i = 0; i < arkitWeights.Length && i < (int)ArkitBlendshape.Count; i++)
            {
                var shape = (ArkitBlendshape)i;
                ArkitBlendshape resolved = mirror ? MirrorBlendshape(shape) : shape;
                target.SetWeight(resolved, arkitWeights[i]);
            }

            if (matrix.HasValue)
            {
                Matrix4x4 m = matrix.Value;
                if (IsFiniteMatrix(m))
                {
                    // Face space: x right in the image, y up, z out of the face towards the camera.
                    // The avatar faces +Z (towards the viewer); see CameraToAvatar.
                    Vector3 forward = CameraToAvatar(new Vector3(m.m02, m.m12, m.m22), mirror);
                    Vector3 up = CameraToAvatar(new Vector3(m.m01, m.m11, m.m21), mirror);
                    if (forward.sqrMagnitude > 1e-5f && up.sqrMagnitude > 1e-5f)
                    {
                        // MediaPipe's face matrix has its depth axis pointing away from the camera (the face sits at
                        // +z, about 30 cm out). Seen from our camera space that flips the sense of yaw and pitch while
                        // roll and the neutral pose stay put: conjugate by the z flip. Confirmed on a real log where
                        // looking left/down turned the avatar right/up.
                        Quaternion q = Quaternion.LookRotation(forward.normalized, up.normalized);
                        target.HeadRotation = new Quaternion(-q.x, -q.y, q.z, q.w);
                    }

                    target.HeadPosition = CameraToAvatar(new Vector3(m.m03, m.m13, m.m23), mirror) * 0.01f;
                }
            }

            // Synthesize gaze rotations from ARKit eyeLook weights so bone-based eye look avatars respond smoothly.
            target.LeftEyeRotation = ComputeEyeRotation(
                target.GetWeight(ArkitBlendshape.EyeLookUpLeft),
                target.GetWeight(ArkitBlendshape.EyeLookDownLeft),
                target.GetWeight(ArkitBlendshape.EyeLookInLeft),
                target.GetWeight(ArkitBlendshape.EyeLookOutLeft),
                isLeftEye: true);

            target.RightEyeRotation = ComputeEyeRotation(
                target.GetWeight(ArkitBlendshape.EyeLookUpRight),
                target.GetWeight(ArkitBlendshape.EyeLookDownRight),
                target.GetWeight(ArkitBlendshape.EyeLookInRight),
                target.GetWeight(ArkitBlendshape.EyeLookOutRight),
                isLeftEye: false);

            target.TimestampSeconds = timestampSeconds;
            target.Confidence = 1.0f;
            target.IsValid = true;
            return true;
        }

        public static bool ApplyPoseResult(
            PoseLandmarkerResult result,
            UnifiedUpperBodyFrame target,
            double timestampSeconds,
            float distanceToCameraCm = 80f,
            bool mirror = true,
            bool allowForwardBack = true)
        {
            if (result.poseWorldLandmarks == null || result.poseWorldLandmarks.Count == 0)
            {
                return false;
            }

            return ApplyPoseWorldLandmarks(
                result.poseWorldLandmarks[0].landmarks,
                target,
                timestampSeconds,
                distanceToCameraCm,
                mirror,
                allowForwardBack);
        }

        private static readonly Vector3[] PoseScratch = new Vector3[33];
        private static readonly Vector3[] HandScratch = new Vector3[21];

        public static bool ApplyPoseWorldLandmarks(
            IReadOnlyList<Landmark> lm,
            UnifiedUpperBodyFrame target,
            double timestampSeconds,
            float distanceToCameraCm = 80f,
            bool mirror = true,
            bool allowForwardBack = true)
        {
            if (target == null || lm == null || lm.Count <= PoseRightHip)
            {
                return false;
            }

            int count = Mathf.Min(lm.Count, PoseScratch.Length);
            for (int i = 0; i < count; i++)
            {
                PoseScratch[i] = ToUnityWorld(lm[i], mirror);
            }

            return ApplyPoseWorldVectors(PoseScratch, target, timestampSeconds, distanceToCameraCm, mirror, allowForwardBack);
        }

        public static bool ApplyPoseWorldVectors(
            IReadOnlyList<Vector3> pts,
            UnifiedUpperBodyFrame target,
            double timestampSeconds,
            float distanceToCameraCm = 80f,
            bool mirror = true,
            bool allowForwardBack = true,
            IReadOnlyList<float> visibility = null)
        {
            if (target == null || pts == null || pts.Count <= PoseRightHip)
            {
                return false;
            }

            Vector3 lShoulder = FiniteOrZero(pts[PoseLeftShoulder]);
            Vector3 rShoulder = FiniteOrZero(pts[PoseRightShoulder]);
            Vector3 lElbow = FiniteOrZero(pts[PoseLeftElbow]);
            Vector3 rElbow = FiniteOrZero(pts[PoseRightElbow]);
            Vector3 lWrist = FiniteOrZero(pts[PoseLeftWrist]);
            Vector3 rWrist = FiniteOrZero(pts[PoseRightWrist]);
            Vector3 lHip = FiniteOrZero(pts[PoseLeftHip]);
            Vector3 rHip = FiniteOrZero(pts[PoseRightHip]);
            Vector3 nose = FiniteOrZero(pts[PoseNose]);
            Vector3 lEar = FiniteOrZero(pts[PoseLeftEar]);
            Vector3 rEar = FiniteOrZero(pts[PoseRightEar]);

            if (mirror)
            {
                (lShoulder, rShoulder) = (rShoulder, lShoulder);
                (lElbow, rElbow) = (rElbow, lElbow);
                (lWrist, rWrist) = (rWrist, lWrist);
                (lHip, rHip) = (rHip, lHip);
                (lEar, rEar) = (rEar, lEar);
            }

            // Arm visibility (elbow and wrist both on screen), per avatar side after mirroring.
            float camLeftArm = Mathf.Min(Vis(visibility, PoseLeftElbow), Vis(visibility, PoseLeftWrist));
            float camRightArm = Mathf.Min(Vis(visibility, PoseRightElbow), Vis(visibility, PoseRightWrist));
            target.LeftArmVisibility = mirror ? camRightArm : camLeftArm;
            target.RightArmVisibility = mirror ? camLeftArm : camRightArm;

            Vector3 hipCenter = (lHip + rHip) * 0.5f;
            Vector3 shoulderCenter = (lShoulder + rShoulder) * 0.5f;

            // Torso basis: Up from hip->shoulder, Right from L->R shoulder.
            Vector3 torsoUp = SafeNormalize(shoulderCenter - hipCenter, Vector3.up);
            Vector3 shoulderRight = SafeNormalize(rShoulder - lShoulder, Vector3.right);
            Vector3 torsoForward = SafeNormalize(Vector3.Cross(shoulderRight, torsoUp), Vector3.forward);
            torsoUp = SafeNormalize(Vector3.Cross(torsoForward, shoulderRight), Vector3.up);

            Quaternion chestWorld = SafeLookRotation(torsoForward, torsoUp);
            target.SpineRotation = Quaternion.Slerp(Quaternion.identity, chestWorld, 0.45f);
            target.ChestRotation = Quaternion.Slerp(Quaternion.identity, chestWorld, 0.55f);

            // Head fallback rotation from nose & ear line.
            Vector3 earRight = SafeNormalize(rEar - lEar, shoulderRight);
            Vector3 headForward = SafeNormalize(nose - ((lEar + rEar) * 0.5f), torsoForward);
            Vector3 headUp = SafeNormalize(Vector3.Cross(headForward, earRight), torsoUp);
            Quaternion headWorld = SafeLookRotation(headForward, headUp);
            target.HeadRotation = ClampRelativeAngle(Quaternion.Inverse(chestWorld) * headWorld, 65f);
            target.NeckRotation = Quaternion.Slerp(Quaternion.identity, target.HeadRotation, 0.35f);

            // Left Arm (A-pose reference is -X for left arm in Unity Humanoid)
            Vector3 lUpperDir = SafeNormalize(lElbow - lShoulder, Vector3.left);
            Vector3 lLowerDir = SafeNormalize(lWrist - lElbow, lUpperDir);
            target.LeftShoulderRotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(Vector3.left, lUpperDir), 0.2f);
            target.LeftUpperArmRotation = SafeFromTo(Vector3.left, lUpperDir);
            target.LeftLowerArmRotation = SafeFromTo(lUpperDir, lLowerDir);

            // Right Arm (+X for right arm in Unity Humanoid)
            Vector3 rUpperDir = SafeNormalize(rElbow - rShoulder, Vector3.right);
            Vector3 rLowerDir = SafeNormalize(rWrist - rElbow, rUpperDir);
            target.RightShoulderRotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(Vector3.right, rUpperDir), 0.2f);
            target.RightUpperArmRotation = SafeFromTo(Vector3.right, rUpperDir);
            target.RightLowerArmRotation = SafeFromTo(rUpperDir, rLowerDir);

            float distScale = Mathf.Clamp(distanceToCameraCm / 80f, 0.4f, 2.0f);
            Vector3 rootOffset = shoulderCenter * 0.25f * distScale;
            if (!allowForwardBack)
            {
                rootOffset.z = 0f;
            }
            target.RootPositionOffset = rootOffset;

            target.TimestampSeconds = timestampSeconds;
            target.Confidence = 1.0f;
            target.IsValid = true;
            return true;
        }

        public static bool ApplyHandResult(
            HandLandmarkerResult result,
            UnifiedUpperBodyFrame target,
            bool mirror = true)
        {
            if (target == null || result.handLandmarks == null || result.handLandmarks.Count == 0)
            {
                target?.LeftHand.Reset();
                target?.RightHand.Reset();
                return false;
            }

            target.LeftHand.Reset();
            target.RightHand.Reset();
            bool any = false;

            for (int h = 0; h < result.handLandmarks.Count; h++)
            {
                bool isLeft = false;
                if (result.handedness != null && h < result.handedness.Count &&
                    result.handedness[h].categories != null && result.handedness[h].categories.Count > 0)
                {
                    string label = result.handedness[h].categories[0].categoryName ?? string.Empty;
                    isLeft = label.Equals("Left", System.StringComparison.OrdinalIgnoreCase);
                }

                if (mirror)
                {
                    isLeft = !isLeft;
                }

                HandPoseFrame handTarget = isLeft ? target.LeftHand : target.RightHand;
                if (ApplyHandLandmarks(result.handLandmarks[h].landmarks, isLeft, handTarget))
                {
                    any = true;
                }
            }

            return any;
        }

        public static bool ApplyHandLandmarks(
            IReadOnlyList<NormalizedLandmark> landmarks,
            bool isLeft,
            HandPoseFrame target)
        {
            if (target == null || landmarks == null || landmarks.Count < 21)
            {
                return false;
            }

            for (int i = 0; i < 21; i++)
            {
                HandScratch[i] = ToHandVector(landmarks[i]);
            }

            return ApplyHandVectors(HandScratch, isLeft, target);
        }

        public static bool ApplyHandVectors(
            IReadOnlyList<Vector3> pts,
            bool isLeft,
            HandPoseFrame target)
        {
            if (target == null || pts == null || pts.Count < 21)
            {
                return false;
            }

            Vector3 wrist = FiniteOrZero(pts[0]);
            Vector3 indexMcp = FiniteOrZero(pts[5]);
            Vector3 middleMcp = FiniteOrZero(pts[9]);
            Vector3 pinkyMcp = FiniteOrZero(pts[17]);

            Vector3 palmForward = SafeNormalize(middleMcp - wrist, isLeft ? Vector3.left : Vector3.right);
            Vector3 palmAcross = SafeNormalize(indexMcp - pinkyMcp, Vector3.forward);
            Vector3 palmNormal = SafeNormalize(Vector3.Cross(palmForward, palmAcross), Vector3.up);
            if (!isLeft)
            {
                palmNormal = -palmNormal;
            }

            target.WristRotation = SafeLookRotation(palmForward, palmNormal);
            target.WristPosition = wrist;

            // Solve 5 fingers * 3 phalanges (indices 1..4, 5..8, 9..12, 13..16, 17..20)
            int slot = 0;
            for (int finger = 0; finger < 5; finger++)
            {
                int baseIdx = 1 + finger * 4;
                Vector3 prevDir = palmForward;
                for (int phalanx = 0; phalanx < 3; phalanx++)
                {
                    Vector3 p0 = FiniteOrZero(pts[baseIdx + phalanx]);
                    Vector3 p1 = FiniteOrZero(pts[baseIdx + phalanx + 1]);
                    Vector3 segDir = SafeNormalize(p1 - p0, prevDir);

                    // Each joint: the turn from the previous segment's direction to this one (avatar space).
                    target.FingerRotations[slot++] = SafeFromTo(prevDir, segDir);
                    prevDir = segDir;
                }
            }

            target.IsTracked = true;
            target.Confidence = 1.0f; // callers with a detection score overwrite this
            return true;
        }

        private static float Vis(IReadOnlyList<float> visibility, int index) =>
            visibility != null && index < visibility.Count && !float.IsNaN(visibility[index]) ? Mathf.Clamp01(visibility[index]) : 1f;

        /// <summary>
        /// Camera space (x to the image's right, y up, z towards the viewer) to avatar space. The avatar faces +Z
        /// towards the viewer, so the viewer's right is -X. Unmirrored, the image's right must land on the viewer's
        /// right (x negated). Mirrored, it lands on the viewer's left (x kept) and left/right labels swap.
        /// </summary>
        public static Vector3 CameraToAvatar(Vector3 v, bool mirror) => new Vector3(mirror ? v.x : -v.x, v.y, v.z);

        /// <summary>Raw MediaPipe world point (x image right, y down, z away from the camera) to avatar space.</summary>
        public static Vector3 PoseToUnity(Vector3 raw, bool mirror) =>
            FiniteOrZero(CameraToAvatar(new Vector3(raw.x, -raw.y, -raw.z), mirror));

        public static Vector3 HandToUnity(Vector3 raw, bool mirror = true) =>
            FiniteOrZero(CameraToAvatar(new Vector3(raw.x, -raw.y, -raw.z), mirror));

        private static ArkitBlendshape MirrorBlendshape(ArkitBlendshape shape)
        {
            return shape switch
            {
                ArkitBlendshape.EyeBlinkLeft => ArkitBlendshape.EyeBlinkRight,
                ArkitBlendshape.EyeBlinkRight => ArkitBlendshape.EyeBlinkLeft,
                ArkitBlendshape.EyeLookDownLeft => ArkitBlendshape.EyeLookDownRight,
                ArkitBlendshape.EyeLookDownRight => ArkitBlendshape.EyeLookDownLeft,
                ArkitBlendshape.EyeLookInLeft => ArkitBlendshape.EyeLookInRight,
                ArkitBlendshape.EyeLookInRight => ArkitBlendshape.EyeLookInLeft,
                ArkitBlendshape.EyeLookOutLeft => ArkitBlendshape.EyeLookOutRight,
                ArkitBlendshape.EyeLookOutRight => ArkitBlendshape.EyeLookOutLeft,
                ArkitBlendshape.EyeLookUpLeft => ArkitBlendshape.EyeLookUpRight,
                ArkitBlendshape.EyeLookUpRight => ArkitBlendshape.EyeLookUpLeft,
                ArkitBlendshape.EyeSquintLeft => ArkitBlendshape.EyeSquintRight,
                ArkitBlendshape.EyeSquintRight => ArkitBlendshape.EyeSquintLeft,
                ArkitBlendshape.EyeWideLeft => ArkitBlendshape.EyeWideRight,
                ArkitBlendshape.EyeWideRight => ArkitBlendshape.EyeWideLeft,
                ArkitBlendshape.MouthLeft => ArkitBlendshape.MouthRight,
                ArkitBlendshape.MouthRight => ArkitBlendshape.MouthLeft,
                ArkitBlendshape.MouthSmileLeft => ArkitBlendshape.MouthSmileRight,
                ArkitBlendshape.MouthSmileRight => ArkitBlendshape.MouthSmileLeft,
                ArkitBlendshape.MouthFrownLeft => ArkitBlendshape.MouthFrownRight,
                ArkitBlendshape.MouthFrownRight => ArkitBlendshape.MouthFrownLeft,
                ArkitBlendshape.MouthDimpleLeft => ArkitBlendshape.MouthDimpleRight,
                ArkitBlendshape.MouthDimpleRight => ArkitBlendshape.MouthDimpleLeft,
                ArkitBlendshape.MouthStretchLeft => ArkitBlendshape.MouthStretchRight,
                ArkitBlendshape.MouthStretchRight => ArkitBlendshape.MouthStretchLeft,
                ArkitBlendshape.MouthPressLeft => ArkitBlendshape.MouthPressRight,
                ArkitBlendshape.MouthPressRight => ArkitBlendshape.MouthPressLeft,
                ArkitBlendshape.MouthLowerDownLeft => ArkitBlendshape.MouthLowerDownRight,
                ArkitBlendshape.MouthLowerDownRight => ArkitBlendshape.MouthLowerDownLeft,
                ArkitBlendshape.MouthUpperUpLeft => ArkitBlendshape.MouthUpperUpRight,
                ArkitBlendshape.MouthUpperUpRight => ArkitBlendshape.MouthUpperUpLeft,
                ArkitBlendshape.BrowDownLeft => ArkitBlendshape.BrowDownRight,
                ArkitBlendshape.BrowDownRight => ArkitBlendshape.BrowDownLeft,
                ArkitBlendshape.BrowOuterUpLeft => ArkitBlendshape.BrowOuterUpRight,
                ArkitBlendshape.BrowOuterUpRight => ArkitBlendshape.BrowOuterUpLeft,
                ArkitBlendshape.CheekSquintLeft => ArkitBlendshape.CheekSquintRight,
                ArkitBlendshape.CheekSquintRight => ArkitBlendshape.CheekSquintLeft,
                ArkitBlendshape.NoseSneerLeft => ArkitBlendshape.NoseSneerRight,
                ArkitBlendshape.NoseSneerRight => ArkitBlendshape.NoseSneerLeft,
                _ => shape
            };
        }

        private static Quaternion ComputeEyeRotation(float up, float down, float lookIn, float lookOut, bool isLeftEye)
        {
            float pitch = (down - up) * 22f;
            float yawSign = isLeftEye ? 1f : -1f;
            float yaw = (lookIn - lookOut) * 25f * yawSign;
            return Quaternion.Euler(pitch, yaw, 0f);
        }

        private static Vector3 ToUnityWorld(Landmark l, bool mirror)
        {
            float x = mirror ? l.x : -l.x;
            float y = -l.y; // MediaPipe Y points down; Unity Y points up.
            float z = -l.z;
            return FiniteOrZero(new Vector3(x, y, z));
        }

        private static Vector3 ToHandVector(NormalizedLandmark l)
        {
            return FiniteOrZero(new Vector3(l.x, -l.y, -l.z));
        }

        private static Vector3 FiniteOrZero(Vector3 v)
        {
            return (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
                    float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z))
                ? Vector3.zero
                : v;
        }

        private static bool IsFiniteMatrix(Matrix4x4 m)
        {
            for (int i = 0; i < 16; i++)
            {
                if (float.IsNaN(m[i]) || float.IsInfinity(m[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static Vector3 SafeNormalize(Vector3 v, Vector3 fallback)
        {
            float sqr = v.sqrMagnitude;
            if (sqr < 1e-6f || float.IsNaN(sqr) || float.IsInfinity(sqr))
            {
                return fallback;
            }
            return v / Mathf.Sqrt(sqr);
        }

        private static Quaternion SafeLookRotation(Vector3 forward, Vector3 up)
        {
            if (forward.sqrMagnitude < 1e-6f || up.sqrMagnitude < 1e-6f)
            {
                return Quaternion.identity;
            }
            if (Vector3.Cross(forward, up).sqrMagnitude < 1e-6f)
            {
                return Quaternion.identity;
            }
            return Quaternion.LookRotation(forward, up).normalized;
        }

        private static Quaternion SafeFromTo(Vector3 from, Vector3 to)
        {
            if (from.sqrMagnitude < 1e-6f || to.sqrMagnitude < 1e-6f)
            {
                return Quaternion.identity;
            }
            return Quaternion.FromToRotation(from.normalized, to.normalized).normalized;
        }

        private static Quaternion ClampRelativeAngle(Quaternion q, float maxDegrees)
        {
            q.ToAngleAxis(out float angle, out Vector3 axis);
            if (float.IsNaN(angle) || axis.sqrMagnitude < 1e-6f)
            {
                return Quaternion.identity;
            }
            if (angle > 180f) angle -= 360f;
            float clamped = Mathf.Clamp(angle, -maxDegrees, maxDegrees);
            return Quaternion.AngleAxis(clamped, axis.normalized);
        }
    }
}
