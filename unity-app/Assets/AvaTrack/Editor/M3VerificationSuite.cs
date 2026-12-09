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
            "studio-root", "top-bar", "status-line", "mode-simple-btn", "mode-advanced-btn", "theme-btn",
            "setup-sidebar", "sidebar-collapse-btn", "step-avatar", "avatar-open-btn", "avatar-tier",
            "step-tracking", "tracking-source", "tracking-start-btn", "calibrate-btn", "away-btn",
            "step-output", "spout-btn", "png-btn", "output-resolution", "output-background",
            "viewport", "empty-state", "empty-open-btn", "recent-list", "quick-dock",
            "inspector-drawer", "inspector-collapse-btn", "motion-style", "responsiveness", "mirror-toggle",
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
            Check(tree.Query(className: "advanced-only").ToList().Count >= 3, "advanced-only sections tagged");

            string tokens = File.ReadAllText("Assets/AvaTrack/UI/Styles/AvaTrackTokens.uss");
            Check(tokens.Contains(".mode-simple .advanced-only") && tokens.Contains("display: none"),
                "Simple mode hides advanced-only via USS");

            controller.SetAdvanced(true);
            Check(controller.IsAdvanced && !root.ClassListContains("mode-simple")
                  && root.Q("mode-advanced-btn").ClassListContains("is-selected"),
                "Advanced toggle swaps mode classes and segment");
            controller.SetAdvanced(false);

            controller.SetLightTheme(true);
            Check(controller.IsLightTheme && !root.ClassListContains("theme-dark")
                  && session.ViewportCamera.backgroundColor == StudioUIController.LightViewport,
                "Light theme swaps root class and viewport backdrop");
            controller.SetLightTheme(false);
            Check(session.ViewportCamera.backgroundColor == StudioUIController.DarkViewport, "Dark theme restores backdrop");

            controller.SetZen(true);
            Check(controller.IsZen, "F9 zen mode hides chrome");
            controller.SetZen(false);

            Check(((TextElement)root.Q("avatar-open-btn")).text == "Select Avatar" && root.Q("empty-state").style.display != DisplayStyle.None,
                "empty state before an avatar is loaded");
            Check(root.Q<DropdownField>("tracking-source").choices.Count == 3
                  && root.Q<DropdownField>("output-resolution").choices.Count == 4,
                "dropdowns populated");

            // ---- Avatar through the session ----
            string vrm = Path.Combine(Application.streamingAssetsPath, "M2", "uLipSync-VRM1.vrm");
            bool loaded = AwaitSync(session.LoadAvatarAsync(vrm), "Studio avatar load");
            Check(loaded && session.HasAvatar, $"session loads VRM ({session.StatusMessage})");
            if (!session.HasAvatar) return;

            controller.Refresh();
            Check(!string.IsNullOrEmpty(session.FaceTierLabel) && root.Q("empty-state").style.display == DisplayStyle.None
                  && ((TextElement)root.Q("avatar-open-btn")).text == "Change"
                  && root.Q("step-avatar").ClassListContains("is-done"),
                $"checklist step 1 done, tier badge '{session.FaceTierLabel}'");
            Check(session.RecentAvatars.Contains(vrm), "loaded avatar remembered in Recent");

            session.FrameAvatar();
            Vector3 toAvatar = session.Host.Current.RootObject.transform.position - session.ViewportCamera.transform.position;
            Check(Vector3.Dot(toAvatar.normalized, session.ViewportCamera.transform.forward) > 0.5f, "camera framed on avatar");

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
            Check(root.Q("step-output").ClassListContains("is-done") && ((TextElement)root.Q("spout-btn")).text == "Stop OBS Output",
                "checklist step 3 shows live output");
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
