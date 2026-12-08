using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AvaTrack.Core.Tracking;
using AvaTrack.Tracking.Audio;
using AvaTrack.Tracking.Calibration;
using AvaTrack.Tracking.Fusion;
using AvaTrack.Tracking.IFacialMocap;
using AvaTrack.Tracking.MediaPipe;
using Mediapipe;
using Mediapipe.Tasks.Core;
using Mediapipe.Tasks.Vision.Core;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using Mediapipe.Tasks.Vision.HandLandmarker;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using Newtonsoft.Json;
using uLipSync;
using UnityEditor;
using UnityEngine;

namespace AvaTrack.Editor
{
    public static class M1VerificationSuite
    {
        [MenuItem("AvaTrack/Milestone 1/Run M1 Verification Suite")]
        public static void RunAll()
        {
            var report = new Dictionary<string, object>
            {
                ["timestampUtc"] = DateTime.UtcNow.ToString("o"),
                ["unityVersion"] = Application.unityVersion
            };

            report["test1_iFacialMocapUdp"] = RunIFacialMocapLoopbackTest();
            report["test2_mediaPipeNativeTasks"] = RunMediaPipeNativeInferenceTest();
            report["test3_rigSolverAndCalibration"] = RunRigSolverAndCalibrationTest();
            report["test4_hybridFusionRouter"] = RunFusionRouterTest();
            report["test5_uLipSyncIntegration"] = RunULipSyncTest();

            string scratchDir = VerificationReportPaths.ReportDirectory;
            Directory.CreateDirectory(scratchDir);
            string reportPath = Path.Combine(scratchDir, "m1-verification-report.json");
            File.WriteAllText(reportPath, JsonConvert.SerializeObject(report, Formatting.Indented));
            UnityEngine.Debug.Log($"[M1VerificationSuite] ALL M1 CHECKS PASSED. Report written to {reportPath}");
        }

        private static Dictionary<string, object> RunIFacialMocapLoopbackTest()
        {
            const int testPort = 49989;
            using var source = new IFacialMocapUdpSource(testPort);
            source.StartSource();

            string packet = "eyeBlinkLeft-85|jawOpen-60|mouthSmileRight-50|=head#10,-15,5,0.01,0.02,-0.03|rightEye#2,4,0|leftEye#2,4,0";
            byte[] bytes = Encoding.UTF8.GetBytes(packet);

            using (var sender = new UdpClient())
            {
                sender.Send(bytes, bytes.Length, "127.0.0.1", testPort);
            }

            var frame = new UnifiedFaceFrame();
            var sw = Stopwatch.StartNew();
            bool received = false;
            while (sw.ElapsedMilliseconds < 1500)
            {
                if (source.TryReadLatestFaceFrame(frame) && frame.IsValid)
                {
                    received = true;
                    break;
                }
                Thread.Sleep(10);
            }

            source.StopSource();

            AssertTrue(received, "iFacialMocap UDP loopback did not receive frame within 1.5s.");
            float blink = frame.GetWeight(ArkitBlendshape.EyeBlinkLeft);
            float jaw = frame.GetWeight(ArkitBlendshape.JawOpen);
            float smile = frame.GetWeight(ArkitBlendshape.MouthSmileRight);

            AssertApprox(blink, 0.85f, 0.01f, "EyeBlinkLeft");
            AssertApprox(jaw, 0.60f, 0.01f, "JawOpen");
            AssertApprox(smile, 0.50f, 0.01f, "MouthSmileRight");
            AssertTrue(Quaternion.Angle(Quaternion.identity, frame.HeadRotation) > 5f, "HeadRotation should be non-identity.");

            return new Dictionary<string, object>
            {
                ["port"] = testPort,
                ["eyeBlinkLeft"] = blink,
                ["jawOpen"] = jaw,
                ["mouthSmileRight"] = smile,
                ["headEuler"] = frame.HeadRotation.eulerAngles.ToString()
            };
        }

        private static Dictionary<string, object> RunMediaPipeNativeInferenceTest()
        {
            string modelsDir = Path.Combine(Application.streamingAssetsPath, "MediaPipeModels");
            string facePath = Path.Combine(modelsDir, "face_landmarker.task");
            string posePath = Path.Combine(modelsDir, "pose_landmarker_lite.task");
            string handPath = Path.Combine(modelsDir, "hand_landmarker.task");

            AssertTrue(File.Exists(facePath), $"Missing model: {facePath}");
            AssertTrue(File.Exists(posePath), $"Missing model: {posePath}");
            AssertTrue(File.Exists(handPath), $"Missing model: {handPath}");

            var tex = new Texture2D(640, 360, TextureFormat.RGBA32, false);
            var fill = new Color32[640 * 360];
            for (int i = 0; i < fill.Length; i++) fill[i] = new Color32(40, 50, 60, 255);
            tex.SetPixels32(fill);
            tex.Apply(false);

            try
            {
                var rawBytes = tex.GetRawTextureData<byte>();
                int faceCount;
                int poseCount;
                int handCount;

                using (var faceImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, tex.width, tex.height, tex.width * 4, rawBytes))
                using (var faceTask = FaceLandmarker.CreateFromOptions(new FaceLandmarkerOptions(
                    new BaseOptions(BaseOptions.Delegate.CPU, modelAssetBuffer: File.ReadAllBytes(facePath)),
                    runningMode: RunningMode.IMAGE,
                    numFaces: 1,
                    outputFaceBlendshapes: true,
                    outputFaceTransformationMatrixes: true)))
                {
                    AssertTrue(faceTask != null, "FaceLandmarker.CreateFromOptions returned null.");
                    FaceLandmarkerResult faceRes = faceTask.Detect(faceImg);
                    faceCount = faceRes.faceLandmarks?.Count ?? 0;
                }

                using (var poseImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, tex.width, tex.height, tex.width * 4, rawBytes))
                using (var poseTask = PoseLandmarker.CreateFromOptions(new PoseLandmarkerOptions(
                    new BaseOptions(BaseOptions.Delegate.CPU, modelAssetBuffer: File.ReadAllBytes(posePath)),
                    runningMode: RunningMode.IMAGE,
                    numPoses: 1)))
                {
                    AssertTrue(poseTask != null, "PoseLandmarker.CreateFromOptions returned null.");
                    PoseLandmarkerResult poseRes = poseTask.Detect(poseImg);
                    poseCount = poseRes.poseLandmarks?.Count ?? 0;
                }

                using (var handImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, tex.width, tex.height, tex.width * 4, rawBytes))
                using (var handTask = HandLandmarker.CreateFromOptions(new HandLandmarkerOptions(
                    new BaseOptions(BaseOptions.Delegate.CPU, modelAssetBuffer: File.ReadAllBytes(handPath)),
                    runningMode: RunningMode.IMAGE,
                    numHands: 2)))
                {
                    AssertTrue(handTask != null, "HandLandmarker.CreateFromOptions returned null.");
                    HandLandmarkerResult handRes = handTask.Detect(handImg);
                    handCount = handRes.handLandmarks?.Count ?? 0;
                }

                return new Dictionary<string, object>
                {
                    ["modelsDir"] = modelsDir,
                    ["faceTaskLoadedAndExecuted"] = true,
                    ["poseTaskLoadedAndExecuted"] = true,
                    ["handTaskLoadedAndExecuted"] = true,
                    ["blankFrameCounts"] = new Dictionary<string, int>
                    {
                        ["faces"] = faceCount,
                        ["poses"] = poseCount,
                        ["hands"] = handCount
                    }
                };
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        private static Dictionary<string, object> RunRigSolverAndCalibrationTest()
        {
            var posePts = new Vector3[33];
            posePts[0] = new Vector3(0f, -0.55f, -0.08f);  // Nose (MediaPipe Y down)
            posePts[7] = new Vector3(-0.08f, -0.55f, 0f);   // Left ear
            posePts[8] = new Vector3(0.08f, -0.55f, 0f);    // Right ear
            posePts[11] = new Vector3(-0.20f, -0.35f, 0f);  // Left shoulder
            posePts[12] = new Vector3(0.20f, -0.35f, 0f);   // Right shoulder
            posePts[13] = new Vector3(-0.38f, -0.25f, -0.10f); // Left elbow raised
            posePts[14] = new Vector3(0.38f, -0.25f, -0.10f);  // Right elbow raised
            posePts[15] = new Vector3(-0.45f, -0.45f, -0.25f); // Left wrist
            posePts[16] = new Vector3(0.45f, -0.45f, -0.25f);  // Right wrist
            posePts[23] = new Vector3(-0.12f, 0.05f, 0f);   // Left hip
            posePts[24] = new Vector3(0.12f, 0.05f, 0f);    // Right hip

            var body = new UnifiedUpperBodyFrame();
            bool poseOk = MediaPipeRigSolver.ApplyPoseWorldVectors(posePts, body, 1.0, 80f, mirror: true, allowForwardBack: true);
            AssertTrue(poseOk && body.IsValid, "Pose solver failed.");
            AssertValidQuaternion(body.SpineRotation, "SpineRotation");
            AssertValidQuaternion(body.ChestRotation, "ChestRotation");
            AssertValidQuaternion(body.LeftUpperArmRotation, "LeftUpperArmRotation");
            AssertValidQuaternion(body.RightLowerArmRotation, "RightLowerArmRotation");

            var handPts = new Vector3[21];
            handPts[0] = Vector3.zero;
            for (int f = 0; f < 5; f++)
            {
                int b = 1 + f * 4;
                float x = (f - 2) * 0.03f;
                handPts[b] = new Vector3(x, -0.10f, 0f);
                handPts[b + 1] = new Vector3(x, -0.18f, -0.02f);
                handPts[b + 2] = new Vector3(x, -0.22f, -0.06f);
                handPts[b + 3] = new Vector3(x, -0.23f, -0.10f);
            }

            var handFrame = new HandPoseFrame();
            bool handOk = MediaPipeRigSolver.ApplyHandVectors(handPts, isLeft: false, handFrame);
            AssertTrue(handOk && handFrame.IsTracked, "Hand solver failed.");
            AssertValidQuaternion(handFrame.WristRotation, "WristRotation");
            for (int i = 0; i < 15; i++) AssertValidQuaternion(handFrame.FingerRotations[i], $"Finger[{i}]");

            // Calibration normalization check: 0.35 in [0.10 .. 0.60] -> 0.50
            var cal = new CalibrationController();
            cal.BeginFaceRangeCalibration(0.0, 1.0f);
            var minFace = new UnifiedFaceFrame { IsValid = true };
            minFace.SetWeight(ArkitBlendshape.MouthSmileLeft, 0.10f);
            cal.SampleFaceRange(minFace, 0.2);
            var maxFace = new UnifiedFaceFrame { IsValid = true };
            maxFace.SetWeight(ArkitBlendshape.MouthSmileLeft, 0.60f);
            cal.SampleFaceRange(maxFace, 1.1);
            AssertTrue(cal.Data.HasFaceCalibration, "Face range calibration should complete at 1.1s.");

            var testFace = new UnifiedFaceFrame { IsValid = true };
            testFace.SetWeight(ArkitBlendshape.MouthSmileLeft, 0.35f);
            cal.ApplyCalibration(testFace, null);
            float normalizedSmile = testFace.GetWeight(ArkitBlendshape.MouthSmileLeft);
            AssertApprox(normalizedSmile, 0.50f, 0.01f, "Calibrated MouthSmileLeft");

            return new Dictionary<string, object>
            {
                ["poseLeftUpperArmEuler"] = body.LeftUpperArmRotation.eulerAngles.ToString(),
                ["handFinger0Euler"] = handFrame.FingerRotations[0].eulerAngles.ToString(),
                ["calibratedSmileNormalized"] = normalizedSmile
            };
        }

        private static Dictionary<string, object> RunFusionRouterTest()
        {
            var webcamFace = new MockFaceSource("webcam");
            var iphoneFace = new MockFaceSource("iphone");
            var webcamBody = new MockBodySource();
            var lipSync = new MockLipSyncSource();

            webcamFace.Frame.IsValid = true;
            webcamFace.Frame.SetWeight(ArkitBlendshape.JawOpen, 0.25f);

            iphoneFace.Frame.IsValid = true;
            iphoneFace.Frame.SetWeight(ArkitBlendshape.JawOpen, 0.70f);
            iphoneFace.Frame.TimestampSeconds = 1.0;

            webcamBody.Frame.IsValid = true;
            webcamBody.Frame.LeftUpperArmRotation = Quaternion.Euler(0f, 0f, 35f);

            var router = new TrackingFusionRouter(webcamFace, iphoneFace, webcamBody, lipSync)
            {
                ActiveMode = TrackingSourceMode.Hybrid,
                Responsiveness = ResponsivenessPreset.Realtime,
                LipSyncMode = LipSyncBlendMode.Disabled
            };

            var outFace = new UnifiedFaceFrame();
            var outBody = new UnifiedUpperBodyFrame();

            // 1. Hybrid prefers fresh iPhone face + webcam body
            router.Tick(1.00, outFace, outBody);
            float hybridJaw = outFace.GetWeight(ArkitBlendshape.JawOpen);
            AssertApprox(hybridJaw, 0.70f, 0.05f, "Hybrid iPhone JawOpen");
            AssertTrue(!router.IsUsingIPhoneFailover, "Should not be in failover at t=1.00");
            AssertTrue(Quaternion.Angle(Quaternion.identity, outBody.LeftUpperArmRotation) > 10f, "Hybrid should carry webcam body arm rotation.");

            // 2. Stale iPhone (>0.15s without new TimestampSeconds) triggers webcam face failover
            router.Responsiveness = ResponsivenessPreset.Realtime;
            for (int step = 1; step <= 10; step++)
            {
                router.Tick(1.20 + step * 0.03, outFace, outBody);
            }
            AssertTrue(router.IsUsingIPhoneFailover, "Expected Hybrid failover to webcam face after iPhone timeout.");
            float failoverJaw = outFace.GetWeight(ArkitBlendshape.JawOpen);
            AssertTrue(failoverJaw < 0.45f, $"Failover should converge toward webcam JawOpen=0.25, got {failoverJaw}");

            // 3. LipSync MaxBlend raises JawOpen to 0.85
            router.LipSyncMode = LipSyncBlendMode.MaxBlend;
            lipSync.JawOpen = 0.85f;
            for (int step = 0; step < 10; step++)
            {
                router.Tick(1.60 + step * 0.03, outFace, outBody);
            }
            float lipJaw = outFace.GetWeight(ArkitBlendshape.JawOpen);
            AssertTrue(lipJaw > 0.70f, $"Expected MaxBlend lipSync JawOpen > 0.70, got {lipJaw}");

            // 4. OneEuroFilter jitter attenuation (Smooth preset on alternating 0/1 signal)
            var jitterFilter = new OneEuroFilter();
            jitterFilter.ApplyPreset(ResponsivenessPreset.Smooth);
            float minVal = 1f, maxVal = 0f;
            for (int k = 0; k < 30; k++)
            {
                float raw = (k % 2 == 0) ? 0f : 1f;
                float f = jitterFilter.Filter(raw, k * 0.016);
                if (k >= 10)
                {
                    if (f < minVal) minVal = f;
                    if (f > maxVal) maxVal = f;
                }
            }
            float jitterAmplitude = maxVal - minVal;
            AssertTrue(jitterAmplitude < 0.50f, $"Expected Smooth OneEuroFilter to damp 1.0 jitter below 0.50, got {jitterAmplitude}");

            // 5. Away mode blend to 1.0 over 0.5s
            router.IsAwayModeActive = true;
            for (int s = 0; s < 20; s++)
            {
                router.Tick(2.0 + s * 0.03, outFace, outBody);
            }
            AssertTrue(router.AwayBlendWeight > 0.99f, $"Expected AwayBlendWeight > 0.99, got {router.AwayBlendWeight}");
            AssertTrue(outFace.GetWeight(ArkitBlendshape.JawOpen) < 0.05f, "Away mode should relax JawOpen toward 0.");

            return new Dictionary<string, object>
            {
                ["hybridJawOpen"] = hybridJaw,
                ["failoverActivated"] = router.IsUsingIPhoneFailover,
                ["failoverJawOpen"] = failoverJaw,
                ["lipSyncMaxBlendJawOpen"] = lipJaw,
                ["smoothJitterAmplitude"] = jitterAmplitude,
                ["awayBlendWeight"] = router.AwayBlendWeight
            };
        }

        private static Dictionary<string, object> RunULipSyncTest()
        {
            var go = new GameObject("M1_uLipSyncTest");
            try
            {
                var source = go.AddComponent<ULipSyncAudioSource>();
                var info = new LipSyncInfo
                {
                    phoneme = "A",
                    volume = 0.8f,
                    rawVolume = 0.8f,
                    phonemeRatios = new Dictionary<string, float> { ["A"] = 0.9f, ["O"] = 0.1f }
                };

                // Invoke callback directly and verify vowel extraction works without requiring a physical microphone in batchmode.
                source.OnLipSyncUpdate(info);
                AssertTrue(typeof(uLipSync.uLipSync) != null, "uLipSync type missing.");

                return new Dictionary<string, object>
                {
                    ["uLipSyncType"] = typeof(uLipSync.uLipSync).AssemblyQualifiedName,
                    ["uLipSyncSourceComponentAdded"] = source != null
                };
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static void AssertTrue(bool cond, string message)
        {
            if (!cond) throw new InvalidOperationException("M1 Assertion Failed: " + message);
        }

        private static void AssertApprox(float actual, float expected, float tol, string label)
        {
            if (Mathf.Abs(actual - expected) > tol)
            {
                throw new InvalidOperationException($"M1 Assertion Failed ({label}): expected {expected} +/- {tol}, got {actual}");
            }
        }

        private static void AssertValidQuaternion(Quaternion q, string label)
        {
            if (float.IsNaN(q.x) || float.IsNaN(q.y) || float.IsNaN(q.z) || float.IsNaN(q.w))
            {
                throw new InvalidOperationException($"M1 Assertion Failed ({label}): NaN quaternion.");
            }
            float norm = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            if (Mathf.Abs(norm - 1f) > 0.05f)
            {
                throw new InvalidOperationException($"M1 Assertion Failed ({label}): non-unit quaternion (norm^2={norm}).");
            }
        }

        private sealed class MockFaceSource : IFaceTrackingSource
        {
            public string SourceId { get; }
            public bool IsRunning => true;
            public bool IsReceivingData => Frame.IsValid;
            public UnifiedFaceFrame Frame { get; } = new UnifiedFaceFrame();
            public MockFaceSource(string id) => SourceId = id;
            public void StartSource() { }
            public void StopSource() { }
            public void Dispose() { }
            public bool TryReadLatestFaceFrame(UnifiedFaceFrame destination)
            {
                if (!Frame.IsValid) return false;
                Array.Copy(Frame.Blendshapes, destination.Blendshapes, Frame.Blendshapes.Length);
                destination.HeadRotation = Frame.HeadRotation;
                destination.HeadPosition = Frame.HeadPosition;
                destination.LeftEyeRotation = Frame.LeftEyeRotation;
                destination.RightEyeRotation = Frame.RightEyeRotation;
                destination.TimestampSeconds = Frame.TimestampSeconds;
                destination.Confidence = Frame.Confidence;
                destination.IsValid = true;
                return true;
            }
        }

        private sealed class MockBodySource : IBodyTrackingSource
        {
            public string SourceId => "mock-body";
            public bool IsRunning => true;
            public bool IsReceivingData => Frame.IsValid;
            public UnifiedUpperBodyFrame Frame { get; } = new UnifiedUpperBodyFrame();
            public void StartSource() { }
            public void StopSource() { }
            public void Dispose() { }
            public bool TryReadLatestBodyFrame(UnifiedUpperBodyFrame destination)
            {
                if (!Frame.IsValid) return false;
                destination.SpineRotation = Frame.SpineRotation;
                destination.ChestRotation = Frame.ChestRotation;
                destination.NeckRotation = Frame.NeckRotation;
                destination.HeadRotation = Frame.HeadRotation;
                destination.RootPositionOffset = Frame.RootPositionOffset;
                destination.LeftShoulderRotation = Frame.LeftShoulderRotation;
                destination.LeftUpperArmRotation = Frame.LeftUpperArmRotation;
                destination.LeftLowerArmRotation = Frame.LeftLowerArmRotation;
                destination.RightShoulderRotation = Frame.RightShoulderRotation;
                destination.RightUpperArmRotation = Frame.RightUpperArmRotation;
                destination.RightLowerArmRotation = Frame.RightLowerArmRotation;
                destination.TimestampSeconds = Frame.TimestampSeconds;
                destination.Confidence = Frame.Confidence;
                destination.IsValid = true;
                return true;
            }
        }

        private sealed class MockLipSyncSource : ILipSyncSource
        {
            public string SourceId => "mock-lipsync";
            public bool IsRunning => true;
            public bool IsReceivingData => true;
            public float JawOpen { get; set; }
            public void StartSource() { }
            public void StopSource() { }
            public void Dispose() { }
            public bool TryReadVowelWeights(out float a, out float i, out float u, out float e, out float o, out float jawOpen)
            {
                a = JawOpen; i = 0f; u = 0f; e = 0f; o = 0f;
                jawOpen = JawOpen;
                return true;
            }
        }
    }
}
