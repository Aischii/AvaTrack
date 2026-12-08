using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AvaTrack.Exporter.Editor
{
    public static class M0LilToonSmokeBuilder
    {
        private const string TempAssetFolder = "Assets/M0SmokeTemp";
        private const string BundleName = "m0_liltoon_test.bundle";

        [MenuItem("AvaTrack/Milestone 0/Build lilToon Smoke Bundle")]
        public static void BuildSmokeBundle()
        {
            Shader lilToonShader = Shader.Find("lilToon");
            if (lilToonShader == null)
            {
                throw new InvalidOperationException("M0 Smoke Build Failed: Shader.Find(\"lilToon\") returned null.");
            }

            if (!AssetDatabase.IsValidFolder(TempAssetFolder))
            {
                AssetDatabase.CreateFolder("Assets", "M0SmokeTemp");
            }

            string matPath = $"{TempAssetFolder}/M0LilToonMat.mat";
            string prefabPath = $"{TempAssetFolder}/M0LilToonAvatarStub.prefab";

            var mat = new Material(lilToonShader)
            {
                name = "M0LilToonMat",
                color = new Color(0.45f, 0.78f, 0.96f, 1.0f)
            };

            if (mat.HasProperty("_Color"))
            {
                mat.SetColor("_Color", new Color(0.45f, 0.78f, 0.96f, 1.0f));
            }
            if (mat.HasProperty("_UseRim"))
            {
                mat.SetFloat("_UseRim", 1f);
            }
            if (mat.HasProperty("_RimColor"))
            {
                mat.SetColor("_RimColor", new Color(1.0f, 0.9f, 0.7f, 1.0f));
            }
            if (mat.HasProperty("_UseShadow"))
            {
                mat.SetFloat("_UseShadow", 1f);
            }

            AssetDatabase.CreateAsset(mat, matPath);

            var root = new GameObject("M0LilToonAvatarStub");
            try
            {
                var head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                head.name = "HeadSphere";
                head.transform.SetParent(root.transform, false);
                head.transform.localPosition = new Vector3(0f, 1.4f, 0f);
                head.transform.localScale = Vector3.one * 0.45f;
                head.GetComponent<Renderer>().sharedMaterial = mat;

                var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                body.name = "BodyCapsule";
                body.transform.SetParent(root.transform, false);
                body.transform.localPosition = new Vector3(0f, 0.8f, 0f);
                body.transform.localScale = new Vector3(0.45f, 0.5f, 0.35f);
                body.GetComponent<Renderer>().sharedMaterial = mat;

                PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            string bundleOutDir = Path.GetFullPath("Temp/M0Bundles");
            if (Directory.Exists(bundleOutDir))
            {
                Directory.Delete(bundleOutDir, true);
            }
            Directory.CreateDirectory(bundleOutDir);

            var builds = new[]
            {
                new AssetBundleBuild
                {
                    assetBundleName = BundleName,
                    assetNames = new[] { prefabPath, matPath }
                }
            };

            AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(
                bundleOutDir,
                builds,
                BuildAssetBundleOptions.None,
                BuildTarget.StandaloneWindows64);

            if (manifest == null)
            {
                throw new InvalidOperationException("M0 Smoke Build Failed: BuildPipeline.BuildAssetBundles returned null.");
            }

            string builtBundlePath = Path.Combine(bundleOutDir, BundleName);
            if (!File.Exists(builtBundlePath))
            {
                throw new FileNotFoundException("Built AssetBundle missing", builtBundlePath);
            }

            string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;
            string repoRoot = Directory.GetParent(projectRoot)!.FullName;
            string streamingDestDir = Path.Combine(repoRoot, "unity-app", "Assets", "StreamingAssets", "M0");
            Directory.CreateDirectory(streamingDestDir);

            string destBundlePath = Path.Combine(streamingDestDir, BundleName);
            File.Copy(builtBundlePath, destBundlePath, overwrite: true);

            Debug.Log($"[M0LilToonSmokeBuilder] Built and copied bundle ({new FileInfo(destBundlePath).Length} bytes) to: {destBundlePath}");
        }
    }
}
