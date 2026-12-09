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

            ApplyDelta(HumanBodyBones.LeftShoulder, frame.LeftShoulderRotation);
            ApplyDelta(HumanBodyBones.LeftUpperArm, frame.LeftUpperArmRotation);
            ApplyDelta(HumanBodyBones.LeftLowerArm, frame.LeftLowerArmRotation);

            ApplyDelta(HumanBodyBones.RightShoulder, frame.RightShoulderRotation);
            ApplyDelta(HumanBodyBones.RightUpperArm, frame.RightUpperArmRotation);
            ApplyDelta(HumanBodyBones.RightLowerArm, frame.RightLowerArmRotation);

            ApplyHand(false, frame.LeftHand, leftGesture);
            ApplyHand(true, frame.RightHand, rightGesture);
        }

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

            float weight = Mathf.Clamp01(hand.Weight);

            for (int finger = 0; finger < 5; finger++)
            {
                for (int joint = 0; joint < 3; joint++)
                {
                    // Weight < 1 while a lost hand eases back to the rest pose (or a new one eases in).
                    Quaternion delta = Quaternion.Slerp(Quaternion.identity, hand.FingerRotations[finger * 3 + joint], weight);
                    if (delta == Quaternion.identity)
                    {
                        continue;
                    }

                    ApplyDelta(FingerBone(isRight, finger, joint), delta);
                }
            }
        }

        public void ApplyGesture(bool isRight, HandGesture gesture)
        {
            float[] curls = GestureCurls(gesture);
            if (curls == null)
            {
                return;
            }

            for (int finger = 0; finger < 5; finger++)
            {
                float curl = curls[finger];
                for (int joint = 0; joint < 3; joint++)
                {
                    float angle = curl * (joint == 0 ? 55f : joint == 1 ? 65f : 40f);
                    ApplyDelta(FingerBone(isRight, finger, joint), Quaternion.AngleAxis(angle, FingerCurlAxis));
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
