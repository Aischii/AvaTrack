using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Avatars;
using AvaTrack.Core.Avatars;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Cross-version check for docs/04: loads the <c>ExporterSample.avatrack</c> that the Unity 2022.3 exporter
    /// suite (vcc-exporter: AvaTrack.Exporter.Tests.ExporterVerificationSuite) produced, and proves the Unity 6
    /// runtime reads its hand-written manifest, mounts its bundle, and drives its springs, FX and face.
    /// Run the exporter suite first.
    /// </summary>
    public static class M2ExporterInteropSuite
    {
        public static string SamplePath => Path.GetFullPath(Path.Combine(
            Application.dataPath, "..", "..", "vcc-exporter", "artifacts", "verification", "ExporterSample.avatrack"));

        private static readonly List<string> Passed = new List<string>();
        private static readonly List<string> Failed = new List<string>();

        [MenuItem("AvaTrack/Milestone 2/Run M2 Exporter Interop Suite")]
        public static void RunAll()
        {
            Passed.Clear();
            Failed.Clear();

            try
            {
                Run();
            }
            catch (Exception ex)
            {
                Failed.Add("Unhandled exception: " + ex);
            }

            Directory.CreateDirectory(VerificationReportPaths.ReportDirectory);
            string reportPath = VerificationReportPaths.Report("m2exporter-interop-report.json");
            File.WriteAllText(reportPath, JsonConvert.SerializeObject(new Dictionary<string, object>
            {
                ["timestampUtc"] = DateTime.UtcNow.ToString("o"),
                ["unityVersion"] = Application.unityVersion,
                ["sample"] = SamplePath,
                ["passed"] = Passed,
                ["failed"] = Failed,
            }, Formatting.Indented));

            if (Failed.Count > 0)
            {
                foreach (string f in Failed)
                {
                    Debug.LogError("[M2ExporterInteropSuite] FAIL " + f);
                }
                throw new Exception($"[M2ExporterInteropSuite] {Failed.Count} check(s) FAILED. Report: {reportPath}");
            }

            Debug.Log($"[M2ExporterInteropSuite] ALL {Passed.Count} INTEROP CHECKS PASSED. Report written to {reportPath}");
        }

        private static void Run()
        {
            if (!Check(File.Exists(SamplePath), $"exporter sample exists at {SamplePath}"))
            {
                return;
            }

            using (AvaTrackArchive archive = AvaTrackArchive.Open(SamplePath))
            {
                AvaTrackManifest m = archive.Manifest;
                Check(archive.Warnings.Count == 0, $"archive validates with no warnings [{string.Join("; ", archive.Warnings)}]");
                Check(m.AvatarId.StartsWith("vrc-"), $"avatarId parsed ({m.AvatarId})");
                Check(m.DisplayName == "Exporter Sample", "displayName parsed");
                Check(m.SourceUnityVersion.StartsWith("2022.3"), $"sourceUnityVersion ({m.SourceUnityVersion})");
                Check(m.FaceMapping.DetectedTier == "PerfectSync" && m.FaceMapping.VisemeBlendshapes.Count == 15,
                    "faceMapping + 15 visemes parsed");
                Check(m.SpringBones.Chains.Count == 3 && m.SpringBones.Colliders.Count == 2, "3 chains + 2 colliders parsed");
                Check(m.SpringBones.Colliders.Any(c => c.Shape == "Capsule" && c.Tail != null), "capsule tail parsed");
                Check(m.Expressions.Parameters.Count == 2 && m.Expressions.MenuItems.Count == 2
                      && m.Expressions.MenuItems[1].SubMenu?.Count == 1,
                    "parameters + nested menu parsed");
                Check(archive.PreviewPng != null && archive.PreviewPng.Length > 0, "preview.png present");
            }

            var loader = new AvaTrackBundleLoader();
            IAvatarAdapter adapter = AwaitSync(loader.LoadAsync(SamplePath), "Exporter sample load");
            GameObject root = adapter?.RootObject;
            try
            {
                var bundle = adapter as AvaTrackBundleAdapter;
                if (!Check(bundle != null && root != null, "2022.3-built bundle instantiates in Unity 6"))
                {
                    return;
                }

                Check(root.GetComponentsInChildren<MonoBehaviour>(true).All(b => b != null),
                    "no missing scripts on the instance");
                var body = root.transform.Find("Body")?.GetComponent<SkinnedMeshRenderer>();
                Check(body != null && body.sharedMaterial != null && body.sharedMaterial.shader != null
                      && body.sharedMaterial.shader.isSupported,
                    $"material shader supported ({body?.sharedMaterial?.shader?.name})");
                Check(bundle.Detection.IsPerfectSync, "runtime re-detects Perfect Sync from the mesh");
                Check(bundle.HasFxController, "FX controller bound");

                AvaTrackSpringBoneRig rig = bundle.SpringRig;
                Check(rig != null && rig.ChainCount == 3, $"3 spring chains simulated ({rig?.ChainCount}) [{string.Join("; ", rig?.Warnings ?? new string[0])}]");
                Check(rig != null && rig.ManifestColliderCount == 2, $"2 manifest colliders ({rig?.ManifestColliderCount})");

                Check(adapter.Expressions.Any(e => e.Id == "Ears") && adapter.Expressions.Any(e => e.Id == "TailWag"),
                    $"expressions listed [{string.Join(", ", adapter.Expressions.Select(e => e.Id))}]");

                Animator animator = bundle.HumanoidAnimator;
                adapter.SetExpression("Ears", 0f, false);
                bool off = animator != null && !animator.GetBool("Ears");
                adapter.SetExpression("Ears", 1f, true);
                bool on = animator != null && animator.GetBool("Ears");
                Check(off && on, "'Ears' toggle drives the bundled FX parameter");
            }
            finally
            {
                adapter?.Dispose();
                if (root != null)
                {
                    UnityEngine.Object.DestroyImmediate(root);
                }
            }
        }

        private static bool Check(bool condition, string label)
        {
            (condition ? Passed : Failed).Add(label);
            return condition;
        }

        private static T AwaitSync<T>(Task<T> task, string label, int timeoutMs = 180000)
        {
            var sw = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    throw new TimeoutException($"{label} did not complete within {timeoutMs}ms.");
                }
                Thread.Sleep(10);
            }

            if (task.IsFaulted)
            {
                throw task.Exception?.GetBaseException() ?? new Exception($"{label} failed.");
            }

            return task.GetAwaiter().GetResult();
        }
    }
}
