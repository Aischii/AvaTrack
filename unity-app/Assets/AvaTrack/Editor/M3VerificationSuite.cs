using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Core.Outputs;
using AvaTrack.Core.Tracking;
using AvaTrack.Outputs;
using AvaTrack.Core.Avatars;
using AvaTrack.Avatars;
using AvaTrack.Editor.StartMenu;
using AvaTrack.UI.StartMenu;
using AvaTrack.UI.Studio;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Milestone 3, slice 1: the studio scene, the UI Toolkit shell (checklist, Simple/Advanced, themes, zen)
    /// and the alpha capture path (live capture target + 1080p/4K transparent PNG), driven through
    /// <see cref="StudioSession"/> against a real VRM.
    /// </summary>
    public static class M3VerificationSuite
    {
        private static readonly string[] RequiredElements =
        {
            "studio-root", "viewport-input", "empty-state", "empty-open-btn", "recent-list",
            "side-panel", "panel-collapse-btn", "panel-expand-btn", "panel-preview", "show-preview-toggle", "panel-away-btn",
            "checklist", "step-avatar", "step-avatar-btn", "step-tracking", "step-tracking-btn",
            "step-calibration", "step-calibration-btn", "step-output", "step-output-btn",
            "tab-setup", "tab-body", "tab-face", "tab-output", "tab-status",
            "page-setup", "page-body", "page-face", "page-output", "page-status", "status-detail", "perf-status",
            "toast-stack",
            "avatar-open-btn", "avatar-tier", "reset-view-btn", "wizard-btn", "face-strength",
            "tracking-source", "tracking-start-btn", "calibrate-btn", "motion-style", "responsiveness", "mirror-toggle",
            "motion-btn", "motion-status", "motion-rate", "motion-folder-btn", "motion-hotkey-list",
            "spout-btn", "png-btn", "output-resolution", "output-background",
            "mode-simple-btn", "mode-advanced-btn", "theme-dark-btn", "theme-light-btn", "autohide-toggle", "shortcut-list",
            "bottom-bar",
            "live-calibrate", "live-away", "live-expressions", "live-photo", "live-record", "live-golive", "live-hide",
            "overlay-btn", "overlay-clickthrough-toggle", "overlay-pill", "overlay-pill-clickthrough", "overlay-pill-exit",
            "start-menu", "menu-folder-btn", "menu-avatar-btn", "menu-last-btn", "menu-last-hint",
            "menu-library", "menu-library-title", "menu-library-list", "menu-back-btn", "back-to-menu-btn",
            "record-still-btn", "record-moving-btn", "debug-log-toggle", "debug-log-status",
            "camera-settings", "camera-device", "camera-resolution",
        };

        private static readonly string[] IconNames =
        {
            "avatar", "tracking", "output", "settings", "calibrate", "away", "expressions", "photo", "golive", "hide", "close", "check",
        };

        private static readonly List<string> Passed = new List<string>();
        private static readonly List<string> Failed = new List<string>();

        [MenuItem("AvaTrack/Milestone 3/Run M3 Verification Suite")]
        public static void RunAll()
        {
            Passed.Clear();
            Failed.Clear();
            var details = new Dictionary<string, object>();

            try
            {
                Run(details);
            }
            catch (Exception ex)
            {
                Failed.Add("Unhandled exception: " + ex);
            }

            Directory.CreateDirectory(VerificationReportPaths.ReportDirectory);
            string reportPath = VerificationReportPaths.Report("m3-verification-report.json");
            File.WriteAllText(reportPath, JsonConvert.SerializeObject(new Dictionary<string, object>
            {
                ["timestampUtc"] = DateTime.UtcNow.ToString("o"),
                ["unityVersion"] = Application.unityVersion,
                ["passed"] = Passed,
                ["failed"] = Failed,
                ["details"] = details,
            }, Formatting.Indented));

            if (Failed.Count > 0)
            {
                foreach (string f in Failed) Debug.LogError("[M3VerificationSuite] FAIL " + f);
                throw new Exception($"[M3VerificationSuite] {Failed.Count} check(s) FAILED. Report: {reportPath}");
            }

            Debug.Log($"[M3VerificationSuite] ALL {Passed.Count} M3 CHECKS PASSED. Report written to {reportPath}");
        }

        private static void Run(Dictionary<string, object> details)
        {
            // ---- Scene ----
            M3StudioSceneBuilder.Build();
            EditorSceneManager.OpenScene(M3StudioSceneBuilder.ScenePath);

            var session = Object.FindAnyObjectByType<StudioSession>();
            var controller = Object.FindAnyObjectByType<StudioUIController>();
            var document = controller != null ? controller.GetComponent<UIDocument>() : null;
            Check(session != null && session.Host != null && session.ViewportCamera != null && session.CaptureRig != null,
                "studio scene wires session, host, viewport and capture rig");
            Check(document != null && document.visualTreeAsset != null && document.panelSettings != null
                  && document.panelSettings.themeStyleSheet != null,
                "UIDocument has layout, panel settings and runtime theme");
            Check(EditorBuildSettings.scenes.Length > 0 && EditorBuildSettings.scenes[0].path == M3StudioSceneBuilder.ScenePath,
                "Studio.unity is the first build scene");
            if (session == null || document == null) return;

            string[] missingShaders = M3StudioSceneBuilder.EnsureRuntimeShadersIncluded();
            Check(missingShaders.Length == 0,
                $"VRM runtime shaders always-included for player builds (missing: {string.Join(", ", missingShaders)})");

            CaptureRig rig = session.CaptureRig;
            Check((rig.Camera.cullingMask & (1 << CaptureRig.UiLayer)) == 0
                  && (rig.Camera.cullingMask & (1 << CaptureRig.GuidesLayer)) == 0,
                "capture camera culls UI and guide layers");
            Check(rig.Camera.backgroundColor.a == 0f && rig.Camera.clearFlags == CameraClearFlags.SolidColor,
                "capture camera clears to transparent");
            RenderTexture target = rig.Target;
            Check(target.format == RenderTextureFormat.ARGB32 && target.sRGB && target.width == 1920 && target.height == 1080,
                $"live capture target ARGB32 sRGB 1920x1080 ({target.format} {target.width}x{target.height})");
            session.OutputResolution = OutputResolution.Qhd1440;
            Check(rig.Target.width == 2560 && rig.Target.height == 1440, "output resolution switch resizes the live target");
            session.OutputResolution = OutputResolution.Fhd1080;

            // ---- UI shell ----
            PlayerPrefs.DeleteKey("AvaTrack.Theme");
            PlayerPrefs.DeleteKey("AvaTrack.Mode");
            VisualElement tree = document.visualTreeAsset.Instantiate();
            string[] missing = RequiredElements.Where(n => tree.Q(n) == null).ToArray();
            Check(missing.Length == 0, $"layout has all {RequiredElements.Length} named elements (missing: {string.Join(", ", missing)})");

            controller.Bind(tree);
            VisualElement root = controller.Root;
            Check(root.ClassListContains("theme-dark") && root.ClassListContains("mode-simple"), "defaults to Dark + Simple");
            Check(tree.Query(className: "advanced-only").ToList().Count >= 2, "advanced-only sections tagged");
            Check(tree.Q("top-bar") == null && tree.Q("setup-sidebar") == null && tree.Q("inspector-drawer") == null,
                "no top bar or docked side panels (viewport is full-window)");

            string tokens = File.ReadAllText("Assets/AvaTrack/UI/Styles/AvaTrackTokens.uss");
            string darkUss = File.ReadAllText("Assets/AvaTrack/UI/Styles/AvaTrackDark.uss");
            string lightUss = File.ReadAllText("Assets/AvaTrack/UI/Styles/AvaTrackLight.uss");
            Check(!tokens.Contains(":not(") && !darkUss.Contains(":not(") && !lightUss.Contains(":not("),
                "USS files contain zero :not() selectors (Unity USS requirement)");
            Check(tokens.Contains(".mode-simple .advanced-only") && tokens.Contains(".studio-root.is-idle .chrome"),
                "USS hides advanced-only in Simple and fades chrome when idle");

            // Icons: SVGs must import as vector images so they stay crisp and take the theme tint.
            string[] badIcons = IconNames.Where(n =>
                AssetDatabase.LoadAssetAtPath<VectorImage>($"Assets/AvaTrack/UI/Icons/{n}.svg") == null).ToArray();
            Check(badIcons.Length == 0, $"{IconNames.Length} SVG icons import as VectorImage (failed: {string.Join(", ", badIcons)})");
            Check(tree.Query<Button>(className: "icon-btn").ToList().All(bn => !string.IsNullOrEmpty(bn.tooltip)),
                "every icon button has a tooltip");

            // Side panel: one tab page at a time, old card names map to tabs, collapse / expand.
            controller.SelectTab("face");
            Check(controller.SelectedTab == "face" && root.Q("tab-face").ClassListContains("is-selected")
                  && root.Q("page-face").style.display != DisplayStyle.None && root.Q("page-setup").style.display == DisplayStyle.None,
                "a tab shows only its own page");
            controller.SetPanelCollapsed(true);
            Check(controller.IsPanelCollapsed, "the side panel collapses");
            controller.OpenCard("tracking");
            Check(!controller.IsPanelCollapsed && controller.SelectedTab == "setup", "opening the old Tracking card shows the panel on Setup");
            Check(root.Query<Label>(className: "option-help").ToList().Count >= 12, "options carry a one-line explanation");

            controller.SetAdvanced(true);
            Check(controller.IsAdvanced && root.Q("mode-advanced-btn").ClassListContains("is-selected"), "Advanced mode from Settings");
            controller.SetAdvanced(false);
            controller.SetLightTheme(true);
            Check(controller.IsLightTheme && root.Q("theme-light-btn").ClassListContains("is-selected")
                  && session.ViewportCamera.backgroundColor == StudioUIController.LightViewport,
                "Light theme swaps root class, segment and viewport backdrop");
            controller.SetLightTheme(false);

            controller.SetZen(true);
            Check(controller.IsZen, "F9 zen mode hides chrome");
            controller.SetZen(false);

            // Toasts.
            controller.ShowToast("Loading…", false);
            controller.ShowToast("problem", true);
            Check(controller.ToastCount == 1 && root.Q("toast-stack").Children().Last().ClassListContains("is-error")
                  && root.Q("toast-stack").Children().Last().Q<Button>() != null,
                "a new toast replaces the pending info toast; errors carry a dismiss button");
            for (int i = 0; i < 5; i++) controller.ShowToast("t" + i, false);
            Check(controller.ToastCount == 2 && root.Q("toast-stack").Children().Last().Q<Label>().text == "t4",
                "info toasts replace each other; the error stays");
            for (int i = 0; i < 5; i++) controller.ShowToast("e" + i, true);
            Check(controller.ToastCount == StudioUIController.MaxToasts, "toast stack capped");
            root.Q("toast-stack").Clear();

            Check(controller.CompletedSteps == 0 && ((TextElement)root.Q("step-calibration-detail")).text == "Required",
                "no steps done on first launch; calibration shows Required");
            Check(root.Q("empty-state").style.display != DisplayStyle.None, "empty state before an avatar is loaded");
            Check(root.Q<DropdownField>("tracking-source").choices.Count == 3
                  && root.Q<DropdownField>("output-resolution").choices.Count == 4
                  && root.Q("shortcut-list").childCount >= 6,
                "dropdowns and shortcut list populated");

            // ---- Start menu ----
            string vrm = Path.Combine(Application.streamingAssetsPath, "M2", "uLipSync-VRM1.vrm");
            string savedRecent = PlayerPrefs.GetString("AvaTrack.RecentAvatars", string.Empty);
            string savedLibrary = PlayerPrefs.GetString("AvaTrack.LibraryFolder", string.Empty);
            StartMenuController menu = null;
            try
            {
                menu = RunStartMenu(details, session, controller, rig, tree, vrm);
            }
            finally
            {
                PlayerPrefs.SetString("AvaTrack.LibraryFolder", savedLibrary);
            }

            // ---- Avatar through the session ----
            bool loaded = AwaitSync(session.LoadAvatarAsync(vrm), "Studio avatar load");
            Check(loaded && session.HasAvatar, $"session loads VRM ({session.StatusMessage})");
            if (!session.HasAvatar) return;
            Check(menu != null && !menu.IsOpen && !controller.IsMenuOpen && !menu.Stage.gameObject.activeSelf,
                "loading an avatar from the menu hands over to the studio");
            Check(session.ResolveLastAvatar(out string noneMissing) == vrm && noneMissing == null,
                "Use last avatar resolves the avatar just loaded");
            PlayerPrefs.SetString("AvaTrack.RecentAvatars", "C:/gone/missing-avatar.vrm\n" + vrm);
            Check(session.ResolveLastAvatar(out string missingName) == vrm && missingName == "missing-avatar.vrm",
                "a moved/deleted last avatar falls back to the next Recent one and names the missing file");
            PlayerPrefs.SetString("AvaTrack.RecentAvatars", vrm);

            Vector3 studioCamPos = session.ViewportCamera.transform.position;
            menu.Show(true);
            Check(menu.IsOpen && menu.CanReturn && !session.Host.Current.RootObject.activeSelf,
                "Back to menu: menu over the studio with Back to studio, avatar hidden");
            menu.Hide();
            Check(!menu.IsOpen && session.Host.Current.RootObject.activeSelf
                  && (session.ViewportCamera.transform.position - studioCamPos).magnitude < 0.01f,
                "Back to studio restores the avatar and the studio view");
            if (!string.IsNullOrEmpty(savedRecent)) PlayerPrefs.SetString("AvaTrack.RecentAvatars", savedRecent + "\n" + vrm);

            controller.Refresh();
            Check(!string.IsNullOrEmpty(session.FaceTierLabel) && root.Q("empty-state").style.display == DisplayStyle.None
                  && ((TextElement)root.Q("avatar-open-btn")).text == "Change avatar"
                  && root.Q("step-avatar").ClassListContains("is-done")
                  && controller.CompletedSteps == 1,
                $"checklist step 1 done, tier badge '{session.FaceTierLabel}'");
            float mouthBefore = session.Host.RangeSettings.mouthOpen.max;
            controller.SetLimit("mouthOpen", 0.5f);
            Check(Mathf.Approximately(session.Host.RangeSettings.mouthOpen.max, 0.5f) && root.Q<Slider>("limit-mouthOpen") != null,
                "Face tab limit sliders set this avatar's face range");
            controller.SetLimit("mouthOpen", mouthBefore);
            // Hotkeys: listen → assign → press toggles the expression.
            var hk = new ExpressionHotkeys();
            var prof = new AvaTrack.Core.Profiles.AvatarProfileData();
            string toggled = null; bool toggledOn = false;
            hk.Listen("Joy");
            hk.Handle(new[] { "Ctrl+Numpad1" }, prof, (id, on) => { toggled = id; toggledOn = on; });
            bool bound = ExpressionHotkeys.BindingFor(prof, "Joy") == "Ctrl+Numpad1" && hk.Listening == null && toggled == null;
            hk.Handle(new[] { "Ctrl+Numpad1" }, prof, (id, on) => { toggled = id; toggledOn = on; });
            bool first = toggled == "Joy" && toggledOn;
            hk.Handle(new[] { "Ctrl+Numpad1" }, prof, (id, on) => { toggled = id; toggledOn = on; });
            hk.Listen("Angry");
            hk.Handle(new[] { "Escape" }, prof, (id, on) => { });
            Check(bound && first && !toggledOn && hk.Listening == null && ExpressionHotkeys.BindingFor(prof, "Angry") == null
                  && ExpressionHotkeys.Combo(true, false, true, 0x70) == "Ctrl+Shift+F1",
                "expression hotkeys: assign by pressing, the key toggles on/off, Esc cancels");
            var hk2 = new ExpressionHotkeys();
            string ran = null;
            hk2.GlobalAction += id => { if (id != null) ran = id; };
            var prof2 = new AvaTrack.Core.Profiles.AvatarProfileData();
            hk2.Handle(new[] { "Ctrl+Numpad2" }, prof2, (id, on) => { });
            hk2.Listen("Joy");
            hk2.Handle(new[] { "Ctrl+Numpad2" }, prof2, (id, on) => { });
            bool joyOn = false;
            hk2.Handle(new[] { "Ctrl+Numpad2" }, prof2, (id, on) => joyOn = on);
            hk2.Handle(new[] { "Ctrl+Shift+R" }, prof2, (id, on) => { });
            string afterRecenter = ran;
            bool cleared = false;
            hk2.Handle(new[] { "Ctrl+Shift+E" }, prof2, (id, on) => { if (id == "Joy" && !on) cleared = true; });
            hk2.Listen(ExpressionHotkeys.Recenter);
            hk2.Handle(new[] { "F9" }, prof2, (id, on) => { });
            Check(joyOn && afterRecenter == ExpressionHotkeys.Recenter && cleared && hk2.Global[ExpressionHotkeys.Recenter] == "F9",
                "reset hotkeys: Ctrl+Shift+R re-centers, Ctrl+Shift+E clears toggled expressions, keys can be rebound");
            controller.Refresh();
            Check(AvaTrack.Outputs.VirtualCameraOutput.Supported && root.Q("vcam-btn") != null && !string.IsNullOrEmpty(root.Q<Label>("vcam-status").text),
                $"virtual camera: DLL loads, Windows 11 API found, Output card shows \"{root.Q<Label>("vcam-status").text}\" (installed: {AvaTrack.Outputs.VirtualCameraOutput.Installed})");
            Check(root.Q("global-hotkey-list").childCount == 2 && root.Q<Toggle>("vmc-toggle") != null && root.Q("recenter-btn") != null,
                "Body tab has re-center, auto re-zero and the two reset keys; Status tab has VMC receive");
            controller.Refresh();
            Check(root.Q("hotkey-list").childCount > 0 && root.Q<Toggle>("mic-toggle") != null && root.Q("capture-btn") != null,
                $"Face tab lists the avatar's expressions for hotkeys ({root.Q("hotkey-list").childCount}), mic and capture controls");

            session.SetFaceMode(1);
            bool standard = session.FaceTierLabel == "Standard expressions";
            session.SetFaceMode(0);
            Check(standard && session.FaceModeIndex == 0 && !string.IsNullOrEmpty(session.SupportedFaceModes),
                $"face mode override: Standard forced, back to Auto (supports {session.SupportedFaceModes})");

            session.EnsureLook();
            StudioLook look = session.Look;
            StudioLook.Preset presetBefore = look.CurrentPreset;
            float outlineBefore = look.OutlineScale;
            look.CurrentPreset = StudioLook.Preset.Dramatic;
            bool lights = look.KeyLight != null && look.FillLight != null && look.RimLight != null
                          && look.RimLight.intensity > look.FillLight.intensity * 5f;
            look.OutlineScale = 0f;
            Material outlined = null;
            foreach (Renderer r in session.Host.Current.RootObject.GetComponentsInChildren<Renderer>())
                foreach (Material m in r.sharedMaterials)
                    if (m != null && (m.HasProperty("_OutlineWidth") || m.HasProperty("_OutlineWidthFactor"))) outlined = m;
            bool outlineZero = outlined == null || (outlined.HasProperty("_OutlineWidth") ? outlined.GetFloat("_OutlineWidth") : outlined.GetFloat("_OutlineWidthFactor")) == 0f;
            look.OutlineScale = outlineBefore;
            look.CurrentPreset = presetBefore;
            Check(lights && outlineZero && root.Q<DropdownField>("look-preset").choices.Count == 4,
                $"Look: key/fill/rim lights with presets, outline scale reaches the avatar's materials ({look.TrackedMaterialCount} tracked)");
            Check(root.Q<DropdownField>("tracking-source").choices[0].StartsWith("Auto")
                  && StudioUIController.ModeFromSourceIndex(0) == TrackingSourceMode.Hybrid,
                "Auto (Tracking Kit) is the first and default source");

            // Auto-hide: idle only with an avatar, no open card, after the timeout.
            float t0 = Time.realtimeSinceStartup;
            controller.UpdateIdle(t0, true);
            controller.UpdateIdle(t0 + StudioUIController.IdleSeconds + 0.1f, false);
            Check(controller.IsIdle, "chrome fades after idle timeout");
            controller.UpdateIdle(t0 + StudioUIController.IdleSeconds + 0.2f, true);
            Check(!controller.IsIdle, "activity brings chrome back");
            controller.SetAutoHide(false);
            controller.UpdateIdle(t0 + 200f, false);
            Check(!controller.IsIdle, "auto-hide can be turned off");
            controller.SetAutoHide(true);
            Check(session.RecentAvatars.Contains(vrm), "loaded avatar remembered in Recent");

            session.FrameAvatar();
            Vector3 toAvatar = session.Host.Current.RootObject.transform.position - session.ViewportCamera.transform.position;
            Check(Vector3.Dot(toAvatar.normalized, session.ViewportCamera.transform.forward) > 0.5f, "camera framed on avatar");

            // Viewport camera: pan / zoom / orbit, and the view is saved per avatar.
            StudioCameraController cam = session.CameraController;
            Vector3 framedPos = cam.Camera.transform.position;
            float framedDistance = cam.Distance;
            Check(!cam.IsCustom, "auto-framed view is not custom");
            cam.Zoom(3f);
            Check(cam.Distance < framedDistance && cam.IsCustom, "scroll zoom moves closer and marks the view custom");
            Vector3 pivotBefore = cam.Pivot;
            cam.Pan(100f, 0f, 1000f);
            Check((cam.Pivot - pivotBefore).magnitude > 0.001f
                  && Vector3.Dot(cam.Pivot - pivotBefore, cam.Camera.transform.right) < 0f,
                "drag pans the view (scene follows the cursor)");
            float yawBefore = cam.Yaw;
            cam.Orbit(120f, 0f);
            Check(Mathf.Abs(Mathf.DeltaAngle(yawBefore, cam.Yaw) - 30f) < 0.01f, "right-drag orbits 0.25 deg per pixel");
            cam.Orbit(0f, -10000f);
            Check(cam.Pitch <= StudioCameraController.MaxPitch + 0.001f, "orbit pitch clamped");
            Check((rig.Camera.transform.position - cam.Camera.transform.position).sqrMagnitude < 1e-6f,
                "capture camera follows the moved view");

            session.SaveView();
            Vector3 customPos = cam.Camera.transform.position;
            string avatarKey = session.Host.Current.AvatarKey;
            Check(AvaTrack.Core.Profiles.AvatarProfileStore.Load(avatarKey).camera.isCustom, "custom view written to the avatar profile");

            bool reloaded = AwaitSync(session.LoadAvatarAsync(vrm), "Studio avatar reload");
            Check(reloaded && (session.CameraController.Camera.transform.position - customPos).magnitude < 0.01f
                  && session.CameraController.IsCustom,
                "saved view restored when the avatar is loaded again");

            // ---- Motion capture ----
            string mocapDir = Path.Combine(VerificationReportPaths.ReportDirectory, "m3-mocap");
            if (Directory.Exists(mocapDir)) Directory.Delete(mocapDir, true);
            bool refused = !session.StartMotionRecording() && !session.IsRecordingMotion;
            controller.Refresh();
            Check(refused && !root.Q("motion-btn").enabledSelf && root.Q<Label>("motion-status").text == "Start tracking first."
                  && root.Q("motion-hotkey-list").childCount == 1,
                "motion capture asks for tracking first and shows its hotkey");
            var late = typeof(AvaTrackAvatarHost).GetMethod("LateUpdate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            session.Host.StartRecording();
            for (int i = 0; i < 12; i++)
            {
                late.Invoke(session.Host, null);
                Thread.Sleep(20);
            }
            controller.Refresh();
            bool shown = root.Q("live-record").ClassListContains("is-recording") && root.Q<Button>("motion-btn").text == "Stop and save";
            session.StopMotionRecording(mocapDir);
            for (int i = 0; i < 500 && session.IsSavingMotion; i++)
            {
                session.UpdateMotionRecording();
                Thread.Sleep(10);
            }
            Check(shown && !session.StatusIsError && File.Exists(session.LastMotionPath)
                  && File.Exists(Path.ChangeExtension(session.LastMotionPath, ".bvh")) && Directory.GetFiles(mocapDir).Length == 2,
                $"a recording is shown in the bar and saved as .vrma and .bvh ({session.StatusMessage})");

            session.ResetView();
            Check(!session.CameraController.IsCustom
                  && (session.CameraController.Camera.transform.position - framedPos).magnitude < 0.01f
                  && !AvaTrack.Core.Profiles.AvatarProfileStore.Load(avatarKey).camera.isCustom,
                "Reset view returns to auto-framing and clears the saved view");

            // ---- PNG export ----
            string dir = Path.Combine(VerificationReportPaths.ReportDirectory, "m3");
            Directory.CreateDirectory(dir);

            string hd = session.CapturePng(OutputResolution.Fhd1080, Path.Combine(dir, "studio-1080p.png"));
            PngStats hdStats = Inspect(hd);
            details["png1080"] = hdStats;
            Check(hdStats.Width == 1920 && hdStats.Height == 1080, $"1080p PNG size ({hdStats.Width}x{hdStats.Height})");
            Check(hdStats.CornerAlpha == 0, "1080p PNG corners transparent");
            Check(hdStats.OpaqueFraction > 0.02f && hdStats.OpaqueFraction < 0.9f,
                $"avatar fills part of the frame (opaque {hdStats.OpaqueFraction:P1})");
            Check(hdStats.PartialAlphaPixels > 0, "anti-aliased edges keep partial alpha");

            string uhd = session.CapturePng(OutputResolution.Uhd4K, Path.Combine(dir, "studio-4k.png"));
            PngStats uhdStats = Inspect(uhd);
            details["png4k"] = uhdStats;
            Check(uhdStats.Width == 3840 && uhdStats.Height == 2160 && uhdStats.CornerAlpha == 0, "4K transparent PNG");
            Check(rig.Camera.targetTexture == rig.Target && rig.Target.width == 1920,
                "PNG export leaves the live output target untouched");

            session.OutputBackground = BackgroundMode.ChromaKeyGreen;
            string green = session.CapturePng(OutputResolution.Hd720, Path.Combine(dir, "studio-green.png"));
            PngStats greenStats = Inspect(green);
            Check(greenStats.CornerAlpha == 255 && greenStats.CornerGreen == 255 && greenStats.CornerRed == 0,
                "green-screen background fills corners");
            session.OutputBackground = BackgroundMode.Transparent;

            // ---- Outputs & tracking commands ----
            session.SetSpout(true);
            Check(session.IsSpoutActive, "Spout2 starts from the session");
            controller.Refresh();
            Check(root.Q("step-output").ClassListContains("is-done") && ((TextElement)root.Q("spout-btn")).text == "Stop OBS output"
                  && root.Q("live-golive").ClassListContains("is-live"),
                "step 4 and the Go Live icon show live output");
            session.SetSpout(false);
            Check(!session.IsSpoutActive, "Spout2 stops");

            session.StartTracking(TrackingSourceMode.IPhoneOnly);
            Check(session.IsTracking && !session.StatusIsError, $"iPhone tracking starts ({session.StatusMessage})");
            session.AwayMode = true;
            Check(session.AwayMode, "away mode toggles");
            session.AwayMode = false;
            session.Calibrate();
            Check(session.IsCalibrating, "1-click calibrate begins");
            session.StopTracking();
            Check(!session.IsTracking, "tracking stops");

            // Debug log toggle: a replayable file with start/stop and events, ends cleanly.
            string logDir = Path.Combine(VerificationReportPaths.ReportDirectory, "m3", "logs");
            if (Directory.Exists(logDir)) Directory.Delete(logDir, true);
            session.SetDebugLog(true, logDir);
            string logPath = session.DebugLogPath;
            session.LogEvent("suite marker");
            controller.Refresh();
            bool toggleOn = root.Q<Toggle>("debug-log-toggle").value;
            session.SetDebugLog(false);
            string[] lines = logPath != null && File.Exists(logPath) ? File.ReadAllLines(logPath) : new string[0];
            Check(toggleOn && !session.IsDebugLogging && lines.Length >= 4
                  && lines[0].Contains("\"header\"") && lines.Any(l => l.Contains("debug log started"))
                  && lines.Any(l => l.Contains("suite marker")) && lines.Last().Contains("debug log stopped")
                  && AvaTrack.Tracking.MediaPipe.LandmarkRecorder.Load(logPath).Count == 0,
                $"debug log toggle writes a replayable log with events ({lines.Length} lines)");

            RunArmAndHandAiming(session);
            RunCameraPreview(session, controller, root);
            RunCalibrationWizard(session, controller, root);
            RunMilestone32Checks(session, controller, root, dir);

            session.Host.Unload();
        }

        private static void RunMilestone32Checks(StudioSession session, StudioUIController controller, VisualElement root, string dir)
        {
            // 1. Expression Radial Wheel + Hand Gesture Strip
            Check(controller.Wheel != null && !controller.Wheel.IsOpen, "expression wheel starts closed");
            controller.ToggleWheel();
            Check(controller.Wheel.IsOpen && root.ClassListContains("is-wheel-open") && root.Q("live-expressions").ClassListContains("is-active"),
                "expression wheel opens and activates live-bar button");
            Check(controller.Wheel.SliceCount > 0, $"expression wheel populated ({controller.Wheel.SliceCount} slices on page 1)");

            controller.Wheel.SelectCategory("Expressions");
            bool triggered = controller.Wheel.TriggerSlice(0);
            string firstExprId = session.Host.Current.Expressions[0].Id;
            Check(triggered && session.IsExpressionActive(firstExprId),
                "clicking radial wheel slice toggles avatar expression");

            Check(controller.Wheel.HandleNumberKey(5) && session.LeftHandGesture == HandGesture.Victory && session.RightHandGesture == HandGesture.Victory,
                "wheel number key 5 sets Victory hand gesture on both hands");
            session.SetHandGesture(true, HandGesture.ThumbsUp);
            Check(session.LeftHandGesture == HandGesture.ThumbsUp && session.RightHandGesture == HandGesture.Victory,
                "independent Left/Right hand gesture override works");

            controller.Wheel.ResetAll();
            Check(!session.IsExpressionActive(firstExprId) && session.LeftHandGesture == null && session.RightHandGesture == null,
                "radial wheel Reset All clears expressions and hand gestures");
            controller.ToggleWheel();
            Check(!controller.Wheel.IsOpen && !root.ClassListContains("is-wheel-open"), "expression wheel closes cleanly");

            // 2. Thumbnail / Photo Studio Mode
            controller.TogglePhotoStudio();
            Check(controller.PhotoStudio != null && controller.PhotoStudio.IsOpen && root.ClassListContains("is-photo-studio"),
                "Photo Studio opens and hides studio chrome via .is-photo-studio");
            Check(controller.PhotoStudio.ShowThirdsGrid && root.Q("photo-thirds-grid").style.display == DisplayStyle.Flex,
                "Rule-of-thirds grid visible by default in Photo Studio");

            session.SetPhotoPose(PhotoPosePreset.Wave);
            Check(session.PhotoPose == PhotoPosePreset.Wave && session.RightHandGesture == HandGesture.Open,
                "Wave pose preset activates open right hand gesture");
            session.SetPhotoPose(PhotoPosePreset.PeaceSign);
            Check(session.PhotoPose == PhotoPosePreset.PeaceSign && session.RightHandGesture == HandGesture.Victory,
                "PeaceSign pose preset activates Victory hand gesture");

            session.FreezeCurrentPose();
            Check(session.PhotoPose == PhotoPosePreset.Frozen, "FreezeCurrentPose switches Photo Studio to Frozen");

            session.SetPhotoLookAtCamera(true);
            Check(session.PhotoLookAtCamera, "Photo Studio Look-At-Camera toggles cleanly");

            session.SetFieldOfView(15f);
            Check(Mathf.Abs(session.ViewportCamera.fieldOfView - 15f) < 0.05f
                  && Mathf.Abs(session.CaptureRig.Camera.fieldOfView - 15f) < 0.05f,
                "Photo Studio FOV slider syncs ViewportCamera and CaptureRig");

            string photoPng = session.CapturePhotoStudioPng(OutputResolution.Fhd1080, false, Path.Combine(dir, "photo-studio-1080p.png"));
            PngStats photoStats = Inspect(photoPng);
            Check(photoStats.Width == 1920 && photoStats.Height == 1080 && photoStats.CornerAlpha == 0,
                "Photo Studio 1080p PNG stays transparent (Rule-of-Thirds grid excluded from CaptureRig)");

            controller.TogglePhotoStudio();
            Check(!controller.PhotoStudio.IsOpen && !root.ClassListContains("is-photo-studio"),
                "Photo Studio closes cleanly and restores live studio bar");

            // 3. Win32 Desktop Overlay & Alt+O Click-Through
            session.SetDesktopOverlay(true);
            controller.Refresh();
            Check(session.IsDesktopOverlayActive && root.ClassListContains("is-overlay")
                  && session.ViewportCamera.backgroundColor.a == 0f,
                "Desktop Overlay sets .is-overlay and clears viewport camera alpha to 0");

            session.Hotkeys.Handle(new[] { "Alt+O" }, session.Host.Profile, (id, on) => { });
            controller.Refresh();
            Check(session.IsOverlayClickThrough && root.ClassListContains("is-overlay-clickthrough"),
                "Alt+O toggles Desktop Overlay click-through and hides overlay pill");

            session.Hotkeys.Handle(new[] { "Alt+O" }, session.Host.Profile, (id, on) => { });
            controller.Refresh();
            Check(!session.IsOverlayClickThrough && !root.ClassListContains("is-overlay-clickthrough"),
                "Second Alt+O restores draggable Desktop Overlay state");

            session.SetDesktopOverlay(false);
            controller.Refresh();
            Check(!session.IsDesktopOverlayActive && !root.ClassListContains("is-overlay")
                  && session.ViewportCamera.backgroundColor.a == 1f,
                "Exiting Desktop Overlay restores opaque theme viewport backdrop");
        }

        private static StartMenuController RunStartMenu(Dictionary<string, object> details, StudioSession session,
            StudioUIController controller, CaptureRig rig, VisualElement tree, string vrm)
        {
            // Third-party assets: CC0 Quaternius mannequin with only the two clips the menu plays.
            Check(File.Exists(QuaterniusImportSettings.Folder + "License.txt")
                  && File.ReadAllText(QuaterniusImportSettings.Folder + "License.txt").Contains("CC0"),
                "Quaternius animation library ships with its CC0 licence");
            var importer = (ModelImporter)AssetImporter.GetAtPath(QuaterniusImportSettings.FbxPath);
            var avatarAsset = AssetDatabase.LoadAllAssetsAtPath(QuaterniusImportSettings.FbxPath).OfType<UnityEngine.Avatar>().FirstOrDefault();
            Check(importer != null && importer.animationType == ModelImporterAnimationType.Human
                  && avatarAsset != null && avatarAsset.isValid && avatarAsset.isHuman,
                "mannequin imports as a valid Humanoid");
            AnimationClip idle = QuaterniusImportSettings.LoadClip(QuaterniusImportSettings.IdleClip);
            AnimationClip walk = QuaterniusImportSettings.LoadClip(QuaterniusImportSettings.WalkClip);
            int clipCount = AssetDatabase.LoadAllAssetsAtPath(QuaterniusImportSettings.FbxPath).OfType<AnimationClip>()
                .Count(c => !c.name.StartsWith("__preview__"));
            Check(idle != null && walk != null && idle.isLooping && walk.isLooping && clipCount == 2,
                $"Idle_Loop and Walk_Loop import looping, other clips dropped ({clipCount} clips)");

            var menu = controller.GetComponent<StartMenuController>();
            Check(menu != null && menu.Stage != null, "studio scene has the start menu and its stage");
            if (menu == null || menu.Stage == null) return menu;

            StartMenuStage stage = menu.Stage;
            stage.Build();
            Check(stage.Figure != null && stage.FigureAnimator != null && stage.FigureAnimator.isHuman
                  && stage.FigureAnimator.runtimeAnimatorController is UnityEditor.Animations.AnimatorController ac
                  && ac.parameters.Any(p => p.name == StartMenuAssets.WalkingParam),
                "stage mannequin has a humanoid Animator with the idle/walk controller");
            Check(stage.GetComponentsInChildren<Transform>(true).All(t => t.gameObject.layer == StartMenuStage.StageLayer)
                  && (rig.Camera.cullingMask & (1 << StartMenuStage.StageLayer)) == 0,
                "stage lives on its own layer and never reaches OBS/PNG output");

            stage.StartWalk();
            float maxRadius = 0f;
            for (int i = 0; i < 100 && stage.IsWalking; i++)
            {
                stage.Step(0.05f);
                maxRadius = Mathf.Max(maxRadius, stage.Figure.localPosition.magnitude);
            }
            bool finished = !stage.IsWalking;
            for (int i = 0; i < 40; i++) stage.Step(0.05f);
            Check(finished && maxRadius > 0.5f && maxRadius < StartMenuStage.StageRadius,
                $"walk loops around the stage and stays on it (max {maxRadius:F2} m)");
            Check(stage.Figure.localPosition.magnitude < 0.01f
                  && Vector3.Angle(stage.Figure.forward, Vector3.forward) < 1f && stage.IdleRemaining > 0f,
                "after the walk it settles back facing the camera and idles");

            // Library scan: names and embedded thumbnails without loading models.
            string folder = Path.Combine(VerificationReportPaths.ReportDirectory, "m3", "library");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(Path.Combine(folder, "sub"));
            File.Copy(vrm, Path.Combine(folder, "Hoodie.vrm"));
            File.Copy(Path.Combine(Application.streamingAssetsPath, "M2", "uLipSync-VRM0.vrm"), Path.Combine(folder, "sub", "Legacy.vrm"));
            File.WriteAllBytes(Path.Combine(folder, "broken.vrm"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not an avatar");

            var sw = Stopwatch.StartNew();
            List<AvatarLibraryEntry> entries = AvatarLibrary.Scan(folder);
            details["libraryScanMs"] = sw.ElapsedMilliseconds;
            Check(entries.Count == 3, $"library lists .vrm files in the folder and one level down ({entries.Count})");
            Check(entries.Count(e => e.Thumbnail != null) == 2
                  && entries.Any(e => e.Kind == "VRM 1.0") && entries.Any(e => e.Kind == "VRM 0.x"),
                "embedded VRM 0.x and 1.0 thumbnails read from the file");
            AvatarLibraryEntry broken = entries.FirstOrDefault(e => e.Path.EndsWith("broken.vrm"));
            Check(broken != null && broken.Thumbnail == null && broken.DisplayName == "broken" && broken.Initials == "B",
                "unreadable file still listed by name with an initials placeholder");

            // Menu on first launch.
            PlayerPrefs.DeleteKey("AvaTrack.RecentAvatars");
            PlayerPrefs.DeleteKey("AvaTrack.LibraryFolder");
            menu.Configure(session, controller, stage);
            menu.Bind(tree);
            menu.Show(false);
            controller.Refresh();
            VisualElement root = controller.Root;
            Check(menu.IsOpen && controller.IsMenuOpen && !menu.CanReturn && stage.gameObject.activeSelf
                  && root.Q("empty-state").style.display == DisplayStyle.None,
                "start menu covers the studio on launch (no empty state, no Back to studio)");
            Check(!root.Q<Button>("menu-last-btn").enabledSelf && ((TextElement)root.Q("menu-last-hint")).text == "No avatar used yet"
                  && ((TextElement)root.Q("menu-folder-btn")).text == "Select folder",
                "Use last avatar disabled with a hint on a true first launch");
            Vector3 toStage = stage.Figure.position + Vector3.up - session.ViewportCamera.transform.position;
            Check(Vector3.Dot(toStage.normalized, session.ViewportCamera.transform.forward) > 0.95f,
                "viewport camera framed on the mannequin");

            session.LibraryFolder = folder;
            menu.Bind(tree);
            menu.ApplyEntries(entries);
            var cards = root.Q("menu-library-list").Query(className: "library-card").ToList();
            Check(root.Q("menu-library").ClassListContains("has-folder") && cards.Count == 3
                  && cards.Count(c => c.Q(className: "library-thumb").resolvedStyle.backgroundImage.texture != null
                                      || c.Q(className: "library-thumb").style.backgroundImage.value.texture != null) == 2
                  && cards.Count(c => c.Q(className: "library-initials") != null) == 1
                  && ((TextElement)root.Q("menu-folder-btn")).text == "Change folder",
                "folder avatars appear as a card strip with thumbnails or initials");

            PlayerPrefs.SetString("AvaTrack.RecentAvatars", vrm);
            menu.Show(false);
            Check(root.Q<Button>("menu-last-btn").enabledSelf && ((TextElement)root.Q("menu-last-hint")).text == Path.GetFileName(vrm),
                "Use last avatar enabled and names the file");
            return menu;
        }

        // ---- Helpers ------------------------------------------------------------------------------

        private sealed class PngStats
        {
            public int Width;
            public int Height;
            public byte CornerAlpha;
            public byte CornerRed;
            public byte CornerGreen;
            public float OpaqueFraction;
            public int PartialAlphaPixels;
        }

        private static PngStats Inspect(string path)
        {
            var stats = new PngStats();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return stats;

            var tex = new Texture2D(2, 2);
            tex.LoadImage(File.ReadAllBytes(path));
            Color32[] px = tex.GetPixels32();
            stats.Width = tex.width;
            stats.Height = tex.height;
            stats.CornerAlpha = px[0].a;
            stats.CornerRed = px[0].r;
            stats.CornerGreen = px[0].g;
            int opaque = 0;
            foreach (Color32 p in px)
            {
                if (p.a > 250) opaque++;
                else if (p.a > 5) stats.PartialAlphaPixels++;
            }
            stats.OpaqueFraction = px.Length > 0 ? (float)opaque / px.Length : 0f;
            Object.DestroyImmediate(tex);
            return stats;
        }

        private static void RunArmAndHandAiming(StudioSession session)
        {
            IAvatarAdapter avatar = session.Host.Current;
            Animator anim = avatar?.RootObject != null ? avatar.RootObject.GetComponentInChildren<Animator>() : null;
            Transform B(HumanBodyBones b) => anim != null && anim.isHuman ? anim.GetBoneTransform(b) : null;
            Transform upper = B(HumanBodyBones.LeftUpperArm), lower = B(HumanBodyBones.LeftLowerArm), hand = B(HumanBodyBones.LeftHand);
            Transform middle = B(HumanBodyBones.LeftMiddleProximal), mid2 = B(HumanBodyBones.LeftMiddleIntermediate);
            if (upper == null || lower == null || hand == null)
            {
                Check(false, "avatar exposes humanoid arm bones for the aiming check");
                return;
            }
            Transform rootT = avatar.RootObject.transform;
            Vector3 Local(Vector3 world) => rootT.InverseTransformDirection(world).normalized;

            // Upper arm hanging down, forearm pointing at the viewer, hand pointing up (hand raised by the face).
            var frame = new UnifiedUpperBodyFrame { IsValid = true };
            frame.LeftUpperArmRotation = Quaternion.FromToRotation(Vector3.left, Vector3.down);
            frame.LeftLowerArmRotation = Quaternion.FromToRotation(Vector3.down, Vector3.forward);
            frame.LeftHand.IsTracked = true;
            frame.LeftHand.Weight = 1f;
            frame.LeftHand.WristRotation = Quaternion.LookRotation(Vector3.up, Vector3.back);
            for (int i = 0; i < 15; i++) frame.LeftHand.FingerRotations[i] = Quaternion.identity;
            // Through the host, the way the studio delivers frames every LateUpdate.
            Quaternion handBefore = hand.localRotation;
            session.Host.ApplyBodyFrame(frame);
            typeof(AvaTrackAvatarHost).GetMethod("LateUpdate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(session.Host, null);

            float upperOff = Vector3.Angle(Local(lower.position - upper.position), Vector3.down);
            float lowerOff = Vector3.Angle(Local(hand.position - lower.position), Vector3.forward);
            Check(upperOff < 5f && lowerOff < 5f,
                $"arms aim along tracked directions on a real rig (upper {upperOff:F1}, forearm {lowerOff:F1} deg off)");
            if (middle != null && mid2 != null)
            {
                float handOff = Vector3.Angle(Local(middle.position - hand.position), Vector3.up);
                float fingerOff = Vector3.Angle(Local(mid2.position - middle.position), Vector3.up);
                Check(handOff < 5f && fingerOff < 8f,
                    $"hand and fingers aim along tracked directions (hand {handOff:F1}, finger {fingerOff:F1} deg off)");
            }
            Check(Quaternion.Angle(handBefore, hand.localRotation) > 5f, "tracked hands reach the avatar through the host (wrist turns)");

            // Palm turned 90 deg (hand still pointing up): the forearm takes most of the twist, the palm still lands.
            Quaternion forearmBefore = lower.localRotation;
            frame.LeftHand.WristRotation = Quaternion.LookRotation(Vector3.up, Vector3.left);
            avatar.ApplyUpperBody(frame);
            float forearmTwist = Quaternion.Angle(forearmBefore, lower.localRotation);
            Transform idx = B(HumanBodyBones.LeftIndexProximal), lit = B(HumanBodyBones.LeftLittleProximal);
            float palmOff = 0f;
            if (idx != null && lit != null && middle != null)
            {
                Vector3 axis = (middle.position - hand.position).normalized;
                Vector3 normal = Vector3.Cross(axis, idx.position - lit.position);
                palmOff = Vector3.Angle(Vector3.ProjectOnPlane(Local(normal), Local(axis)), Vector3.ProjectOnPlane(Vector3.left, Local(axis)));
            }
            Check(forearmTwist > 30f && palmOff < 8f,
                $"turning the palm twists the forearm ({forearmTwist:F0} deg) and the palm lands ({palmOff:F1} deg off)");
            avatar.ResetToDefaultPose();
        }

        private static void RunCalibrationWizard(StudioSession session, StudioUIController controller, VisualElement root)
        {
            var snap = new AvaTrack.Tracking.MediaPipe.TrackingOverlay.Snapshot();
            var overlay = new AvaTrack.Tracking.MediaPipe.TrackingOverlay();
            Vector2[] pose = new Vector2[33];
            pose[0] = new Vector2(0.5f, 0.40f);   // nose
            pose[11] = new Vector2(0.62f, 0.72f);  // person's left shoulder (image right)
            pose[12] = new Vector2(0.38f, 0.72f);
            Vector2[] Hand(float x, float y)
            {
                var h = new Vector2[21];
                for (int i = 0; i < 21; i++) h[i] = new Vector2(x, y + 0.08f - i * 0.005f);
                h[9] = new Vector2(x, y);
                return h;
            }
            overlay.SetRaw(new Vector2[478], pose, new[] { Hand(0.30f, 0.40f), Hand(0.70f, 0.42f) }, 10.0);
            overlay.CopyTo(snap);
            var ok = CalibrationWizard.Evaluate(snap, 10.1, 0.5f);
            overlay.SetRaw(new Vector2[478], pose, new[] { Hand(0.30f, 0.80f) }, 10.0);
            overlay.CopyTo(snap);
            var low = CalibrationWizard.Evaluate(snap, 10.1, 0.5f);
            var stale = CalibrationWizard.Evaluate(snap, 12.0, 0.5f);
            Check(ok.AllOk && !low.RightHand && !low.LeftHand && low.Hint == "Left hand is not detected" && !stale.Head,
                $"wizard pose check: both hands at nose height pass; a low hand or stale data fail with a hint ('{low.Hint}')");

            // First start opens the wizard; iPhone-only skips the pose step; finishing marks it done.
            PlayerPrefs.DeleteKey("AvaTrack.CalibrationWizardDone");
            CalibrationWizard wizard = controller.Wizard;
            wizard.Open();
            bool atSource = wizard.Current == CalibrationWizard.Step.Source && root.Q("calibration-wizard").style.display == DisplayStyle.Flex;
            wizard.ChooseSource(2);
            bool iphoneSkipsPose = session.IsTracking && wizard.Current == CalibrationWizard.Step.Face;
            typeof(CalibrationWizard).GetMethod("SkipStep", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(wizard, null);
            bool done = wizard.Current == CalibrationWizard.Step.Done && session.WizardDone;
            wizard.Close();
            session.StopTracking();
            Check(atSource && iphoneSkipsPose && done && !wizard.IsOpen,
                "calibration wizard: source first, iPhone-only skips the pose, finishing saves it as done");

            float u0 = session.UpperArmRatio, l0 = session.LowerArmRatio;
            session.SetArmRatios(0.95f, 0.70f);
            bool applied = session.Webcam == null || (Mathf.Approximately(session.Webcam.Assembler.UpperArmRatio, 0.95f)
                                                       && Mathf.Approximately(session.Webcam.Assembler.LowerArmRatio, 0.70f));
            Check(Mathf.Approximately(session.UpperArmRatio, 0.95f) && applied, "measured arm proportions are saved and used by the arm solver");
            session.SetArmRatios(u0, l0);
            PlayerPrefs.DeleteKey("AvaTrack.CalibrationWizardDone");
        }

        private static void RunCameraPreview(StudioSession session, StudioUIController controller, VisualElement root)
        {
            // Camera picker: resolution choices persist and reach the webcam source (camera stays closed here).
            var res = root.Q<DropdownField>("camera-resolution");
            Check(res != null && res.choices.Count == 3 && res.choices[1] == "1280 × 720",
                "camera resolution offers 640×480 / 1280×720 / 1920×1080");
            int before = session.CameraResolutionIndex;
            session.CameraResolutionIndex = 2;
            session.StartTracking(TrackingSourceMode.IPhoneOnly);
            session.StopTracking();
            Check(PlayerPrefs.GetInt("AvaTrack.CameraResolution", -1) == 2 && session.CameraResolutionIndex == 2,
                "camera resolution is remembered");
            session.CameraResolutionIndex = before;
            var device = root.Q<DropdownField>("camera-device");
            controller.Refresh();
            Check(device != null && device.choices.Count >= 1, $"camera dropdown lists devices ({device?.choices.Count})");

            var source = root.Q<DropdownField>("tracking-source");
            source.index = 2;
            controller.Refresh();
            bool hiddenForIphone = root.Q("camera-settings").style.display == DisplayStyle.None;
            source.index = 0;
            controller.Refresh();
            Check(hiddenForIphone && root.Q("camera-settings").style.display == DisplayStyle.Flex,
                "camera settings show for Webcam/Hybrid and hide for iPhone only");

            // Preview window: built into the UI panel (not a scene camera), closed by default, overlay toggle.
            CameraPreviewWindow preview = controller.Preview;
            Check(preview != null && preview.IsDocked && preview.Root.parent == root.Q("panel-preview") && !preview.IsOpen
                  && preview.Root.style.display == DisplayStyle.None
                  && root.Q("camera-preview-video") != null && root.Q<Toggle>("camera-preview-overlay") != null
                  && root.Q("camera-preview-resize") != null,
                "camera preview is docked at the top of the side panel, closed by default, with an overlay toggle");
            Check(session.Webcam == null || !session.PreviewOpen, "preview does not hold the camera while closed");

            // Overlay geometry: letterboxing and MediaPipe → panel mapping (mirror + bottom-up buffer).
            Rect fit = CameraPreviewWindow.FitRect(new Rect(0, 0, 400, 400), 16f / 9f);
            Check(Mathf.Approximately(fit.width, 400f) && Mathf.Abs(fit.height - 225f) < 0.01f && Mathf.Abs(fit.y - 87.5f) < 0.01f,
                "preview fits 16:9 video inside the window");
            Rect box = new Rect(10, 20, 200, 100);
            Vector2 plain = CameraPreviewWindow.ToPanel(new Vector2(0.25f, 0.1f), box, false);
            Vector2 mirrored = CameraPreviewWindow.ToPanel(new Vector2(0.25f, 0.1f), box, true);
            Check(Mathf.Approximately(plain.x, 60f) && Mathf.Approximately(plain.y, 30f)
                  && Mathf.Approximately(mirrored.x, 160f) && Mathf.Approximately(mirrored.y, 30f),
                "overlay points map onto the picture, mirrored with the video");

            // Native Media Foundation capture ships for the editor and Windows players, and loads.
            var plugin = AssetImporter.GetAtPath("Assets/Plugins/x86_64/AvaTrackCamera.dll") as PluginImporter;
            if (plugin != null && (!plugin.GetCompatibleWithEditor() || !plugin.GetCompatibleWithPlatform(BuildTarget.StandaloneWindows64)))
            {
                plugin.SetCompatibleWithAnyPlatform(false);
                plugin.SetCompatibleWithEditor(true);
                plugin.SetEditorData("CPU", "x86_64");
                plugin.SetEditorData("OS", "Windows");
                plugin.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, true);
                plugin.SetPlatformData(BuildTarget.StandaloneWindows64, "CPU", "x86_64");
                plugin.SaveAndReimport();
            }
            Check(plugin != null && plugin.GetCompatibleWithEditor() && plugin.GetCompatibleWithPlatform(BuildTarget.StandaloneWindows64)
                  && AvaTrack.Tracking.MediaPipe.NativeCamera.Available,
                $"native camera capture plugin loads in the editor and ships for Windows ({AvaTrack.Tracking.MediaPipe.NativeCamera.DeviceNames().Length} cameras listed)");

            var overlay = new AvaTrack.Tracking.MediaPipe.TrackingOverlay();
            overlay.SetRaw(null, new Vector2[33], new[] { new Vector2[21] }, 5.0);
            var snap = new AvaTrack.Tracking.MediaPipe.TrackingOverlay.Snapshot();
            overlay.CopyTo(snap);
            Check(snap.PoseCount == 33 && snap.HandCount == 1 && snap.FaceCount == 0 && snap.PoseTime == 5.0,
                "overlay snapshot carries pose and hand points");
        }

        private static void Check(bool condition, string label)
        {
            (condition ? Passed : Failed).Add(label);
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
