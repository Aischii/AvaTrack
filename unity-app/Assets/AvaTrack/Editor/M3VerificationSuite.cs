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
            "checklist", "checklist-pill", "checklist-pill-text", "checklist-card", "checklist-collapse-btn",
            "step-avatar", "step-avatar-btn", "step-tracking", "step-tracking-btn", "step-output", "step-output-btn",
            "toast-stack",
            "card-avatar", "avatar-open-btn", "avatar-tier", "reset-view-btn",
            "card-tracking", "tracking-source", "tracking-start-btn", "calibrate-btn", "motion-style", "responsiveness", "mirror-toggle",
            "card-output", "spout-btn", "png-btn", "output-resolution", "output-background",
            "card-settings", "mode-simple-btn", "mode-advanced-btn", "theme-dark-btn", "theme-light-btn", "autohide-toggle", "shortcut-list",
            "bottom-bar", "rail-avatar", "rail-tracking", "rail-output", "rail-settings",
            "live-calibrate", "live-away", "live-photo", "live-golive", "live-hide",
        };

        private static readonly string[] IconNames =
        {
            "avatar", "tracking", "output", "settings", "calibrate", "away", "photo", "golive", "hide", "close", "check",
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
            Check(tokens.Contains(".mode-simple .advanced-only") && tokens.Contains(".studio-root.is-idle .chrome"),
                "USS hides advanced-only in Simple and fades chrome when idle");

            // Icons: SVGs must import as vector images so they stay crisp and take the theme tint.
            string[] badIcons = IconNames.Where(n =>
                AssetDatabase.LoadAssetAtPath<VectorImage>($"Assets/AvaTrack/UI/Icons/{n}.svg") == null).ToArray();
            Check(badIcons.Length == 0, $"{IconNames.Length} SVG icons import as VectorImage (failed: {string.Join(", ", badIcons)})");
            Check(tree.Query<Button>(className: "icon-btn").ToList().All(bn => !string.IsNullOrEmpty(bn.tooltip)),
                "every icon button has a tooltip");

            // Cards: one at a time, rail toggles, Esc/close.
            controller.OpenCard("tracking");
            Check(controller.OpenCardId == "tracking" && root.Q("card-tracking").ClassListContains("is-open")
                  && root.Q("rail-tracking").ClassListContains("is-active"), "rail opens its card");
            controller.OpenCard("output");
            Check(!root.Q("card-tracking").ClassListContains("is-open") && root.Q("card-output").ClassListContains("is-open")
                  && !root.Q("rail-tracking").ClassListContains("is-active"), "only one card open at a time");
            controller.ToggleCard("output");
            Check(controller.OpenCardId == null && !root.Q("card-output").ClassListContains("is-open"), "clicking the open card's icon closes it");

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

            Check(controller.IsChecklistExpanded && ((TextElement)root.Q("checklist-pill-text")).text == "Setup 0/3",
                "checklist open on first launch, 0/3");
            Check(root.Q("empty-state").style.display != DisplayStyle.None, "empty state before an avatar is loaded");
            Check(root.Q<DropdownField>("tracking-source").choices.Count == 3
                  && root.Q<DropdownField>("output-resolution").choices.Count == 4
                  && root.Q("shortcut-list").childCount >= 6,
                "dropdowns and shortcut list populated");

            // ---- Avatar through the session ----
            string vrm = Path.Combine(Application.streamingAssetsPath, "M2", "uLipSync-VRM1.vrm");
            bool loaded = AwaitSync(session.LoadAvatarAsync(vrm), "Studio avatar load");
            Check(loaded && session.HasAvatar, $"session loads VRM ({session.StatusMessage})");
            if (!session.HasAvatar) return;

            controller.Refresh();
            Check(!string.IsNullOrEmpty(session.FaceTierLabel) && root.Q("empty-state").style.display == DisplayStyle.None
                  && ((TextElement)root.Q("avatar-open-btn")).text == "Change avatar"
                  && root.Q("step-avatar").ClassListContains("is-done")
                  && ((TextElement)root.Q("checklist-pill-text")).text == "Setup 1/3",
                $"checklist step 1 done, tier badge '{session.FaceTierLabel}'");

            // Auto-hide: idle only with an avatar, no open card, after the timeout.
            float t0 = Time.realtimeSinceStartup;
            controller.UpdateIdle(t0, true);
            controller.UpdateIdle(t0 + StudioUIController.IdleSeconds + 0.1f, false);
            Check(controller.IsIdle, "chrome fades after idle timeout");
            controller.UpdateIdle(t0 + StudioUIController.IdleSeconds + 0.2f, true);
            Check(!controller.IsIdle, "activity brings chrome back");
            controller.OpenCard("avatar");
            controller.UpdateIdle(t0 + 100f, false);
            Check(!controller.IsIdle, "no fade while a card is open");
            controller.CloseCards();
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
                "step 3 and the Go Live icon show live output");
            Check(!controller.IsChecklistExpanded, "checklist collapses to the pill once live");
            controller.SetChecklistExpanded(true);
            Check(controller.IsChecklistExpanded, "pill reopens the checklist");
            controller.SetChecklistExpanded(null);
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

            session.Host.Unload();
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
