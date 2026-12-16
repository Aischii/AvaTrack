using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace AvaTrack.Core.Mocap
{
    /// <summary>
    /// Writes a <see cref="MotionClip"/> as BVH: right-handed, +Y up, centimetres, T-pose rest, joints named after
    /// Unity's humanoid bones. BVH has no room for expressions or gaze.
    /// </summary>
    public static class BvhWriter
    {
        private const float Scale = 100f;

        public static string Write(MotionClip source, int fps)
        {
            MotionClip clip = source.Resample(fps);
            var sb = new StringBuilder(clip.Frames.Count * clip.Bones.Count * 24 + 8192);
            var order = new List<int>(clip.Bones.Count);
            sb.Append("HIERARCHY\n");
            WriteJoint(sb, clip, 0, 0, order);

            sb.Append("MOTION\nFrames: ").Append(clip.Frames.Count.ToString(CultureInfo.InvariantCulture));
            sb.Append("\nFrame Time: ").Append((1.0 / fps).ToString("0.########", CultureInfo.InvariantCulture)).Append('\n');

            var previous = new Vector3[clip.Bones.Count];
            foreach (MotionFrame frame in clip.Frames)
            {
                Vector3 hips = MotionClip.ToRightHanded(frame.HipsPosition) * Scale;
                Number(sb, hips.x);
                Number(sb.Append(' '), hips.y);
                Number(sb.Append(' '), hips.z);
                foreach (int i in order)
                {
                    Vector3 e = Nearest(ToZxy(MotionClip.ToRightHanded(frame.Rotations[i])), previous[i]);
                    previous[i] = e;
                    Number(sb.Append(' '), e.z);
                    Number(sb.Append(' '), e.x);
                    Number(sb.Append(' '), e.y);
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }

        /// <param name="order">Filled with joint indices in file order, which is also the order of the motion columns.</param>
        private static void WriteJoint(StringBuilder sb, MotionClip clip, int index, int depth, List<int> order)
        {
            order.Add(index);
            MotionBone bone = clip.Bones[index];
            string pad = new string('\t', depth);
            Vector3 offset = bone.Parent < 0
                ? Vector3.zero
                : MotionClip.ToRightHanded(bone.RestPosition - clip.Bones[bone.Parent].RestPosition) * Scale;

            sb.Append(pad).Append(bone.Parent < 0 ? "ROOT " : "JOINT ").Append(bone.Bone.ToString()).Append('\n');
            sb.Append(pad).Append("{\n");
            Offset(sb.Append(pad), offset);
            sb.Append(pad).Append(bone.Parent < 0
                ? "\tCHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation\n"
                : "\tCHANNELS 3 Zrotation Xrotation Yrotation\n");

            bool hasChild = false;
            for (int i = index + 1; i < clip.Bones.Count; i++)
            {
                if (clip.Bones[i].Parent != index) continue;
                hasChild = true;
                WriteJoint(sb, clip, i, depth + 1, order);
            }
            if (!hasChild)
            {
                // Leaf joints need an end point; carry on along the last segment.
                Vector3 tip = offset.sqrMagnitude > 1e-6f ? offset * 0.5f : Vector3.up;
                sb.Append(pad).Append("\tEnd Site\n").Append(pad).Append("\t{\n");
                Offset(sb.Append(pad).Append('\t'), tip);
                sb.Append(pad).Append("\t}\n");
            }
            sb.Append(pad).Append("}\n");
        }

        /// <summary>Degrees for R = Rz · Rx · Ry, which is how a BVH "Zrotation Xrotation Yrotation" joint is read.</summary>
        public static Vector3 ToZxy(Quaternion q)
        {
            q = Quaternion.Normalize(q);
            float m01 = 2f * (q.x * q.y - q.w * q.z), m11 = 1f - 2f * (q.x * q.x + q.z * q.z);
            float m20 = 2f * (q.x * q.z - q.w * q.y), m22 = 1f - 2f * (q.x * q.x + q.y * q.y);
            float m21 = 2f * (q.y * q.z + q.w * q.x);
            if (Mathf.Abs(m21) > 0.999999f)
            {
                // Straight up or down: Z and Y turn around the same axis, so Z takes all of it.
                float m00 = 1f - 2f * (q.y * q.y + q.z * q.z), m10 = 2f * (q.x * q.y + q.w * q.z);
                return new Vector3(Mathf.Sign(m21) * 90f, 0f, Mathf.Atan2(m10, m00) * Mathf.Rad2Deg);
            }
            return new Vector3(Mathf.Asin(m21), Mathf.Atan2(-m20, m22), Mathf.Atan2(-m01, m11)) * Mathf.Rad2Deg;
        }

        /// <summary>Picks the equivalent angles closest to the previous frame, so curves don't jump by 180 or 360.</summary>
        private static Vector3 Nearest(Vector3 e, Vector3 previous)
        {
            Vector3 a = Unwrap(e, previous);
            Vector3 b = Unwrap(new Vector3(180f - e.x, e.y + 180f, e.z + 180f), previous);
            return (a - previous).sqrMagnitude <= (b - previous).sqrMagnitude + 1e-3f ? a : b;
        }

        private static Vector3 Unwrap(Vector3 e, Vector3 p) => new Vector3(
            p.x + Mathf.DeltaAngle(p.x, e.x), p.y + Mathf.DeltaAngle(p.y, e.y), p.z + Mathf.DeltaAngle(p.z, e.z));

        private static void Offset(StringBuilder sb, Vector3 v)
        {
            Number(sb.Append("\tOFFSET "), v.x);
            Number(sb.Append(' '), v.y);
            Number(sb.Append(' '), v.z);
            sb.Append('\n');
        }

        private static void Number(StringBuilder sb, float v) => sb.Append(v.ToString("0.####", CultureInfo.InvariantCulture));
    }
}
