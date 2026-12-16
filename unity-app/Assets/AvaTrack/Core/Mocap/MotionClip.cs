using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvaTrack.Core.Mocap
{
    /// <summary>One humanoid joint of a recorded skeleton, described in its T-pose.</summary>
    public sealed class MotionBone
    {
        public HumanBodyBones Bone;

        /// <summary>Index of the parent joint in <see cref="MotionClip.Bones"/>; -1 for the hips.</summary>
        public int Parent;

        /// <summary>T-pose position in avatar space, metres (+Y up, the avatar faces +Z).</summary>
        public Vector3 RestPosition;
    }

    /// <summary>One sampled moment of the avatar's motion.</summary>
    public sealed class MotionFrame
    {
        public double Time;

        /// <summary>Per joint: rotation relative to its parent joint, where identity is the T-pose.</summary>
        public Quaternion[] Rotations;

        /// <summary>Hips position in avatar space, metres.</summary>
        public Vector3 HipsPosition;

        /// <summary>Gaze direction relative to the head.</summary>
        public Quaternion Gaze = Quaternion.identity;

        /// <summary>Weights in the order of <see cref="MotionClip.ExpressionNames"/>; may be shorter than that list.</summary>
        public float[] Expressions = Array.Empty<float>();

        public float Weight(int expression) => expression < Expressions.Length ? Expressions[expression] : 0f;
    }

    /// <summary>
    /// Recorded avatar motion, independent of the avatar's own bone axes, so it can be written to any
    /// humanoid animation format.
    /// </summary>
    public sealed class MotionClip
    {
        /// <summary>VRM 1.0 preset names that a .vrma may animate and that tracking produces.</summary>
        public static readonly string[] PresetExpressions =
        {
            "happy", "angry", "sad", "relaxed", "surprised", "aa", "ih", "ou", "ee", "oh", "blinkLeft", "blinkRight",
        };

        public MotionClip(IReadOnlyList<MotionBone> bones)
        {
            Bones = bones ?? throw new ArgumentNullException(nameof(bones));
            ExpressionNames.AddRange(PresetExpressions);
        }

        /// <summary>Joints, parents before children; the hips come first.</summary>
        public IReadOnlyList<MotionBone> Bones { get; }

        /// <summary>The presets above, then any avatar-specific expressions that were switched on.</summary>
        public List<string> ExpressionNames { get; } = new List<string>();

        public List<MotionFrame> Frames { get; } = new List<MotionFrame>();

        public double Duration => Frames.Count < 2 ? 0d : Frames[Frames.Count - 1].Time - Frames[0].Time;

        /// <summary>Copy with evenly spaced frames that start at time 0.</summary>
        public MotionClip Resample(int fps)
        {
            if (fps <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
            var result = new MotionClip(Bones);
            result.ExpressionNames.Clear();
            result.ExpressionNames.AddRange(ExpressionNames);
            if (Frames.Count == 0) return result;

            double start = Frames[0].Time;
            int count = (int)Math.Floor(Duration * fps + 1e-4) + 1;
            int at = 0;
            for (int i = 0; i < count; i++)
            {
                double time = i / (double)fps;
                while (at < Frames.Count - 2 && Frames[at + 1].Time - start <= time) at++;
                MotionFrame a = Frames[at];
                MotionFrame b = Frames[Math.Min(at + 1, Frames.Count - 1)];
                double span = b.Time - a.Time;
                float t = span > 1e-9 ? Mathf.Clamp01((float)((time - (a.Time - start)) / span)) : 0f;

                var rotations = new Quaternion[Bones.Count];
                for (int j = 0; j < rotations.Length; j++)
                {
                    rotations[j] = Quaternion.Slerp(a.Rotations[j], b.Rotations[j], t);
                }
                var weights = new float[ExpressionNames.Count];
                for (int e = 0; e < weights.Length; e++) weights[e] = Mathf.Lerp(a.Weight(e), b.Weight(e), t);

                result.Frames.Add(new MotionFrame
                {
                    Time = time,
                    Rotations = rotations,
                    HipsPosition = Vector3.Lerp(a.HipsPosition, b.HipsPosition, t),
                    Gaze = Quaternion.Slerp(a.Gaze, b.Gaze, t),
                    Expressions = weights,
                });
            }
            return result;
        }

        // Unity is left-handed; BVH and glTF are right-handed. Flipping X keeps the avatar facing +Z.
        internal static Vector3 ToRightHanded(Vector3 v) => new Vector3(-v.x, v.y, v.z);

        internal static Quaternion ToRightHanded(Quaternion q) => new Quaternion(q.x, -q.y, -q.z, q.w);
    }
}
