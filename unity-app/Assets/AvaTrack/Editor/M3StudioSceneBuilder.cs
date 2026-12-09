using System.Linq;
using AvaTrack.Avatars;
using AvaTrack.Outputs;
using AvaTrack.Tracking.MediaPipe;
using AvaTrack.UI.Studio;
using Klak.Spout;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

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

            EditorSceneManager.SaveScene(scene, ScenePath);

            var scenes = EditorBuildSettings.scenes.Where(s => s.path != ScenePath).ToList();
            scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();

            AssetDatabase.SaveAssets();
            return scene;
        }
    }
}
