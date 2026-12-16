using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AvaTrack.Avatars;
using AvaTrack.Core.Mocap;
using AvaTrack.Core.Tracking;
using Newtonsoft.Json;
using UniGLTF;
using UniHumanoid;
using UnityEditor;
using UnityEngine;
using UniVRM10;
using Object = UnityEngine.Object;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Motion capture export. Poses a real VRM, records it, then reads the files back with UniVRM's own BVH parser and
    /// VRMA importer and compares where every joint ends up with where the avatar's joints were.
    /// </summary>
    public static class MotionCaptureSuite
    {
        private static readonly List<string> Passed = new List<string>();
        private static readonly List<string> Failed = new List<string>();

        [MenuItem("AvaTrack/Milestone 3/Run Motion Capture Suite")]
        public static void RunAll()
        {
            Passed.Clear();
            Failed.Clear();
            try { Run(); }
            catch (Exception ex) { Failed.Add("Unhandled exception: " + ex); }

            Directory.CreateDirectory(VerificationReportPaths.ReportDirectory);
            string report = VerificationReportPaths.Report("motion-capture-report.json");
            File.WriteAllText(report, JsonConvert.SerializeObject(new { passed = Passed, failed = Failed }, Formatting.Indented));
            if (Failed.Count > 0)
            {
                foreach (string f in Failed) Debug.LogError("[MotionCaptureSuite] FAIL " + f);
                throw new Exception($"[MotionCaptureSuite] {Failed.Count} check(s) FAILED. Report: {report}");
            }
            Debug.Log($"[MotionCaptureSuite] ALL {Passed.Count} CHECKS PASSED. Report written to {report}");
        }

        private static void Check(bool ok, string what) => (ok ? Passed : Failed).Add(what);

        private static void Run()
        {
            string vrm = Path.Combine(Application.streamingAssetsPath, "M2", "uLipSync-VRM1.vrm");
            var go = new GameObject("MocapHost");
            try
            {
                var host = go.AddComponent<AvaTrackAvatarHost>();
                Wait(host.LoadAsync(vrm));
                // A moved and turned avatar must not leak into the recording.
                host.Current.RootObject.transform.SetPositionAndRotation(new Vector3(3f, 1f, -2f), Quaternion.Euler(0f, 70f, 0f));

                Check(host.CanRecordMotion && host.Recorder == null, "a loaded VRM can be recorded");
                Record(host, "T-pose avatar", MotionSkeleton.Capture(host.Current.RootObject), 0.003f);

                // The same avatar, resting with its arms 45 degrees down.
                var rig = new HumanoidRigDriver(host.Current.RootObject);
                Transform root = host.Current.RootObject.transform;
                Transform left = rig.GetBone(HumanBodyBones.LeftUpperArm), right = rig.GetBone(HumanBodyBones.RightUpperArm);
                left.rotation = Quaternion.AngleAxis(45f, root.forward) * left.rotation;
                right.rotation = Quaternion.AngleAxis(-45f, root.forward) * right.rotation;
                MotionSkeleton aPose = MotionSkeleton.Capture(host.Current.RootObject);
                rig.ResetToRest();
                Vector3 arm = Bone(aPose, HumanBodyBones.LeftHand).RestPosition - Bone(aPose, HumanBodyBones.LeftUpperArm).RestPosition;
                Check(Vector3.Angle(arm, Vector3.left) < 1f, $"A-pose arms are straightened to a T-pose ({Vector3.Angle(arm, Vector3.left):F2} deg off)");
                Record(host, "A-pose avatar", aPose, 0.03f);

                Expressions(host);
            }
            finally
            {
                go.GetComponent<AvaTrackAvatarHost>()?.Unload();
                Object.DestroyImmediate(go);
            }
            Timing();
            Euler();
        }

        private static MotionBone Bone(MotionSkeleton s, HumanBodyBones b) => s.Bones.First(x => x.Bone == b);

        private static void Record(AvaTrackAvatarHost host, string label, MotionSkeleton skeleton, float tolerance)
        {
            Transform root = host.Current.RootObject.transform;
            var rig = new HumanoidRigDriver(host.Current.RootObject);
            var recorder = new MotionRecorder(skeleton);
            var truth = new List<Dictionary<HumanBodyBones, Vector3>>();
            var face = new UnifiedFaceFrame { IsValid = true };
            const int fps = 30, count = 46;

            for (int i = 0; i < count; i++)
            {
                float p = i / (float)(count - 1);
                var body = new UnifiedUpperBodyFrame { IsValid = true };
                body.SpineRotation = Quaternion.Euler(10f * p, 15f * p, -8f * p);
                body.NeckRotation = Quaternion.Euler(-10f * p, 20f * p, 5f * p);
                body.HeadRotation = Quaternion.Euler(20f * p, -35f * p, 15f * p);
                body.LeftUpperArmRotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(Vector3.left, new Vector3(-0.4f, -1f, 0.2f)), p);
                body.LeftLowerArmRotation = Quaternion.AngleAxis(110f * p, new Vector3(-1f, 0.3f, 0.2f).normalized);
                body.RightUpperArmRotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(Vector3.right, new Vector3(0.2f, -1f, 0f)), p);
                body.LeftHand.IsTracked = true;
                body.LeftHand.Weight = 1f;
                body.LeftHand.WristRotation = Quaternion.LookRotation(new Vector3(-1f + p, p, 0.3f * p), new Vector3(0.2f, 1f, -p));
                for (int f = 0; f < 15; f++) body.LeftHand.FingerRotations[f] = Quaternion.AngleAxis(30f * p, Vector3.forward);
                host.Current.ApplyUpperBody(body);

                face.SetWeight(ArkitBlendshape.JawOpen, p);
                face.SetWeight(ArkitBlendshape.EyeBlinkLeft, p);
                face.LeftEyeRotation = face.RightEyeRotation = Quaternion.Euler(5f * p, 20f * p, 0f);

                recorder.Sample(100.0 + i / (double)fps, face, i > 20 ? new Dictionary<string, float> { ["StarEyes"] = 1f } : null);
                truth.Add(skeleton.Bones.ToDictionary(b => b.Bone,
                    b => Quaternion.Inverse(root.rotation) * (rig.GetBone(b.Bone).position - root.position)));
            }
            rig.ResetToRest();
            MotionClip clip = recorder.Clip;
            Check(clip.Frames.Count == count && clip.Bones.Count >= 50 && clip.Bones[0].Bone == HumanBodyBones.Hips,
                $"{label}: {clip.Frames.Count} frames with {clip.Bones.Count} joints, no eye bones");

            string dir = Path.Combine(VerificationReportPaths.ReportDirectory, "mocap");
            Directory.CreateDirectory(dir);
            string name = Path.Combine(dir, label.Replace(' ', '-'));
            File.WriteAllText(name + ".bvh", BvhWriter.Write(clip, fps));
            File.WriteAllBytes(name + ".vrma", VrmaWriter.Write(clip, fps));
            CheckBvh(label, name + ".bvh", clip, truth, fps);
            CheckVrma(label, name + ".vrma", truth, fps, tolerance);
        }

        // ---- BVH: UniHumanoid parses it, then plain forward kinematics from the BVH rules ----

        private static void CheckBvh(string label, string path, MotionClip clip, List<Dictionary<HumanBodyBones, Vector3>> truth, int fps)
        {
            Bvh bvh = Bvh.Parse(File.ReadAllText(path));
            // UniHumanoid rounds the frame time to whole milliseconds, so read that one from the file.
            string timing = File.ReadLines(path).First(l => l.StartsWith("Frame Time:")).Substring(11);
            double step = double.Parse(timing, System.Globalization.CultureInfo.InvariantCulture);
            Check(bvh.FrameCount == truth.Count && Math.Abs(step - 1.0 / fps) < 1e-6,
                $"{label}: BVH has {bvh.FrameCount} frames at {1.0 / step:F2} fps");

            float worst = 0f, jump = 0f;
            for (int f = 0; f < truth.Count; f++)
            {
                void Visit(BvhNode node, Vector3 parentPos, Quaternion parentRot)
                {
                    if (node is BvhEndSite) return;
                    Vector3 pos = parentPos + parentRot * Raw(node);
                    Quaternion rot = parentRot;
                    foreach (BvhChannel c in node.Channels)
                    {
                        float v = bvh.GetChannel(node, c).Keys[f];
                        if (f > 0) jump = Mathf.Max(jump, Mathf.Abs(v - bvh.GetChannel(node, c).Keys[f - 1]));
                        switch (c)
                        {
                            case BvhChannel.Xposition: pos.x += v; break;
                            case BvhChannel.Yposition: pos.y += v; break;
                            case BvhChannel.Zposition: pos.z += v; break;
                            // Quaternion products don't depend on handedness; AngleAxis uses the same formula in both.
                            case BvhChannel.Xrotation: rot *= Quaternion.AngleAxis(v, Vector3.right); break;
                            case BvhChannel.Yrotation: rot *= Quaternion.AngleAxis(v, Vector3.up); break;
                            case BvhChannel.Zrotation: rot *= Quaternion.AngleAxis(v, Vector3.forward); break;
                        }
                    }
                    var bone = (HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), node.Name);
                    Vector3 want = truth[f][bone];
                    worst = Mathf.Max(worst, (pos / 100f - new Vector3(-want.x, want.y, want.z)).magnitude);
                    foreach (BvhNode child in node.Children) Visit(child, pos, rot);
                }
                Visit(bvh.Root, Vector3.zero, Quaternion.identity);
            }
            Check(worst < 0.002f, $"{label}: every BVH joint lands where the avatar's was (worst {worst * 1000f:F2} mm)");
            Check(jump < 60f, $"{label}: BVH angles don't flip between frames (largest step {jump:F1})");
        }

        // UniHumanoid may mirror offsets while parsing; read them from the file's own numbers.
        private static Vector3 Raw(BvhNode node) => new Vector3(node.Offset.x, node.Offset.y, node.Offset.z);

        // ---- VRMA: imported by UniVRM, sampled, and played back on the avatar ----

        private static void CheckVrma(string label, string path, List<Dictionary<HumanBodyBones, Vector3>> truth, int fps, float tolerance)
        {
            using GltfData data = new GlbLowLevelParser(path, File.ReadAllBytes(path)).Parse();
            using var importer = new VrmAnimationImporter(new VrmAnimationData(data));
            RuntimeGltfInstance instance = Wait(importer.LoadAsync(new ImmediateCaller()));
            try
            {
                var map = importer.GetHumanMap().ToDictionary(m => m.Item2, m => m.Item1);
                Check(truth[0].Keys.All(map.ContainsKey), $"{label}: UniVRM finds all {map.Count} joints in the .vrma");
                var avatar = instance.GetComponent<Animator>().avatar;
                Check(avatar != null && avatar.isValid && avatar.isHuman, $"{label}: UniVRM builds a valid humanoid from the .vrma");

                var animation = instance.GetComponent<Vrm10AnimationInstance>();
                AnimationClip clip = instance.GetComponent<Animation>().clip;
                Check(Mathf.Abs(clip.length - (truth.Count - 1) / (float)fps) < 0.01f, $"{label}: .vrma lasts {clip.length:F2} s");

                float worst = 0f;
                var time = (UnityEngine.Timeline.ITimeControl)animation;
                time.OnControlTimeStart();
                foreach (int f in new[] { 0, 10, 30, truth.Count - 1 })
                {
                    time.SetTime(Mathf.Min(f / (float)fps, clip.length - 1e-4f));
                    foreach (var pair in truth[f]) worst = Mathf.Max(worst, (map[pair.Key].position - pair.Value).magnitude);
                }
                Check(worst < 0.003f, $"{label}: every .vrma joint lands where the avatar's was (worst {worst * 1000f:F2} mm)");
                Check(animation.preset_blinkleft > 0.95f && animation.preset_blinkright < 0.05f && animation.preset_aa > 0.5f
                      && animation.custom_00 > 0.95f,
                    $"{label}: wink, mouth and a toggled custom expression are in the .vrma "
                    + $"({animation.preset_blinkleft:F2}, {animation.preset_blinkright:F2}, {animation.preset_aa:F2}, {animation.custom_00:F2})");
                Transform gaze = instance.GetComponentsInChildren<Transform>(true).First(t => t.name == "LookAt");
                Check(Quaternion.Angle(gaze.localRotation, Quaternion.Euler(5f, 20f, 0f)) < 0.5f, $"{label}: gaze is in the .vrma");

                // Played on a fresh copy of the avatar, the way a VRM app does it.
                string source = Path.Combine(Application.streamingAssetsPath, "M2", "uLipSync-VRM1.vrm");
                Vrm10Instance player = Wait(Vrm10.LoadPathAsync(source, awaitCaller: new ImmediateCaller()));
                try
                {
                    var bones = new HumanoidRigDriver(player.gameObject);
                    player.Runtime.VrmAnimation = animation;
                    player.Runtime.Process();
                    float apart = 0f;
                    foreach (HumanBodyBones b in new[] { HumanBodyBones.Head, HumanBodyBones.LeftHand, HumanBodyBones.RightHand, HumanBodyBones.LeftIndexDistal })
                    {
                        apart = Mathf.Max(apart, (bones.GetBone(b).position - truth[truth.Count - 1][b]).magnitude);
                    }
                    Check(apart < tolerance, $"{label}: played on another copy of the avatar, head, hands and fingertip match (worst {apart * 1000f:F1} mm)");
                    float wink = player.Runtime.Expression.GetWeight(ExpressionKey.BlinkLeft);
                    Check(wink > 0.95f, $"{label}: the wink plays too ({wink:F2})");
                }
                finally
                {
                    Object.DestroyImmediate(player.gameObject);
                }
            }
            finally
            {
                instance.Dispose();
            }
        }

        private static void Expressions(AvaTrackAvatarHost host)
        {
            string[] ids = host.Current.Expressions.Select(e => e.Id).ToArray();
            Check(ids.Distinct().Count() == ids.Length, $"every avatar expression has its own id ({ids.Length})");

            var vrm = ((VrmAvatarAdapter)host.Current).VrmInstance;
            var smile = new UnifiedFaceFrame { IsValid = true };
            smile.SetWeight(ArkitBlendshape.MouthSmileLeft, 1f);
            smile.SetWeight(ArkitBlendshape.MouthSmileRight, 1f);
            host.SetExpression("happy", 1f, true);
            host.SetExpression("happy", 1f, false);
            host.Current.ApplyFace(smile, host.RangeSettings);
            float happy = vrm.Runtime.Expression.GetWeight(ExpressionKey.Happy);
            Check(happy > 0.5f, $"after an expression hotkey is switched off, tracking drives that expression again ({happy:F2})");
        }

        private static void Timing()
        {
            var bones = new[] { new MotionBone { Bone = HumanBodyBones.Hips, Parent = -1, RestPosition = Vector3.up } };
            var clip = new MotionClip(bones);
            // Uneven frame times, as a real app has; rotation is proportional to time.
            double t = 5.0;
            var random = new System.Random(1);
            while (t <= 7.0)
            {
                clip.Frames.Add(new MotionFrame { Time = t, Rotations = new[] { Quaternion.Euler(0f, (float)(t - 5.0) * 40f, 0f) }, HipsPosition = Vector3.up });
                t += 0.01 + random.NextDouble() * 0.03;
            }
            foreach (int rate in new[] { 30, 60 })
            {
                MotionClip even = clip.Resample(rate);
                float worst = even.Frames.Max(f => Quaternion.Angle(f.Rotations[0], Quaternion.Euler(0f, (float)f.Time * 40f, 0f)));
                Check(worst < 0.1f && Math.Abs(even.Duration - clip.Duration) <= 1.0 / rate,
                    $"uneven frames resample to {rate} fps on time ({even.Frames.Count} frames, worst {worst:F3} deg)");
            }
            Check(new MotionClip(bones).Resample(30).Frames.Count == 0, "an empty recording resamples to nothing");
        }

        private static void Euler()
        {
            var random = new System.Random(2);
            float worst = 0f;
            for (int i = 0; i < 2000; i++)
            {
                float Next() => (float)random.NextDouble() * 2f - 1f;
                Quaternion q = i < 4
                    ? Quaternion.AngleAxis(i % 2 == 0 ? 90f : -90f, Vector3.right) * Quaternion.AngleAxis(i * 25f, Vector3.up)
                    : Quaternion.Normalize(new Quaternion(Next(), Next(), Next(), Next()));
                Vector3 e = BvhWriter.ToZxy(q);
                Quaternion back = Quaternion.AngleAxis(e.z, Vector3.forward) * Quaternion.AngleAxis(e.x, Vector3.right) * Quaternion.AngleAxis(e.y, Vector3.up);
                worst = Mathf.Max(worst, Quaternion.Angle(q, back));
            }
            Check(worst < 0.2f, $"BVH angles reproduce any rotation, straight up and down included (worst {worst:F3} deg)");
        }

        private static T Wait<T>(Task<T> task)
        {
            var until = DateTime.UtcNow.AddMinutes(3);
            while (!task.IsCompleted)
            {
                if (DateTime.UtcNow > until) throw new TimeoutException("task did not complete");
                System.Threading.Thread.Sleep(5);
            }
            return task.GetAwaiter().GetResult();
        }
    }
}
