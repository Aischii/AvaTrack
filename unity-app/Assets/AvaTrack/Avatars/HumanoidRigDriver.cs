using System;
using System.Collections.Generic;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Tracking;
using UniHumanoid;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// Humanoid bone posing shared by the VRM and <c>.avatrack</c> adapters: applies upper-body and
    /// finger deltas on top of a captured rest pose, resolves bone transforms from either a
    /// UniHumanoid map or the Mecanim <see cref="Animator"/>, and restores the rest pose on reset.
    /// </summary>
    public sealed class HumanoidRigDriver
    {
        /// <summary>Local axis assumed to be the curl axis of Unity humanoid finger bones.</summary>
        private static readonly Vector3 FingerCurlAxis = Vector3.right;

        private readonly Transform _root;
        private readonly Humanoid _humanoid;
        private readonly Animator _animator;
        private readonly Dictionary<HumanBodyBones, Transform> _boneCache =
            new Dictionary<HumanBodyBones, Transform>();
        private readonly Dictionary<HumanBodyBones, Quaternion> _restRotations =
            new Dictionary<HumanBodyBones, Quaternion>();

        public HumanoidRigDriver(GameObject root)
        {
            if (root == null)
            {
                throw new ArgumentNullException(nameof(root));
            }

            _root = root.transform;
            _animator = root.GetComponent<Animator>();
            _humanoid = root.GetComponent<Humanoid>();
            CaptureRestPose();
        }

        public Animator Animator => _animator;

        /// <summary>Number of humanoid bones that resolved on this rig.</summary>
        public int ResolvedBoneCount => _restRotations.Count;

        public bool HasHumanoid =>
            (_animator != null && _animator.isHuman) || (_humanoid != null && _humanoid.Hips != null);

        public Transform GetBone(HumanBodyBones bone)
        {
            if (_boneCache.TryGetValue(bone, out Transform cached))
            {
                return cached;
            }

            Transform resolved = null;

            if (_humanoid != null)
            {
                resolved = _humanoid.GetBoneTransform(bone);
            }

            if (resolved == null && _animator != null && _animator.isHuman)
            {
                resolved = _animator.GetBoneTransform(bone);
            }

            _boneCache[bone] = resolved;
            return resolved;
        }

        public bool TryGetBone(HumanBodyBones bone, out Transform transform)
        {
            transform = GetBone(bone);
            return transform != null;
        }

        /// <summary>Snapshots every resolvable humanoid bone's local rotation as the rest pose.</summary>
        public void CaptureRestPose()
        {
            _restRotations.Clear();

            foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (bone == HumanBodyBones.LastBone)
                {
                    continue;
                }

                Transform transform = GetBone(bone);
                if (transform != null)
                {
                    _restRotations[bone] = transform.localRotation;
                }
            }
        }

        public void ApplyUpperBody(
            UnifiedUpperBodyFrame frame,
            HandGesture? leftGesture = null,
            HandGesture? rightGesture = null)
        {
            if (frame == null)
            {
                return;
            }

            ApplyDelta(HumanBodyBones.Spine, frame.SpineRotation);
            ApplyDelta(HumanBodyBones.Chest, frame.ChestRotation);
            ApplyDelta(HumanBodyBones.Neck, frame.NeckRotation);
            ApplyDelta(HumanBodyBones.Head, frame.HeadRotation);

            AimArm(false, frame.LeftUpperArmRotation, frame.LeftLowerArmRotation);
            AimArm(true, frame.RightUpperArmRotation, frame.RightLowerArmRotation);

            ApplyHand(false, frame.LeftHand, leftGesture);
            ApplyHand(true, frame.RightHand, rightGesture);
        }

        // ---- Direction aiming -------------------------------------------------------------------------
        // Tracking describes where each segment points in avatar space (the avatar faces +Z, +X is its right):
        //   upper arm  = UpperArmRotation * (left arm: -X, right arm: +X)
        //   lower arm  = LowerArmRotation * upper arm
        //   hand       = WristRotation: forward = towards the middle knuckle, up = palm normal (back of the hand)
        //   finger k   = FingerRotations[k] * previous segment (the first starts from the hand forward)
        // Each bone is turned so its own length axis points that way, whatever its local axes are.

        private void AimArm(bool isRight, Quaternion upperRotation, Quaternion lowerRotation)
        {
            Reset(isRight ? HumanBodyBones.RightShoulder : HumanBodyBones.LeftShoulder);
            HumanBodyBones upper = isRight ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm;
            HumanBodyBones lower = isRight ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm;
            HumanBodyBones hand = isRight ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand;
            Reset(upper);
            Reset(lower);
            Reset(hand);

            Vector3 upperDir = upperRotation * (isRight ? Vector3.right : Vector3.left);
            Vector3 lowerDir = lowerRotation * upperDir;
            Aim(upper, GetBone(lower), ToWorld(upperDir), 1f);
            Aim(lower, GetBone(hand), ToWorld(lowerDir), 1f);
        }

        private void AimHand(bool isRight, HandPoseFrame hand, float weight)
        {
            Transform handBone = GetBone(isRight ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
            Transform middle = GetBone(isRight ? HumanBodyBones.RightMiddleProximal : HumanBodyBones.LeftMiddleProximal);
            Transform index = GetBone(isRight ? HumanBodyBones.RightIndexProximal : HumanBodyBones.LeftIndexProximal);
            Transform little = GetBone(isRight ? HumanBodyBones.RightLittleProximal : HumanBodyBones.LeftLittleProximal);
            if (handBone == null) return;

            Vector3 forward = ToWorld(hand.WristRotation * Vector3.forward);
            Vector3 palmUp = ToWorld(hand.WristRotation * Vector3.up);
            Transform forearm = GetBone(isRight ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm);
            if (middle == null) return;

            // 1. Point the hand at the middle knuckle, find how far the palm must roll.
            Aim(HumanBodyBones.RightHand, handBone, middle, forward, weight);
            float roll = PalmRoll(isRight, handBone, middle, index, little, palmUp) * weight;

            // 2. A real forearm does most of a palm turn (both forearm bones rotate): give it 60%, then re-aim.
            if (forearm != null && Mathf.Abs(roll) > 0.01f)
            {
                Vector3 forearmAxis = (handBone.position - forearm.position).normalized;
                forearm.rotation = Quaternion.AngleAxis(Mathf.Clamp(roll * ForearmTwistShare, -100f, 100f), forearmAxis) * forearm.rotation;
                Aim(HumanBodyBones.RightHand, handBone, middle, forward, weight);
                roll = PalmRoll(isRight, handBone, middle, index, little, palmUp) * weight;
            }

            // 3. The hand rolls the rest.
            if (Mathf.Abs(roll) > 0.01f)
            {
                Vector3 axis = (middle.position - handBone.position).normalized;
                handBone.rotation = Quaternion.AngleAxis(roll, axis) * handBone.rotation;
            }
        }

        /// <summary>Share of a palm turn taken by the forearm twist.</summary>
        public const float ForearmTwistShare = 0.6f;

        /// <summary>Signed roll (degrees) around the hand's pointing axis that makes its palm face <paramref name="palmUp"/>.</summary>
        private static float PalmRoll(bool isRight, Transform handBone, Transform middle, Transform index, Transform little, Vector3 palmUp)
        {
            if (index == null || little == null) return 0f;
            Vector3 axis = (middle.position - handBone.position).normalized;
            Vector3 normal = Vector3.Cross(axis, index.position - little.position);
            if (isRight) normal = -normal;
            Vector3 have = Vector3.ProjectOnPlane(normal, axis);
            Vector3 want = Vector3.ProjectOnPlane(palmUp, axis);
            if (have.sqrMagnitude < 1e-8f || want.sqrMagnitude < 1e-8f) return 0f;
            return Vector3.SignedAngle(have, want, axis);
        }

        private void AimFingers(bool isRight, HandPoseFrame hand, float weight)
        {
            Vector3 handForward = ToWorld(hand.WristRotation * Vector3.forward);
            for (int finger = 0; finger < 5; finger++)
            {
                Vector3 dir = handForward;
                for (int joint = 0; joint < 3; joint++)
                {
                    HumanBodyBones bone = FingerBone(isRight, finger, joint);
                    Reset(bone);
                    Quaternion step = hand.FingerRotations[finger * 3 + joint];
                    dir = ToWorldRotation(step) * dir;
                    Transform t = GetBone(bone);
                    if (t == null) continue;
                    Transform child = joint < 2 ? GetBone(FingerBone(isRight, finger, joint + 1)) : null;
                    if (child != null) Aim(bone, child, dir, weight);
                    else AimByAxis(bone, t, dir, weight);
                }
            }
        }

        private Vector3 ToWorld(Vector3 avatarDir) => _root != null ? _root.TransformDirection(avatarDir) : avatarDir;

        private Quaternion ToWorldRotation(Quaternion avatarRot) =>
            _root != null ? _root.rotation * avatarRot * Quaternion.Inverse(_root.rotation) : avatarRot;

        private void Reset(HumanBodyBones bone)
        {
            Transform t = GetBone(bone);
            if (t != null && _restRotations.TryGetValue(bone, out Quaternion rest)) t.localRotation = rest;
        }

        private void Aim(HumanBodyBones bone, Transform child, Vector3 worldDir, float weight)
        {
            Aim(bone, GetBone(bone), child, worldDir, weight);
        }

        private static void Aim(HumanBodyBones _, Transform bone, Transform child, Vector3 worldDir, float weight)
        {
            if (bone == null || child == null || worldDir.sqrMagnitude < 1e-8f) return;
            Vector3 current = child.position - bone.position;
            if (current.sqrMagnitude < 1e-10f) return;
            Vector3 target = Vector3.Slerp(current.normalized, worldDir.normalized, Mathf.Clamp01(weight));
            bone.rotation = Quaternion.FromToRotation(current, target) * bone.rotation;
        }

        /// <summary>For end bones with no child: the length axis is the parent-to-bone direction at rest.</summary>
        private void AimByAxis(HumanBodyBones bone, Transform t, Vector3 worldDir, float weight)
        {
            if (!_endAxes.TryGetValue(bone, out Vector3 localAxis))
            {
                Transform parent = t.parent;
                Vector3 axis = parent != null ? t.position - parent.position : t.up;
                localAxis = Quaternion.Inverse(t.rotation) * axis.normalized;
                _endAxes[bone] = localAxis;
            }
            Vector3 current = t.rotation * localAxis;
            Vector3 target = Vector3.Slerp(current, worldDir.normalized, Mathf.Clamp01(weight));
            t.rotation = Quaternion.FromToRotation(current, target) * t.rotation;
        }

        private readonly Dictionary<HumanBodyBones, Vector3> _endAxes = new Dictionary<HumanBodyBones, Vector3>();

        /// <summary>
        /// Poses one hand. A gesture override wins over tracked finger rotations; otherwise the
        /// tracked 15 finger deltas are applied.
        /// </summary>
        public void ApplyHand(bool isRight, HandPoseFrame hand, HandGesture? gestureOverride)
        {
            if (gestureOverride.HasValue)
            {
                ApplyGesture(isRight, gestureOverride.Value);
                return;
            }

            if (hand == null || !hand.IsTracked || hand.Weight <= 0f)
            {
                return;
            }

            // Weight < 1 while a lost hand eases back to the rest pose (or a new one eases in).
            float weight = Mathf.Clamp01(hand.Weight);
            AimHand(isRight, hand, weight);
            AimFingers(isRight, hand, weight);
        }

        public void ApplyGesture(bool isRight, HandGesture gesture)
        {
            float[] curls = GestureCurls(gesture);
            if (curls == null)
            {
                return;
            }

            Transform handBone = GetBone(isRight ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
            Transform middle = GetBone(isRight ? HumanBodyBones.RightMiddleProximal : HumanBodyBones.LeftMiddleProximal);
            Transform index = GetBone(isRight ? HumanBodyBones.RightIndexProximal : HumanBodyBones.LeftIndexProximal);
            Transform little = GetBone(isRight ? HumanBodyBones.RightLittleProximal : HumanBodyBones.LeftLittleProximal);

            bool hasPalmFrame = handBone != null && middle != null && index != null && little != null;
            Vector3 fingerCurlAxisWorld = Vector3.zero;
            Vector3 thumbCurlAxisWorld = Vector3.zero;

            if (hasPalmFrame)
            {
                Vector3 forward = (middle.position - handBone.position).normalized;
                Vector3 across = index.position - little.position;
                Vector3 palmUp = Vector3.Cross(forward, across);
                if (isRight) palmUp = -palmUp;

                Vector3 palmDown = -palmUp.normalized;
                Vector3 axis = Vector3.Cross(forward, palmDown);
                if (axis.sqrMagnitude > 1e-6f)
                {
                    fingerCurlAxisWorld = axis.normalized;
                    thumbCurlAxisWorld = Vector3.Slerp(fingerCurlAxisWorld, palmUp.normalized, 0.35f).normalized;
                }
                else
                {
                    hasPalmFrame = false;
                }
            }

            for (int finger = 0; finger < 5; finger++)
            {
                for (int joint = 0; joint < 3; joint++)
                {
                    Reset(FingerBone(isRight, finger, joint));
                }

                float curl = curls[finger];
                if (curl <= 0.001f) continue;

                for (int joint = 0; joint < 3; joint++)
                {
                    float angle = curl * (joint == 0 ? 55f : joint == 1 ? 65f : 40f);
                    HumanBodyBones bone = FingerBone(isRight, finger, joint);
                    if (hasPalmFrame)
                    {
                        Transform t = GetBone(bone);
                        if (t != null)
                        {
                            Vector3 worldAxis = finger == 0 ? thumbCurlAxisWorld : fingerCurlAxisWorld;
                            t.rotation = Quaternion.AngleAxis(angle, worldAxis) * t.rotation;
                        }
                    }
                    else
                    {
                        ApplyDelta(bone, Quaternion.AngleAxis(angle, FingerCurlAxis));
                    }
                }
            }
        }

        public void ApplyEyeGaze(UnifiedFaceFrame frame)
        {
            if (frame == null)
            {
                return;
            }

            ApplyAbsolute(HumanBodyBones.LeftEye, frame.LeftEyeRotation);
            ApplyAbsolute(HumanBodyBones.RightEye, frame.RightEyeRotation);
        }

        /// <summary>Restores every bone to the rest pose captured at construction time.</summary>
        public void ResetToRest()
        {
            foreach (var pair in _restRotations)
            {
                Transform bone = GetBone(pair.Key);
                if (bone != null)
                {
                    bone.localRotation = pair.Value;
                }
            }
        }

        private void ApplyDelta(HumanBodyBones bone, Quaternion delta)
        {
            Transform transform = GetBone(bone);
            if (transform == null)
            {
                return;
            }

            Quaternion rest = _restRotations.TryGetValue(bone, out Quaternion stored)
                ? stored
                : Quaternion.identity;
            transform.localRotation = rest * delta;
        }

        private void ApplyAbsolute(HumanBodyBones bone, Quaternion rotation)
        {
            Transform transform = GetBone(bone);
            if (transform == null)
            {
                return;
            }

            Quaternion rest = _restRotations.TryGetValue(bone, out Quaternion stored)
                ? stored
                : Quaternion.identity;
            transform.localRotation = rest * rotation;
        }

        /// <summary>Per-finger curl amount (0 = straight, 1 = fully closed) for the 8 documented gestures.</summary>
        private static float[] GestureCurls(HandGesture gesture)
        {
            switch (gesture)
            {
                case HandGesture.Neutral:
                case HandGesture.Open:
                    return new[] { 0f, 0f, 0f, 0f, 0f };
                case HandGesture.Fist:
                    return new[] { 0.8f, 1f, 1f, 1f, 1f };
                case HandGesture.Point:
                    return new[] { 0.7f, 0f, 1f, 1f, 1f };
                case HandGesture.Victory:
                    return new[] { 0.7f, 0f, 0f, 1f, 1f };
                case HandGesture.RockNRoll:
                    return new[] { 0.7f, 0f, 1f, 0f, 1f };
                case HandGesture.FingerGun:
                    return new[] { 0f, 0f, 1f, 1f, 1f };
                case HandGesture.ThumbsUp:
                    return new[] { 0f, 1f, 1f, 1f, 1f };
                default:
                    return null;
            }
        }

        private static HumanBodyBones FingerBone(bool isRight, int finger, int joint)
        {
            // Unity orders fingers Thumb -> Little and joints Proximal -> Distal, three per finger,
            // contiguously, for each hand.
            int baseIndex = isRight
                ? (int)HumanBodyBones.RightThumbProximal
                : (int)HumanBodyBones.LeftThumbProximal;
            return (HumanBodyBones)(baseIndex + finger * 3 + joint);
        }
    }
}
