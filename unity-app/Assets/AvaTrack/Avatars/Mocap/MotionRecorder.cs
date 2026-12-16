using System;
using System.Collections.Generic;
using System.Linq;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Mocap;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// The avatar's humanoid joints and their T-pose, captured right after loading while the avatar is still in its
    /// rest pose. Arms that rest lower than a T-pose (A-pose avatars) are straightened on paper, not on the avatar.
    /// </summary>
    public sealed class MotionSkeleton
    {
        /// <summary>An arm segment this far from horizontal counts as A-pose. Smaller offsets are the model's own T-pose.</summary>
        private const float TPoseTolerance = 10f;

        private readonly Transform _root;
        private readonly Transform[] _transforms;
        private readonly Quaternion[] _restInverse;

        private MotionSkeleton(Transform root, List<MotionBone> bones, List<Transform> transforms, Quaternion[] rest)
        {
            _root = root;
            Bones = bones;
            _transforms = transforms.ToArray();
            _restInverse = rest.Select(Quaternion.Inverse).ToArray();
        }

        public IReadOnlyList<MotionBone> Bones { get; }

        /// <summary>Returns null when the avatar has no humanoid hips.</summary>
        public static MotionSkeleton Capture(GameObject avatar)
        {
            if (avatar == null) return null;
            Transform root = avatar.transform;
            var rig = new HumanoidRigDriver(avatar);
            Transform hips = rig.GetBone(HumanBodyBones.Hips);
            if (hips == null) return null;

            var found = new List<(HumanBodyBones bone, Transform t, int depth)>();
            foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
            {
                // Gaze is recorded as a look direction, and VRM animation has no room for eye bones.
                if (bone == HumanBodyBones.LastBone || bone == HumanBodyBones.LeftEye || bone == HumanBodyBones.RightEye
                    || bone == HumanBodyBones.Jaw) continue;
                Transform t = rig.GetBone(bone);
                if (t == null || !t.IsChildOf(hips) || found.Any(f => f.t == t)) continue;
                int depth = 0;
                for (Transform p = t; p != hips; p = p.parent) depth++;
                found.Add((bone, t, depth));
            }
            found = found.OrderBy(f => f.depth).ToList();

            Quaternion toRoot = Quaternion.Inverse(root.rotation);
            var bones = new List<MotionBone>();
            List<Transform> transforms = found.Select(f => f.t).ToList();
            Vector3[] position = transforms.Select(t => toRoot * (t.position - root.position)).ToArray();
            var straighten = new Quaternion[found.Count];
            var rest = new Quaternion[found.Count];
            for (int i = 0; i < found.Count; i++)
            {
                int parent = -1;
                for (Transform p = transforms[i]; parent < 0 && p != hips;)
                {
                    p = p.parent;
                    parent = transforms.IndexOf(p);
                }

                straighten[i] = parent < 0 ? Quaternion.identity : straighten[parent];
                Vector3 side = ArmSegment(found[i].bone, out HumanBodyBones next);
                int child = side == Vector3.zero ? -1 : found.FindIndex(f => f.bone == next);
                if (child >= 0)
                {
                    Vector3 along = position[child] - position[i];
                    straighten[i] = Vector3.Angle(along, side) > TPoseTolerance
                        ? Quaternion.FromToRotation(along, side)
                        : Quaternion.identity;
                }

                rest[i] = straighten[i] * (toRoot * transforms[i].rotation);
                bones.Add(new MotionBone
                {
                    Bone = found[i].bone,
                    Parent = parent,
                    RestPosition = parent < 0
                        ? position[i]
                        : bones[parent].RestPosition + straighten[parent] * (position[i] - position[parent]),
                });
            }
            return new MotionSkeleton(root, bones, transforms, rest);
        }

        private static Vector3 ArmSegment(HumanBodyBones bone, out HumanBodyBones next)
        {
            switch (bone)
            {
                case HumanBodyBones.LeftUpperArm: next = HumanBodyBones.LeftLowerArm; return Vector3.left;
                case HumanBodyBones.LeftLowerArm: next = HumanBodyBones.LeftHand; return Vector3.left;
                case HumanBodyBones.LeftHand: next = HumanBodyBones.LeftMiddleProximal; return Vector3.left;
                case HumanBodyBones.RightUpperArm: next = HumanBodyBones.RightLowerArm; return Vector3.right;
                case HumanBodyBones.RightLowerArm: next = HumanBodyBones.RightHand; return Vector3.right;
                case HumanBodyBones.RightHand: next = HumanBodyBones.RightMiddleProximal; return Vector3.right;
                default: next = HumanBodyBones.LastBone; return Vector3.zero;
            }
        }

        /// <summary>Reads the avatar's current pose. Returns null once the avatar is gone.</summary>
        internal MotionFrame Read(double time)
        {
            if (_root == null) return null;
            Quaternion toRoot = Quaternion.Inverse(_root.rotation);
            var turned = new Quaternion[_transforms.Length];
            var local = new Quaternion[_transforms.Length];
            for (int i = 0; i < _transforms.Length; i++)
            {
                if (_transforms[i] == null) return null;
                turned[i] = toRoot * _transforms[i].rotation * _restInverse[i];
                int parent = Bones[i].Parent;
                local[i] = Quaternion.Normalize(parent < 0 ? turned[i] : Quaternion.Inverse(turned[parent]) * turned[i]);
            }
            return new MotionFrame
            {
                Time = time,
                Rotations = local,
                HipsPosition = toRoot * (_transforms[0].position - _root.position),
            };
        }
    }

    /// <summary>Samples the posed avatar into a <see cref="MotionClip"/>, at most <see cref="SamplesPerSecond"/> times a second.</summary>
    public sealed class MotionRecorder
    {
        public const double SamplesPerSecond = 60d;

        /// <summary>Recording stops by itself after ten minutes.</summary>
        public const double MaxSeconds = 600d;

        private readonly MotionSkeleton _skeleton;
        private double _next = double.NegativeInfinity;

        public MotionRecorder(MotionSkeleton skeleton)
        {
            _skeleton = skeleton ?? throw new ArgumentNullException(nameof(skeleton));
            Clip = new MotionClip(skeleton.Bones);
        }

        public MotionClip Clip { get; }
        public bool IsFull => Clip.Duration >= MaxSeconds;

        /// <param name="face">The face as the avatar shows it (range sliders applied), or null.</param>
        /// <param name="toggled">Expressions set by hotkey; these replace the tracked weight.</param>
        public void Sample(double time, UnifiedFaceFrame face, IReadOnlyDictionary<string, float> toggled)
        {
            if (IsFull || time < _next) return;
            MotionFrame frame = _skeleton.Read(time);
            if (frame == null) return;
            // Keep to the 60 Hz grid, so a 60 fps app isn't cut to 30 by timing jitter.
            const double step = 1d / SamplesPerSecond;
            _next = Math.Max(_next + step, time + step * 0.5);

            var weights = new List<float>(new float[Clip.ExpressionNames.Count]);
            if (face != null)
            {
                VrmExpressionWeights w = ArkitToVrmExpression.Synthesize(face);
                // Same order as MotionClip.PresetExpressions.
                float[] tracked =
                {
                    w.Happy, w.Angry, w.Sad, w.Relaxed, w.Surprised, w.Aa, w.Ih, w.Ou, w.Ee, w.Oh, w.BlinkLeft, w.BlinkRight,
                };
                for (int i = 0; i < tracked.Length; i++) weights[i] = tracked[i];
                frame.Gaze = Quaternion.Slerp(face.LeftEyeRotation, face.RightEyeRotation, 0.5f);
            }
            if (toggled != null)
            {
                foreach (KeyValuePair<string, float> pair in toggled)
                {
                    if (pair.Key.StartsWith("look", StringComparison.Ordinal)) continue; // not allowed in a .vrma
                    if (pair.Key == "blink")
                    {
                        Set("blinkLeft", pair.Value, weights);
                        Set("blinkRight", pair.Value, weights);
                    }
                    else Set(pair.Key, pair.Value, weights);
                }
            }
            frame.Expressions = weights.ToArray();
            Clip.Frames.Add(frame);
        }

        private void Set(string name, float value, List<float> weights)
        {
            int index = Clip.ExpressionNames.IndexOf(name);
            if (index >= 0)
            {
                weights[index] = value;
                return;
            }
            Clip.ExpressionNames.Add(name);
            weights.Add(value);
        }
    }
}
