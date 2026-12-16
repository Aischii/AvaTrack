using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

namespace AvaTrack.Core.Mocap
{
    /// <summary>
    /// Writes a <see cref="MotionClip"/> as VRM Animation (.vrma): a binary glTF with the VRMC_vrm_animation 1.0
    /// extension. Holds the body, the fingers, the gaze and the expressions.
    /// </summary>
    public static class VrmaWriter
    {
        private const string Extension = "VRMC_vrm_animation";

        public static byte[] Write(MotionClip source, int fps)
        {
            MotionClip clip = source.Resample(fps);
            int frames = clip.Frames.Count;
            if (frames == 0) throw new InvalidOperationException("The recording has no frames.");

            var buffer = new MemoryStream();
            var bin = new BinaryWriter(buffer); // little-endian, as glTF asks
            var views = new List<object>();
            var accessors = new List<object>();
            var samplers = new List<object>();
            var channels = new List<object>();
            var nodes = new List<Dictionary<string, object>>();

            int AddAccessor(string type, float[] min, float[] max, Action<MotionFrame> write)
            {
                long start = buffer.Position;
                foreach (MotionFrame f in clip.Frames) write(f);
                views.Add(new Dictionary<string, object>
                {
                    ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = buffer.Position - start,
                });
                var accessor = new Dictionary<string, object>
                {
                    ["bufferView"] = views.Count - 1, ["componentType"] = 5126, ["count"] = frames, ["type"] = type,
                };
                if (min != null) { accessor["min"] = min; accessor["max"] = max; }
                accessors.Add(accessor);
                return accessors.Count - 1;
            }

            int times = AddAccessor("SCALAR", new[] { 0f }, new[] { (float)clip.Frames[frames - 1].Time },
                f => bin.Write((float)f.Time));

            void AddChannel(int node, string path, int output)
            {
                samplers.Add(new { input = times, output, interpolation = "LINEAR" });
                channels.Add(new { sampler = samplers.Count - 1, target = new { node, path } });
            }

            void AddRotation(int node, Func<MotionFrame, Quaternion> get)
            {
                Quaternion last = Quaternion.identity;
                AddChannel(node, "rotation", AddAccessor("VEC4", null, null, f =>
                {
                    Quaternion q = Quaternion.Normalize(MotionClip.ToRightHanded(get(f)));
                    if (Quaternion.Dot(q, last) < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                    last = q;
                    bin.Write(q.x); bin.Write(q.y); bin.Write(q.z); bin.Write(q.w);
                }));
            }

            void AddTranslation(int node, Func<MotionFrame, Vector3> get)
            {
                AddChannel(node, "translation", AddAccessor("VEC3", null, null, f =>
                {
                    Vector3 v = get(f);
                    bin.Write(v.x); bin.Write(v.y); bin.Write(v.z);
                }));
            }

            // Skeleton: node 0 is the root, node i + 1 is joint i.
            var rootChildren = new List<int> { 1 };
            nodes.Add(new Dictionary<string, object> { ["name"] = "Root", ["children"] = rootChildren });
            var humanBones = new Dictionary<string, object>();
            for (int i = 0; i < clip.Bones.Count; i++)
            {
                MotionBone bone = clip.Bones[i];
                Vector3 local = MotionClip.ToRightHanded(
                    bone.Parent < 0 ? bone.RestPosition : bone.RestPosition - clip.Bones[bone.Parent].RestPosition);
                var node = new Dictionary<string, object>
                {
                    ["name"] = bone.Bone.ToString(), ["translation"] = new[] { local.x, local.y, local.z },
                };
                var children = new List<int>();
                for (int c = i + 1; c < clip.Bones.Count; c++) if (clip.Bones[c].Parent == i) children.Add(c + 1);
                if (children.Count > 0) node["children"] = children;
                nodes.Add(node);
                humanBones[BoneName(bone.Bone)] = new { node = i + 1 };
            }

            AddTranslation(1, f => MotionClip.ToRightHanded(f.HipsPosition));
            for (int i = 0; i < clip.Bones.Count; i++)
            {
                int joint = i;
                AddRotation(i + 1, f => f.Rotations[joint]);
            }

            int gaze = nodes.Count;
            nodes.Add(new Dictionary<string, object> { ["name"] = "LookAt" });
            rootChildren.Add(gaze);
            AddRotation(gaze, f => f.Gaze);

            // Expressions: the X position of one node each. UniVRM's importer needs these nodes last.
            var sceneNodes = new List<int> { 0 };
            var preset = new Dictionary<string, object>();
            var custom = new Dictionary<string, object>();
            for (int e = 0; e < clip.ExpressionNames.Count; e++)
            {
                int index = e;
                if (!clip.Frames.Any(f => f.Weight(index) > 0.001f)) continue;
                string name = clip.ExpressionNames[e];
                int node = nodes.Count;
                nodes.Add(new Dictionary<string, object> { ["name"] = "Expression_" + name });
                sceneNodes.Add(node);
                AddTranslation(node, f => new Vector3(Mathf.Clamp01(f.Weight(index)), 0f, 0f));
                (e < MotionClip.PresetExpressions.Length ? preset : custom)[name] = new { node };
            }

            var animation = new Dictionary<string, object>
            {
                ["specVersion"] = "1.0",
                ["humanoid"] = new { humanBones },
                ["lookAt"] = new { node = gaze, offsetFromHeadBone = new[] { 0f, 0f, 0f } },
            };
            var expressions = new Dictionary<string, object>();
            if (preset.Count > 0) expressions["preset"] = preset;
            if (custom.Count > 0) expressions["custom"] = custom;
            if (expressions.Count > 0) animation["expressions"] = expressions;

            string json = JsonConvert.SerializeObject(new Dictionary<string, object>
            {
                ["asset"] = new { version = "2.0", generator = "AvaTrack" },
                ["extensionsUsed"] = new[] { Extension },
                ["extensions"] = new Dictionary<string, object> { [Extension] = animation },
                ["scene"] = 0,
                ["scenes"] = new[] { new { nodes = sceneNodes } },
                ["nodes"] = nodes,
                ["animations"] = new[] { new { name = "Motion", samplers, channels } },
                ["accessors"] = accessors,
                ["bufferViews"] = views,
                ["buffers"] = new[] { new { byteLength = buffer.Length } },
            });
            return Glb(Encoding.UTF8.GetBytes(json), buffer.ToArray());
        }

        private static byte[] Glb(byte[] json, byte[] bin)
        {
            int jsonPad = (4 - json.Length % 4) % 4, binPad = (4 - bin.Length % 4) % 4;
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(0x46546C67u); // "glTF"
            w.Write(2u);
            w.Write((uint)(12 + 8 + json.Length + jsonPad + 8 + bin.Length + binPad));
            w.Write((uint)(json.Length + jsonPad));
            w.Write(0x4E4F534Au); // "JSON"
            w.Write(json);
            for (int i = 0; i < jsonPad; i++) w.Write((byte)' ');
            w.Write((uint)(bin.Length + binPad));
            w.Write(0x004E4942u); // "BIN"
            w.Write(bin);
            for (int i = 0; i < binPad; i++) w.Write((byte)0);
            return stream.ToArray();
        }

        /// <summary>VRM 1.0 bone name. Unity calls the thumb's metacarpal "Proximal" and its proximal "Intermediate".</summary>
        public static string BoneName(HumanBodyBones bone)
        {
            switch (bone)
            {
                case HumanBodyBones.LeftThumbProximal: return "leftThumbMetacarpal";
                case HumanBodyBones.LeftThumbIntermediate: return "leftThumbProximal";
                case HumanBodyBones.RightThumbProximal: return "rightThumbMetacarpal";
                case HumanBodyBones.RightThumbIntermediate: return "rightThumbProximal";
            }
            string name = bone.ToString();
            return char.ToLowerInvariant(name[0]) + name.Substring(1);
        }
    }
}
