using System.Linq;
using AvaTrack.Avatars;
using AvaTrack.Outputs;
using AvaTrack.Tracking.MediaPipe;
using AvaTrack.UI.Studio;
using Klak.Spout;
using UnityEditor;
using UnityEditor.SceneManagement;
using AvaTrack.Editor.StartMenu;
using AvaTrack.UI.StartMenu;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Generates <c>Studio.unity</c>, the app's main scene: viewport camera, alpha capture rig + Spout sink,
    /// studio session (avatar host + webcam source) and the UI Toolkit document. Re-running rebuilds it.
    /// </summary>
    public static class M3StudioSceneBuilder
    {
        public const string ScenePath = "Assets/AvaTrack/Scenes/Studio.unity";
        public const string PanelSettingsPath = "Assets/AvaTrack/UI/StudioPanelSettings.asset";
        public const string ThemePath = "Assets/AvaTrack/UI/StudioRuntimeTheme.tss";
        public const string LayoutPath = "Assets/AvaTrack/UI/Layouts/MainStudio.uxml";

        [MenuItem("AvaTrack/Milestone 3/Build Studio Scene")]
        public static void BuildFromMenu()
        {
            Build();
            EditorSceneManager.OpenScene(ScenePath);
        }

        /// <summary>Builds the Windows x64 player to Builds/AvaTrack/AvaTrack.exe (batch: -executeMethod).</summary>
        [MenuItem("AvaTrack/Milestone 3/Build Windows Player")]
        public static void BuildPlayer()
        {
            Build();
            EnsureRuntimeShadersIncluded();
            string output = System.IO.Path.GetFullPath("Builds/AvaTrack/AvaTrack.exe");
            string bundleVersion = System.Environment.GetEnvironmentVariable("AVATRACK_VERSION");
            PlayerSettings.productName = "AvaTrack";
            PlayerSettings.companyName = "AvaTrack";
            PlayerSettings.bundleVersion = string.IsNullOrWhiteSpace(bundleVersion) ? "0.1.0-alpha" : bundleVersion.Trim();
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1600;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.resizableWindow = true;
            // DwmExtendFrameIntoClientArea per-pixel alpha requires DX11 BitBlt swapchain (not Flip Model).
            PlayerSettings.useFlipModelSwapchain = false;
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            });
            if (report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded) BundleOpenSeeFace(output);
            Debug.Log($"[M3StudioSceneBuilder] Player build {report.summary.result}: {output}");
            if (Application.isBatchMode)
            {
                EditorApplication.Exit(report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
            }
        }

        /// <summary>
        /// Copies OpenSeeFace (facetracker.exe, its runtime, models and licences) from unity-app/ThirdParty into the
        /// build's StreamingAssets, so the Light tracker works offline. ThirdParty is not in git; see docs/09.
        /// </summary>
        public static void BundleOpenSeeFace(string exePath)
        {
            string src = System.IO.Path.GetFullPath("ThirdParty/OpenSeeFace");
            if (!System.IO.File.Exists(System.IO.Path.Combine(src, "Binary", "facetracker.exe")))
            {
                Debug.LogWarning("[M3StudioSceneBuilder] ThirdParty/OpenSeeFace missing: the Light tracker will not be in this build.");
                return;
            }
            string data = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(exePath), System.IO.Path.GetFileNameWithoutExtension(exePath) + "_Data");
            string dst = System.IO.Path.Combine(data, "StreamingAssets", "OpenSeeFace");
            foreach (string part in new[] { "Binary", "models", "Licenses" }) CopyDir(System.IO.Path.Combine(src, part), System.IO.Path.Combine(dst, part));
            System.IO.File.Copy(System.IO.Path.Combine(src, "LICENSE"), System.IO.Path.Combine(dst, "LICENSE"), true);
            Debug.Log("[M3StudioSceneBuilder] OpenSeeFace bundled: " + dst);
        }

        private static void CopyDir(string from, string to)
        {
            if (!System.IO.Directory.Exists(from)) return;
            System.IO.Directory.CreateDirectory(to);
            foreach (string f in System.IO.Directory.GetFiles(from)) System.IO.File.Copy(f, System.IO.Path.Combine(to, System.IO.Path.GetFileName(f)), true);
            foreach (string d in System.IO.Directory.GetDirectories(from)) CopyDir(d, System.IO.Path.Combine(to, System.IO.Path.GetFileName(d)));
        }

        /// <summary>
        /// Shaders that UniVRM/UniGLTF look up by name while importing a .vrm at runtime. Nothing in the scene
        /// references them, so without this a player build strips them and every VRM load fails.
        /// (.avatrack bundles carry their own shaders.)
        /// </summary>
        public static readonly string[] RuntimeShaders =
        {
            "Standard",
            "VRM/MToon",
            "VRM10/MToon10",
            "UniGLTF/UniUnlit",
            "Unlit/Color",
            "Unlit/Texture",
            "Unlit/Transparent",
            "Unlit/Transparent Cutout",
            "Hidden/UniGLTF/StandardMapImporter",
        };

        public static string[] EnsureRuntimeShadersIncluded()
        {
            var graphics = new SerializedObject(AssetDatabase.LoadAssetAtPath<Object>("ProjectSettings/GraphicsSettings.asset"));
            SerializedProperty list = graphics.FindProperty("m_AlwaysIncludedShaders");
            var missing = new System.Collections.Generic.List<string>();

            foreach (string name in RuntimeShaders)
            {
                Shader shader = Shader.Find(name);
                if (shader == null)
                {
                    missing.Add(name);
                    continue;
                }

                bool present = false;
                for (int i = 0; i < list.arraySize; i++)
                {
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                    {
                        present = true;
                        break;
                    }
                }

                if (!present)
                {
                    list.InsertArrayElementAtIndex(list.arraySize);
                    list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
                }
            }

            graphics.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
            if (missing.Count > 0)
            {
                Debug.LogWarning("[M3StudioSceneBuilder] Runtime shaders not found: " + string.Join(", ", missing));
            }
            return missing.ToArray();
        }

        public static Scene Build()
        {
            AssetDatabase.ImportAsset(ThemePath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(LayoutPath, ImportAssetOptions.ForceSynchronousImport);

            PanelSettings panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>(PanelSettingsPath);
            if (panelSettings == null)
            {
                panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
                AssetDatabase.CreateAsset(panelSettings, PanelSettingsPath);
            }

            panelSettings.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(ThemePath);
            panelSettings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panelSettings.referenceResolution = new Vector2Int(1600, 900);
            panelSettings.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panelSettings.match = 0.5f;
            panelSettings.clearColor = false;
            EditorUtility.SetDirty(panelSettings);

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var lightGo = new GameObject("Key Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.0f;
            light.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(35f, 160f, 0f);
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.55f, 0.57f, 0.62f);

            var viewportGo = new GameObject("Viewport Camera") { tag = "MainCamera" };
            var viewport = viewportGo.AddComponent<Camera>();
            viewport.clearFlags = CameraClearFlags.SolidColor;
            viewport.backgroundColor = StudioUIController.DarkViewport;
            viewport.fieldOfView = 28f;
            viewport.nearClipPlane = 0.05f;
            viewport.cullingMask = ~(1 << CaptureRig.UiLayer);
            viewportGo.transform.SetPositionAndRotation(new Vector3(0f, 1.35f, 2.2f), Quaternion.Euler(0f, 180f, 0f));

            viewportGo.AddComponent<AudioListener>(); // uLipSync reads mic audio through the audio filter chain

            // Mic lip sync: muted output, sample vowel profile (referenced here so builds include it).
            var lipGo = new GameObject("Lip Sync");
            lipGo.AddComponent<AudioSource>();
            var micComp = lipGo.AddComponent<uLipSync.uLipSyncMicrophone>();
            micComp.isAutoStart = false;
            var lip = lipGo.AddComponent<uLipSync.uLipSync>();
            lip.outputSoundGain = 0f;
            lip.profile = AssetDatabase.LoadAssetAtPath<uLipSync.Profile>("Packages/com.hecomi.ulipsync/Assets/Profiles/uLipSync-Profile-Sample.asset");
            if (lip.profile == null) Debug.LogWarning("[M3StudioSceneBuilder] uLipSync sample profile not found; lip sync will follow volume only.");
            lipGo.AddComponent<AvaTrack.Tracking.Audio.ULipSyncAudioSource>();

            var captureGo = new GameObject("Capture Camera");
            captureGo.AddComponent<Camera>();
            var rig = captureGo.AddComponent<CaptureRig>();
            rig.FollowCamera = viewport;
            rig.ApplyCameraSettings();

            var sender = captureGo.AddComponent<SpoutSender>();
            SpoutResources resources = AssetDatabase.FindAssets("t:SpoutResources")
                .Select(g => AssetDatabase.LoadAssetAtPath<SpoutResources>(AssetDatabase.GUIDToAssetPath(g)))
                .FirstOrDefault(r => r != null);
            if (resources != null) sender.SetResources(resources);
            sender.spoutName = "AvaTrack";
            sender.keepAlpha = true;
            sender.captureMethod = CaptureMethod.Texture;
            sender.enabled = false;
            var spout = captureGo.AddComponent<SpoutOutputSink>();
            spout.ConfigureSender(sender, "AvaTrack", true);

            var studioGo = new GameObject("Studio");
            var host = studioGo.AddComponent<AvaTrackAvatarHost>();
            var webcam = studioGo.AddComponent<MediaPipeTrackingSource>();
            var session = studioGo.AddComponent<StudioSession>();
            session.Configure(viewport, rig, spout, host, webcam);

            var uiGo = new GameObject("Studio UI");
            var document = uiGo.AddComponent<UIDocument>();
            document.panelSettings = panelSettings;
            document.visualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(LayoutPath);
            var controller = uiGo.AddComponent<StudioUIController>();
            controller.Session = session;
            var stageGo = new GameObject("Start Menu Stage");
            var stage = stageGo.AddComponent<StartMenuStage>();
            stage.Configure(StartMenuAssets.LoadMannequin(), StartMenuAssets.EnsureController(), StartMenuAssets.EnsureMaterial());
            var menu = uiGo.AddComponent<StartMenuController>();
            menu.Configure(session, controller, stage);

            uiGo.AddComponent<StudioLaunchArgs>().Configure(session, controller);

            EditorSceneManager.SaveScene(scene, ScenePath);

            var scenes = EditorBuildSettings.scenes.Where(s => s.path != ScenePath).ToList();
            scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();

            AssetDatabase.SaveAssets();
            return scene;
        }
    }
}
