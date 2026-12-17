using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Avatars;
using AvaTrack.Core.Tracking;
using AvaTrack.Tracking.Calibration;
using AvaTrack.Tracking.Fusion;
using AvaTrack.Tracking.MediaPipe;
using AvaTrack.UI.Studio;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Milestone 4 verification suite: corrupt/unsupported avatar resilience (keeping previous avatar),
    /// webcam unplug/replug recovery, iPhone Wi-Fi drop/reconnect watchdog, hot-path frame budget (&lt; 8 ms),
    /// 1,000-tick soak stability, and StudioPerformanceMonitor.
    /// </summary>
    public static class M4VerificationSuite
    {
        private static readonly List<string> Passed = new List<string>();
        private static readonly List<string> Failed = new List<string>();

        [MenuItem("AvaTrack/Milestone 4/Run M4 Verification Suite")]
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
            string reportPath = VerificationReportPaths.Report("m4-verification-report.json");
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
                foreach (string f in Failed) Debug.LogError("[M4VerificationSuite] FAIL " + f);
                throw new Exception($"[M4VerificationSuite] {Failed.Count} check(s) FAILED. Report: {reportPath}");
            }

            Debug.Log($"[M4VerificationSuite] ALL {Passed.Count} M4 CHECKS PASSED. Report written to {reportPath}");
        }

        private static void Run(Dictionary<string, object> details)
        {
            M3StudioSceneBuilder.Build();
            EditorSceneManager.OpenScene(M3StudioSceneBuilder.ScenePath);

            var session = Object.FindAnyObjectByType<StudioSession>();
            Check(session != null && session.Host != null && session.CaptureRig != null,
                "Studio scene provides session, host and capture rig");
            if (session == null) return;

            // ---- 1. Corrupt & unsupported avatar resilience ----
            string validVrm = Path.Combine(Application.streamingAssetsPath, "M2", "uLipSync-VRM1.vrm");
            bool loadedValid = AwaitSync(session.LoadAvatarAsync(validVrm), "Load baseline VRM");
            Check(loadedValid && session.HasAvatar, "baseline VRM loads cleanly");
            var originalAdapter = session.Host.Current;

            string scratchDir = Path.Combine(VerificationReportPaths.ReportDirectory, "m4-corrupt");
            Directory.CreateDirectory(scratchDir);
            string badBundle = Path.Combine(scratchDir, "corrupt.avatrack");
            string badVrm = Path.Combine(scratchDir, "corrupt.vrm");
            string badExt = Path.Combine(scratchDir, "readme.txt");
            File.WriteAllBytes(badBundle, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 1, 2, 3, 4 });
            File.WriteAllBytes(badVrm, new byte[] { 0x67, 0x6C, 0x54, 0x46, 0x00, 0x00 }); // truncated glTF header
            File.WriteAllText(badExt, "not an avatar");

            bool r1 = AwaitSync(session.LoadAvatarAsync(badBundle), "Load corrupt .avatrack");
            Check(!r1 && session.StatusIsError && session.StatusMessage.Contains("still loaded")
                  && session.Host.Current == originalAdapter,
                $"corrupt .avatrack rejected cleanly while keeping previous avatar ({session.StatusMessage})");

            bool r2 = AwaitSync(session.LoadAvatarAsync(badVrm), "Load corrupt .vrm");
            Check(!r2 && session.StatusIsError && session.StatusMessage.Contains("still loaded")
                  && session.Host.Current == originalAdapter,
                $"corrupt .vrm rejected cleanly while keeping previous avatar ({session.StatusMessage})");

            bool r3 = AwaitSync(session.LoadAvatarAsync(badExt), "Load unsupported .txt");
            Check(!r3 && session.StatusIsError && session.StatusMessage.Contains("still loaded")
                  && session.Host.Current == originalAdapter,
                $"unsupported extension rejected cleanly while keeping previous avatar ({session.StatusMessage})");

            // ---- 2. Webcam disconnect & replug recovery ----
            var camGo = new GameObject("M4_WebcamRecoveryTest");
            try
            {
                var cam = camGo.AddComponent<MediaPipeTrackingSource>();
                var notices = new List<string>();
                cam.Notice += n => notices.Add(n);

                bool reopenShouldSucceed = false;
                cam.CheckDisconnectRecovery(1.0, hasLiveFrame: true, () => reopenShouldSucceed);
                Check(!cam.IsCameraDisconnected, "webcam starts connected when live frames arrive");

                cam.CheckDisconnectRecovery(5.5, hasLiveFrame: false, () => reopenShouldSucceed);
                Check(cam.IsCameraDisconnected && notices.Count == 1 && notices[0].Contains("disconnected"),
                    "webcam marks disconnected and raises notice after 4s without frames");

                cam.CheckDisconnectRecovery(7.6, hasLiveFrame: false, () => reopenShouldSucceed);
                Check(cam.IsCameraDisconnected, "webcam remains waiting while reopen returns false");

                reopenShouldSucceed = true;
                cam.CheckDisconnectRecovery(9.7, hasLiveFrame: false, () => reopenShouldSucceed);
                Check(!cam.IsCameraDisconnected && notices.Count == 2 && notices[1].Contains("reconnected"),
                    "webcam automatically recovers and raises reconnected notice on replug");
            }
            finally
            {
                Object.DestroyImmediate(camGo);
            }

            // ---- 3. iPhone Wi-Fi drop & reconnect watchdog ----
            var statuses = new List<(string msg, bool err)>();
            void CaptureStatus(string m, bool e) => statuses.Add((m, e));
            session.StatusRaised += CaptureStatus;
            try
            {
                session.TickIPhoneWatchdog(1.0, iphoneReceiving: true);
                Check(!session.IsIPhoneDisconnected, "iPhone watchdog active after packet");

                session.TickIPhoneWatchdog(4.0, iphoneReceiving: false);
                Check(session.IsIPhoneDisconnected && statuses.Count > 0 && statuses[statuses.Count - 1].err,
                    $"iPhone watchdog flags dropout after 2.5s ({statuses[statuses.Count - 1].msg})");

                session.TickIPhoneWatchdog(5.0, iphoneReceiving: true);
                Check(!session.IsIPhoneDisconnected && statuses[statuses.Count - 1].msg.Contains("reconnected"),
                    "iPhone watchdog raises reconnected toast when packets resume");
            }
            finally
            {
                session.StatusRaised -= CaptureStatus;
            }

            // ---- 4. Hot-path frame budget (< 8 ms) & 1,000-tick soak ----
            var mockFace = new MockFace();
            var mockBody = new MockBody();
            var router = new TrackingFusionRouter(mockFace, null, mockBody, null, new CalibrationController())
            {
                ActiveMode = TrackingSourceMode.WebcamOnly,
                Responsiveness = ResponsivenessPreset.Snappy
            };
            var hotkeys = new ExpressionHotkeys();
            var face = new UnifiedFaceFrame();
            var body = new UnifiedUpperBodyFrame();

            // Warmup 60 ticks before measuring
            for (int i = 0; i < 60; i++)
            {
                mockFace.Tick(i * 0.016);
                mockBody.Tick(i * 0.016);
                router.Tick(i * 0.016, face, body);
                session.Host.ApplyFaceFrame(face);
                session.Host.ApplyBodyFrame(body);
                hotkeys.Tick(session);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long memBefore = GC.GetTotalMemory(false);

            var sw = Stopwatch.StartNew();
            const int soakFrames = 1000;
            for (int i = 0; i < soakFrames; i++)
            {
                double t = 2.0 + i * 0.016;
                mockFace.Tick(t);
                mockBody.Tick(t);
                router.Tick(t, face, body);
                session.Host.ApplyFaceFrame(face);
                session.Host.ApplyBodyFrame(body);
                hotkeys.Tick(session);
                if (i % 50 == 0)
                {
                    session.CaptureRig.Camera.Render();
                }
            }
            sw.Stop();

            long memMid = GC.GetTotalMemory(false);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long memAfterGc = GC.GetTotalMemory(false);

            double avgMs = sw.Elapsed.TotalMilliseconds / soakFrames;
            double deltaMb = (memAfterGc - memBefore) / (1024.0 * 1024.0);
            details["soak"] = new Dictionary<string, object>
            {
                ["frames"] = soakFrames,
                ["totalMs"] = sw.Elapsed.TotalMilliseconds,
                ["avgFrameMs"] = avgMs,
                ["retainedDeltaMbAfterGc"] = deltaMb,
                ["preGcHeapMb"] = memMid / (1024.0 * 1024.0),
            };
            Check(avgMs < 8.0, $"1,000-tick hot path + periodic render averages {avgMs:F3} ms/frame (< 8.0 ms budget)");
            Check(deltaMb < 15.0, $"retained managed memory after 1,000 ticks + GC is {deltaMb:F2} MB (< 15 MB)");

            // ---- 5. StudioPerformanceMonitor ----
            using (var monitor = new StudioPerformanceMonitor())
            {
                for (int i = 0; i < 60; i++) monitor.RecordSample(4.5f);
                string summary = monitor.FormatSummary();
                Check(monitor.IsWithinBudget && Mathf.Abs(monitor.AverageFrameMs - 4.5f) < 0.01f
                      && summary.Contains("Frame:") && summary.Contains("fps"),
                    $"StudioPerformanceMonitor computes rolling stats ({summary})");
            }

            session.Host.Unload();
        }

        private static void Check(bool condition, string label) => (condition ? Passed : Failed).Add(label);

        private static T AwaitSync<T>(Task<T> task, string label, int timeoutMs = 180000)
        {
            var sw = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"{label} timed out.");
                Thread.Sleep(10);
            }
            if (task.IsFaulted) throw task.Exception?.GetBaseException() ?? new Exception($"{label} failed.");
            return task.GetAwaiter().GetResult();
        }

        private sealed class MockFace : IFaceTrackingSource
        {
            private readonly UnifiedFaceFrame _src = new UnifiedFaceFrame { IsValid = true };
            public string SourceId => "m4-mock-face";
            public bool IsRunning => true;
            public bool IsReceivingData => true;
            public void StartSource() { }
            public void StopSource() { }
            public void Dispose() { }
            public void Tick(double t)
            {
                _src.TimestampSeconds = t;
                _src.HeadRotation = Quaternion.Euler(Mathf.Sin((float)t) * 12f, Mathf.Cos((float)t) * 18f, 0f);
                _src.SetWeight(ArkitBlendshape.JawOpen, (Mathf.Sin((float)t * 3f) + 1f) * 0.3f);
            }
            public bool TryReadLatestFaceFrame(UnifiedFaceFrame dst)
            {
                Array.Copy(_src.Blendshapes, dst.Blendshapes, dst.Blendshapes.Length);
                dst.HeadRotation = _src.HeadRotation;
                dst.TimestampSeconds = _src.TimestampSeconds;
                dst.IsValid = true;
                return true;
            }
        }

        private sealed class MockBody : IBodyTrackingSource
        {
            private readonly UnifiedUpperBodyFrame _src = new UnifiedUpperBodyFrame { IsValid = true };
            public string SourceId => "m4-mock-body";
            public bool IsRunning => true;
            public bool IsReceivingData => true;
            public void StartSource() { }
            public void StopSource() { }
            public void Dispose() { }
            public void Tick(double t)
            {
                _src.TimestampSeconds = t;
                _src.SpineRotation = Quaternion.Euler(0f, Mathf.Sin((float)t) * 5f, 0f);
                _src.LeftUpperArmRotation = Quaternion.Euler(0f, 0f, 45f + Mathf.Sin((float)t) * 10f);
            }
            public bool TryReadLatestBodyFrame(UnifiedUpperBodyFrame dst)
            {
                dst.SpineRotation = _src.SpineRotation;
                dst.LeftUpperArmRotation = _src.LeftUpperArmRotation;
                dst.TimestampSeconds = _src.TimestampSeconds;
                dst.IsValid = true;
                return true;
            }
        }
    }
}
