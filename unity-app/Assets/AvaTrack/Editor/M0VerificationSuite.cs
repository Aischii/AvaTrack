using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AvaTrack.Avatars;
using AvaTrack.Outputs;
using Klak.Spout;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using Newtonsoft.Json;
using UniVRM10;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace AvaTrack.Editor
{
    public static class M0VerificationSuite
    {
        private const string SceneFolder = "Assets/AvaTrack/Scenes";
        private const string ScenePath = SceneFolder + "/M0_SmokeTest.unity";
        private const string CaptureRtPath = SceneFolder + "/M0_CaptureRT.renderTexture";
        private const string BundleRelativePath = "M0/m0_liltoon_test.bundle";
        [MenuItem("AvaTrack/Milestone 0/Run M0 Verification Suite")]
        public static void RunAll()
        {
            ConfigureProjectSettings();
            BuildAndSaveSmokeScene();

            var report = new Dictionary<string, object>
            {
                ["timestampUtc"] = DateTime.UtcNow.ToString("o"),
                ["unityVersion"] = Application.unityVersion,
                ["graphicsDeviceType"] = SystemInfo.graphicsDeviceType.ToString(),
                ["graphicsDeviceName"] = SystemInfo.graphicsDeviceName,
                ["isBatchMode"] = Application.isBatchMode
            };

            // 1. BiRP verification
            bool isBiRP = GraphicsSettings.defaultRenderPipeline == null;
            report["isBuiltInRenderPipeline"] = isBiRP;
            if (!isBiRP)
            {
                throw new InvalidOperationException("Expected Built-in Render Pipeline (defaultRenderPipeline == null).");
            }

            // 2. Direct3D 11 verification
            GraphicsDeviceType[] winApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
            bool playerDx11Only = winApis.Length == 1 && winApis[0] == GraphicsDeviceType.Direct3D11;
            bool runtimeDx11 = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11;
            report["playerGraphicsApis"] = winApis.Select(a => a.ToString()).ToArray();
            report["playerDx11Only"] = playerDx11Only;
            report["runtimeDx11"] = runtimeDx11;
            if (!playerDx11Only || !runtimeDx11)
            {
                throw new InvalidOperationException(
                    $"DX11 check failed. playerDx11Only={playerDx11Only}, runtimeDx11={runtimeDx11} ({SystemInfo.graphicsDeviceType})");
            }

            // 3. UniVRM availability
            Type vrm10Type = typeof(Vrm10);
            report["uniVrmType"] = vrm10Type.AssemblyQualifiedName;

            // 4. KlakSpout verification on saved scene
            SpoutSender sender = UnityEngine.Object.FindAnyObjectByType<SpoutSender>();
            if (sender == null || sender.sourceTexture == null || !sender.keepAlpha)
            {
                throw new InvalidOperationException("KlakSpout SpoutSender verification failed on M0_SmokeTest scene.");
            }
            report["klakSpout"] = new Dictionary<string, object>
            {
                ["spoutName"] = sender.spoutName,
                ["keepAlpha"] = sender.keepAlpha,
                ["captureMethod"] = sender.captureMethod.ToString(),
                ["textureWidth"] = sender.sourceTexture.width,
                ["textureHeight"] = sender.sourceTexture.height
            };

            // 5. MediaPipe runtime & native DLL verification
            Type mpFaceType = typeof(FaceLandmarker);
            string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;
            string packageCache = Path.Combine(projectRoot, "Library", "PackageCache");
            string[] mpDlls = Directory.Exists(packageCache)
                ? Directory.GetFiles(packageCache, "*mediapipe*.dll", SearchOption.AllDirectories)
                : Array.Empty<string>();
            if (mpDlls.Length == 0)
            {
                throw new FileNotFoundException("Could not locate native mediapipe*.dll in Library/PackageCache.");
            }
            report["mediaPipe"] = new Dictionary<string, object>
            {
                ["managedType"] = mpFaceType.AssemblyQualifiedName,
                ["nativeDllCount"] = mpDlls.Length,
                ["nativeDllPaths"] = mpDlls
            };

            // 6. Smoke Test B: Load Unity 2022.3 lilToon AssetBundle and render one transparent frame
            report["lilToonSmokeTest"] = VerifyLilToonBundleAndRender();

            string scratchDir = VerificationReportPaths.ReportDirectory;
            Directory.CreateDirectory(scratchDir);
            string reportPath = Path.Combine(scratchDir, "m0-verification-report.json");
            File.WriteAllText(reportPath, JsonConvert.SerializeObject(report, Formatting.Indented));
            Debug.Log($"[M0VerificationSuite] ALL M0 CHECKS PASSED. Report written to {reportPath}");
        }

        private static void ConfigureProjectSettings()
        {
            PlayerSettings.productName = "AvaTrack";
            PlayerSettings.companyName = "AvaTrack";
            PlayerSettings.runInBackground = true;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
            PlayerSettings.SetApiCompatibilityLevel(NamedBuildTarget.Standalone, ApiCompatibilityLevel.NET_Standard);
            AssetDatabase.SaveAssets();
        }

        private static void BuildAndSaveSmokeScene()
        {
            if (!AssetDatabase.IsValidFolder("Assets/AvaTrack/Scenes"))
            {
                AssetDatabase.CreateFolder("Assets/AvaTrack", "Scenes");
            }

            // Unity assigns fresh fileIDs on every scene save, so rebuilding an already-correct
            // scene would dirty source control on every verification run. Reuse it when valid.
            if (TryOpenExistingSmokeScene())
            {
                return;
            }

            RenderTexture rt = AssetDatabase.LoadAssetAtPath<RenderTexture>(CaptureRtPath);
            if (rt == null)
            {
                rt = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32)
                {
                    name = "M0_CaptureRT",
                    antiAliasing = 4
                };
                rt.Create();
                AssetDatabase.CreateAsset(rt, CaptureRtPath);
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Key Light
            var keyLightGo = new GameObject("StudioKeyLight");
            var keyLight = keyLightGo.AddComponent<Light>();
            keyLight.type = LightType.Directional;
            keyLight.intensity = 1.15f;
            keyLight.color = new Color(1.0f, 0.98f, 0.95f);
            keyLightGo.transform.rotation = Quaternion.Euler(35f, -35f, 0f);

            // Rim Light
            var rimLightGo = new GameObject("StudioRimLight");
            var rimLight = rimLightGo.AddComponent<Light>();
            rimLight.type = LightType.Directional;
            rimLight.intensity = 0.65f;
            rimLight.color = new Color(0.75f, 0.88f, 1.0f);
            rimLightGo.transform.rotation = Quaternion.Euler(20f, 145f, 0f);

            // Studio Preview Camera (UI / Viewport)
            var studioCamGo = new GameObject("StudioViewportCamera");
            studioCamGo.tag = "MainCamera";
            var studioCam = studioCamGo.AddComponent<Camera>();
            studioCam.clearFlags = CameraClearFlags.SolidColor;
            studioCam.backgroundColor = new Color(0.07f, 0.08f, 0.11f, 1.0f);
            studioCam.fieldOfView = 24f;
            studioCam.depth = 0f;
            studioCamGo.transform.position = new Vector3(0f, 1.15f, 3.0f);
            studioCamGo.transform.LookAt(new Vector3(0f, 1.05f, 0f));

            // Capture Camera (Alpha=0 for Spout2 & PNG export)
            var captureCamGo = new GameObject("CaptureCamera");
            var captureCam = captureCamGo.AddComponent<Camera>();
            captureCam.clearFlags = CameraClearFlags.SolidColor;
            captureCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            captureCam.fieldOfView = 24f;
            captureCam.depth = -1f;
            captureCam.targetTexture = rt;
            captureCamGo.transform.position = studioCamGo.transform.position;
            captureCamGo.transform.rotation = studioCamGo.transform.rotation;

            var spoutSender = captureCamGo.AddComponent<SpoutSender>();
            SpoutResources spoutRes = FindSpoutResources();
            if (spoutRes != null)
            {
                spoutSender.SetResources(spoutRes);
            }
            spoutSender.spoutName = "AvaTrack";
            spoutSender.keepAlpha = true;
            spoutSender.captureMethod = CaptureMethod.Texture;
            spoutSender.sourceTexture = rt;

            var spoutSink = captureCamGo.AddComponent<SpoutOutputSink>();
            spoutSink.ConfigureSender(spoutSender, "AvaTrack", true);

            // Runtime Smoke Runner
            var runnerGo = new GameObject("M0RuntimeSmokeRunner");
            var runner = runnerGo.AddComponent<M0RuntimeSmokeRunner>();
            var so = new SerializedObject(runner);
            so.FindProperty("_captureCamera").objectReferenceValue = captureCam;
            so.FindProperty("_captureTexture").objectReferenceValue = rt;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// Opens <c>M0_SmokeTest.unity</c> when it already contains the full capture rig, so repeat
        /// verification runs do not rewrite the scene (and dirty git) for nothing.
        /// </summary>
        private static bool TryOpenExistingSmokeScene()
        {
            if (!File.Exists(ScenePath))
            {
                return false;
            }

            Scene existing = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

            bool hasCaptureCamera = false;
            bool hasRunner = false;

            foreach (GameObject root in existing.GetRootGameObjects())
            {
                if (root.GetComponent<M0RuntimeSmokeRunner>() != null)
                {
                    hasRunner = true;
                }

                Camera camera = root.GetComponent<Camera>();
                if (camera != null
                    && camera.targetTexture != null
                    && camera.GetComponent<SpoutOutputSink>() != null)
                {
                    hasCaptureCamera = true;
                }
            }

            if (!hasCaptureCamera || !hasRunner)
            {
                return false;
            }

            Debug.Log($"[M0VerificationSuite] Reusing existing smoke scene at {ScenePath}.");
            return true;
        }

        private static SpoutResources FindSpoutResources()
        {
            var direct = AssetDatabase.LoadAssetAtPath<SpoutResources>("Packages/jp.keijiro.klak.spout/Editor/SpoutResources.asset");
            if (direct != null)
            {
                return direct;
            }

            string[] guids = AssetDatabase.FindAssets("t:SpoutResources");
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var res = AssetDatabase.LoadAssetAtPath<SpoutResources>(path);
                if (res != null)
                {
                    return res;
                }
            }
            return null;
        }

        private static Dictionary<string, object> VerifyLilToonBundleAndRender()
        {
            string bundlePath = Path.Combine(Application.streamingAssetsPath, BundleRelativePath);
            if (!File.Exists(bundlePath))
            {
                throw new FileNotFoundException("Smoke Test B bundle missing", bundlePath);
            }

            AssetBundle bundle = AssetBundle.LoadFromFile(bundlePath);
            if (bundle == null)
            {
                throw new InvalidOperationException($"AssetBundle.LoadFromFile returned null: {bundlePath}");
            }

            GameObject instance = null;
            try
            {
                GameObject prefab = bundle.LoadAsset<GameObject>("M0LilToonAvatarStub");
                if (prefab == null)
                {
                    throw new InvalidOperationException("M0LilToonAvatarStub not found inside bundle.");
                }

                instance = UnityEngine.Object.Instantiate(prefab);
                Renderer[] renderers = instance.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0)
                {
                    throw new InvalidOperationException("M0LilToonAvatarStub has no Renderers.");
                }

                var shaderReports = new List<Dictionary<string, object>>();
                foreach (Renderer r in renderers)
                {
                    foreach (Material m in r.sharedMaterials)
                    {
                        if (m == null || m.shader == null)
                        {
                            throw new InvalidOperationException($"Null material/shader on renderer {r.name}");
                        }

                        string shaderName = m.shader.name;
                        bool supported = m.shader.isSupported;
                        shaderReports.Add(new Dictionary<string, object>
                        {
                            ["renderer"] = r.name,
                            ["material"] = m.name,
                            ["shader"] = shaderName,
                            ["isSupported"] = supported
                        });

                        if (!shaderName.Contains("lilToon", StringComparison.OrdinalIgnoreCase) ||
                            shaderName == "Hidden/InternalErrorShader" ||
                            !supported)
                        {
                            throw new InvalidOperationException(
                                $"lilToon shader compatibility failure on {r.name}: shader={shaderName}, isSupported={supported}");
                        }
                    }
                }

                Camera captureCam = GameObject.Find("CaptureCamera")?.GetComponent<Camera>();
                if (captureCam == null || captureCam.targetTexture == null)
                {
                    throw new InvalidOperationException("CaptureCamera or its RenderTexture missing.");
                }

                RenderTexture rt = captureCam.targetTexture;
                captureCam.Render();

                RenderTexture prevActive = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                tex.Apply();
                RenderTexture.active = prevActive;

                Color corner = tex.GetPixel(2, 2);
                Color center = tex.GetPixel(rt.width / 2, rt.height / 2);

                int opaquePixels = 0;
                int magentaPixels = 0;
                Color32[] pixels = tex.GetPixels32();
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    Color32 c = pixels[i];
                    if (c.a > 128)
                    {
                        opaquePixels++;
                        // Detect Unity magenta error shader (R high, G near 0, B high)
                        if (c.r > 220 && c.g < 30 && c.b > 220)
                        {
                            magentaPixels++;
                        }
                    }
                }

                string scratchDir = VerificationReportPaths.ReportDirectory;
                Directory.CreateDirectory(scratchDir);
                string pngPath = Path.Combine(scratchDir, "m0_liltoon_render.png");
                File.WriteAllBytes(pngPath, tex.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(tex);

                if (corner.a > 0.02f)
                {
                    throw new InvalidOperationException($"Expected transparent corner pixel, got alpha={corner.a}");
                }
                if (opaquePixels < 1000)
                {
                    throw new InvalidOperationException($"Rendered avatar had too few opaque pixels: {opaquePixels}");
                }
                if (magentaPixels > 50)
                {
                    throw new InvalidOperationException($"Detected {magentaPixels} magenta error-shader pixels!");
                }

                return new Dictionary<string, object>
                {
                    ["bundlePath"] = bundlePath,
                    ["rendererCount"] = renderers.Length,
                    ["shaders"] = shaderReports,
                    ["cornerAlpha"] = corner.a,
                    ["centerRgba"] = $"{center.r:F2},{center.g:F2},{center.b:F2},{center.a:F2}",
                    ["sampledOpaquePixels"] = opaquePixels,
                    ["sampledMagentaPixels"] = magentaPixels,
                    ["previewPngPath"] = pngPath
                };
            }
            finally
            {
                if (instance != null)
                {
                    UnityEngine.Object.DestroyImmediate(instance);
                }
                bundle.Unload(true);
            }
        }
    }
}
