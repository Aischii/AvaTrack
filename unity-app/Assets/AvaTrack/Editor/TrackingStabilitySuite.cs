using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AvaTrack.Core.Tracking;
using AvaTrack.Tracking.Calibration;
using AvaTrack.Tracking.Fusion;
using AvaTrack.Tracking.Vmc;
using AvaTrack.Tracking.OpenSeeFace;
using AvaTrack.Tracking.MediaPipe;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Random = System.Random;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Tracking stability pass (docs/03 §Stability): rotation-aware 1-Euro, landmark smoothing, dead zone,
    /// hand/arm presence gating with hold-then-ease, frozen-hand fix, recorder round-trip, async readback row
    /// order. Synthetic noise gives pass/fail numbers; real recordings (Tracking card → Record still / Record
    /// moving, saved to Documents/AvaTrack/Recordings or artifacts/tracking-clips) are replayed through the same
    /// pipeline and reported raw vs old vs new.
    /// </summary>
    public static class TrackingStabilitySuite
    {
        private const double Dt = 1.0 / 30.0;
        private static readonly List<string> Passed = new List<string>();
        private static readonly List<string> Failed = new List<string>();

        [MenuItem("AvaTrack/Tracking/Run Tracking Stability Suite")]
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
            string reportPath = VerificationReportPaths.Report("tracking-stability-report.json");
            File.WriteAllText(reportPath, JsonConvert.SerializeObject(new Dictionary<string, object>
            {
                ["timestampUtc"] = DateTime.UtcNow.ToString("o"),
                ["passed"] = Passed,
                ["failed"] = Failed,
                ["details"] = details,
            }, Formatting.Indented));

            if (Failed.Count > 0)
            {
                foreach (string f in Failed) Debug.LogError("[TrackingStabilitySuite] FAIL " + f);
                throw new Exception($"[TrackingStabilitySuite] {Failed.Count} check(s) FAILED. Report: {reportPath}");
            }
            Debug.Log($"[TrackingStabilitySuite] ALL {Passed.Count} CHECKS PASSED. Report written to {reportPath}");
        }

        private static void Run(Dictionary<string, object> details)
        {
            FilterChecks(details);
            DeadZoneChecks();
            StabilizerChecks();
            AssemblerChecks();
            OrientationChecks();
            FaceShapingChecks();
            HandArmChecks();
            VisemeChecks();
            InterpolationChecks();
            TrackingFeelChecks();
            FaceKitChecks();
            VrcftChecks();
            ExpressionChecks();
            Phase4Checks();
            OpenSeeFaceChecks();
            HeadPipelineChecks(details);
            HandPipelineChecks(details);
            RecorderChecks();
            ReadbackChecks();
            ModelChecks();
            ReplayRecordings(details);
        }

        // ---- Orientation: an upright person facing the camera ----------------------------------------

        /// <summary>
        /// MediaPipe world points for an upright person facing the camera (x to the image's right, y down,
        /// z smaller = closer). Their right side is on the image's left. Right arm out sideways, left arm hanging.
        /// </summary>
        private static PoseSample UprightPose()
        {
            var s = new PoseSample { t = 1.0 };
            for (int i = 0; i < 33; i++) s.visibility[i] = 0.99f;
            s.world[0] = new Vector3(0f, -0.55f, -0.10f);   // nose, nearer the camera
            s.world[7] = new Vector3(0.08f, -0.55f, 0f);    // left ear (image right)
            s.world[8] = new Vector3(-0.08f, -0.55f, 0f);   // right ear
            s.world[11] = new Vector3(0.20f, -0.35f, 0f);   // left shoulder
            s.world[12] = new Vector3(-0.20f, -0.35f, 0f);  // right shoulder
            s.world[13] = new Vector3(0.22f, -0.08f, 0f);   // left elbow, hanging
            s.world[15] = new Vector3(0.22f, 0.18f, 0f);    // left wrist
            s.world[14] = new Vector3(-0.47f, -0.35f, 0f);  // right elbow, out to the side
            s.world[16] = new Vector3(-0.74f, -0.35f, 0f);  // right wrist
            s.world[23] = new Vector3(0.12f, 0.05f, 0f);
            s.world[24] = new Vector3(-0.12f, 0.05f, 0f);
            return s;
        }

        private static void OrientationChecks()
        {
            foreach (bool mirror in new[] { true, false })
            {
                var asm = new MediaPipeFrameAssembler { Mirror = mirror, FilterLandmarks = false };
                var body = new UnifiedUpperBodyFrame();
                asm.SolvePose(UprightPose(), body);
                string m = mirror ? "mirrored" : "unmirrored";

                float chestTurn = Vector3.Angle(body.ChestRotation * Vector3.forward, Vector3.forward);
                Check(chestTurn < 10f, $"{m}: upright person facing camera -> chest faces the viewer ({chestTurn:F0} deg off)");

                // Raised arm: the person's right. Mirrored it drives the avatar's left, unmirrored its right.
                Quaternion raised = mirror ? body.LeftUpperArmRotation : body.RightUpperArmRotation;
                Quaternion hanging = mirror ? body.RightUpperArmRotation : body.LeftUpperArmRotation;
                Vector3 hangingRest = mirror ? Vector3.right : Vector3.left;
                float raisedOff = Quaternion.Angle(raised, Quaternion.identity);
                float hangOff = Vector3.Angle(hanging * hangingRest, Vector3.down);
                Check(raisedOff < 10f && hangOff < 15f,
                    $"{m}: arm out sideways stays level and the hanging arm points down ({raisedOff:F0} / {hangOff:F0} deg off)");

                // Face: looking straight at the camera is neutral; turning to one's own left mirrors as expected.
                var face = new UnifiedFaceFrame();
                var straight = new FaceSample { t = 1.0, matrix = MatrixValues(Matrix4x4.TRS(new Vector3(0, 0, -45), Quaternion.identity, Vector3.one)) };
                asm.SolveFace(straight, face);
                float headOff = Quaternion.Angle(face.HeadRotation, Quaternion.identity);
                // MediaPipe face matrices have depth pointing away from the camera; with that, +20 deg about y here is
                // the person turning to their own right (matched to a real log where the old sign was backwards).
                var turned = new FaceSample { t = 1.1, matrix = MatrixValues(Matrix4x4.TRS(new Vector3(0, 0, -45), Quaternion.Euler(0, 20, 0), Vector3.one)) };
                asm.SolveFace(turned, face);
                float yaw = Mathf.DeltaAngle(0f, face.HeadRotation.eulerAngles.y);
                bool yawOk = mirror ? yaw < -15f : yaw > 15f; // avatar +yaw = its right; mirrored = turns like a reflection
                Check(headOff < 1f && yawOk, $"{m}: head neutral when facing camera ({headOff:F1} deg) and turns the right way (yaw {yaw:F0})");

                // Hands: MediaPipe's "Right" is the person's right hand.
                var hands = new HandsSample { t = 1.0 };
                var hand = new HandSample { label = "Right", score = 0.95f };
                for (int f = 0; f < 5; f++)
                {
                    int b = 1 + f * 4;
                    float x = (f - 2) * 0.02f;
                    hand.world[b] = new Vector3(x, -0.03f, 0f);
                    hand.world[b + 1] = new Vector3(x, -0.06f, -0.005f);
                    hand.world[b + 2] = new Vector3(x, -0.08f, -0.01f);
                    hand.world[b + 3] = new Vector3(x, -0.09f, -0.015f);
                }
                hands.hands.Add(hand);
                var handBody = new UnifiedUpperBodyFrame();
                asm.SolveHands(hands, handBody);
                bool sideOk = mirror ? handBody.LeftHand.IsTracked && !handBody.RightHand.IsTracked
                    : handBody.RightHand.IsTracked && !handBody.LeftHand.IsTracked;
                Check(sideOk, $"{m}: the person's right hand drives the avatar's {(mirror ? "left" : "right")} hand");
            }
        }

        private static void FaceShapingChecks()
        {
            Check(FaceShaping.Shape(0.05f, 1f) == 0f && FaceShaping.Shape(1f, 1f) > 0.999f
                  && FaceShaping.Shape(0.3f, 1f) < 0.3f * 0.85f,
                $"webcam expressions: rest reads 0, small values softened ({FaceShaping.Shape(0.3f, 1f):F2} for 0.30), full still 100%");
            Check(Mathf.Abs(FaceShaping.Shape(1f, 0.6f) - 0.6f) < 1e-4f, "face strength scales expressions");

            // Quick calibration records the resting face as zero.
            var cal = new AvaTrack.Tracking.Calibration.CalibrationController();
            var rest = new UnifiedFaceFrame { IsValid = true };
            rest.Blendshapes[(int)ArkitBlendshape.EyeBlinkLeft] = 0.35f;
            cal.BeginQuickCalibration(0.0, 1f);
            for (int i = 0; i <= 40; i++) cal.SampleQuickCalibration(rest, null, i * 0.03);
            var live = new UnifiedFaceFrame { IsValid = true };
            live.Blendshapes[(int)ArkitBlendshape.EyeBlinkLeft] = 0.35f;
            cal.ApplyCalibration(live, null);
            float atRest = live.Blendshapes[(int)ArkitBlendshape.EyeBlinkLeft];
            live.Blendshapes[(int)ArkitBlendshape.EyeBlinkLeft] = 1f;
            cal.ApplyCalibration(live, null);
            Check(atRest < 0.01f && live.Blendshapes[(int)ArkitBlendshape.EyeBlinkLeft] > 0.99f,
                $"quick calibration zeroes a resting squint ({atRest:F2}) and keeps a full blink");
        }

        /// <summary>Elbows out of frame, right hand raised beside the face: the arm comes from the hand.</summary>
        /// <summary>15 fps camera, 120 fps app: the head steps 6 deg per camera frame; output should glide.</summary>
        private static Vector3[] EyePoints(float irisDx, float irisDy, float rightWidth = 0.06f, float leftWidth = 0.06f)
        {
            var k = new Vector3[FaceKit.KeyIndices.Length];
            // Unmirrored image: the person's right eye sits on the image left.
            float rc = 0.42f, lc = 0.58f, y = 0.40f;
            k[FaceKit.ROuter] = new Vector3(rc - rightWidth / 2, y, 0); k[FaceKit.RInner] = new Vector3(rc + rightWidth / 2, y, 0);
            k[FaceKit.RUpper] = new Vector3(rc, y - 0.01f, 0); k[FaceKit.RLower] = new Vector3(rc, y + 0.01f, 0);
            k[FaceKit.RIris] = new Vector3(rc + irisDx * rightWidth / 2, y + irisDy * rightWidth / 2, 0);
            k[FaceKit.LInner] = new Vector3(lc - leftWidth / 2, y, 0); k[FaceKit.LOuter] = new Vector3(lc + leftWidth / 2, y, 0);
            k[FaceKit.LUpper] = new Vector3(lc, y - 0.01f, 0); k[FaceKit.LLower] = new Vector3(lc, y + 0.01f, 0);
            k[FaceKit.LIris] = new Vector3(lc + irisDx * leftWidth / 2, y + irisDy * leftWidth / 2, 0);
            k[FaceKit.Nose] = new Vector3(0.5f, 0.47f, -0.05f); k[FaceKit.Chin] = new Vector3(0.5f, 0.6f, 0); k[FaceKit.Forehead] = new Vector3(0.5f, 0.28f, 0);
            return k;
        }

        private sealed class FakeMic : ILipSyncSource
        {
            public float A, I, U, E, O, Jaw;
            public string SourceId => "fake-mic";
            public bool IsRunning => true;
            public bool IsReceivingData => true;
            public void StartSource() { }
            public void StopSource() { }
            public void Dispose() { }
            public bool TryReadVowelWeights(out float a, out float i, out float u, out float e, out float o, out float jaw)
            { a = A; i = I; u = U; e = E; o = O; jaw = Jaw; return true; }
        }

        private static void ExpressionChecks()
        {
            // Capture: a smile that only reaches 0.6 on this face becomes the smile maximum.
            var cap = new ExpressionCapture();
            cap.Begin(0.0);
            var f = new UnifiedFaceFrame { IsValid = true };
            double t = 0;
            int guard = 0;
            while (cap.IsRunning && guard++ < 5000)
            {
                Array.Clear(f.Blendshapes, 0, f.Blendshapes.Length);
                if (cap.CurrentPose.Name == "Smile") { f.SetWeight(ArkitBlendshape.MouthSmileLeft, 0.6f); f.SetWeight(ArkitBlendshape.MouthSmileRight, 0.58f); }
                if (cap.CurrentPose.Name == "Eyes closed") { f.SetWeight(ArkitBlendshape.EyeBlinkLeft, 0.7f); }
                if (cap.CurrentPose.Name == "Neutral") f.SetWeight(ArkitBlendshape.JawOpen, 0.9f); // ignored: neutral never sets a peak
                cap.Feed(f, t);
                t += 1.0 / 30.0;
            }
            float total = ExpressionCapture.Poses.Length * (ExpressionCapture.ReadySeconds + ExpressionCapture.RecordSeconds);
            Check(cap.IsDone && Mathf.Abs(cap.Peaks[(int)ArkitBlendshape.MouthSmileLeft] - 0.6f) < 0.01f
                  && Mathf.Abs(cap.Peaks[(int)ArkitBlendshape.EyeBlinkLeft] - 0.7f) < 0.01f && cap.Peaks[(int)ArkitBlendshape.JawOpen] < 0.01f
                  && Mathf.Abs((float)t - total) < 0.6f,
                $"expression capture: smile {cap.Peaks[(int)ArkitBlendshape.MouthSmileLeft]:F2} blink {cap.Peaks[(int)ArkitBlendshape.EyeBlinkLeft]:F2} jaw {cap.Peaks[(int)ArkitBlendshape.JawOpen]:F2} done {cap.IsDone}; {ExpressionCapture.Poses.Length} poses in {t:F1} s learn the smile (0.60) and blink (0.70) peaks; neutral adds none");

            var data = new CalibrationData();
            data.ObservedFaceMin[(int)ArkitBlendshape.MouthSmileLeft] = 0.05f;
            ExpressionCapture.ApplyPeaks(cap.Peaks, data);
            var cal = new CalibrationController();
            ExpressionCapture.ApplyPeaks(cap.Peaks, cal.Data);
            cal.Data.HasFaceCalibration = true;
            var probe = new UnifiedFaceFrame { IsValid = true };
            probe.SetWeight(ArkitBlendshape.MouthSmileLeft, 0.6f);
            probe.SetWeight(ArkitBlendshape.JawOpen, 0.5f);
            cal.ApplyCalibration(probe, null);
            float[] round = ExpressionCapture.Deserialize(ExpressionCapture.Serialize(cap.Peaks));
            Check(Mathf.Approximately(data.ObservedFaceMax[(int)ArkitBlendshape.MouthSmileLeft], cap.Peaks[(int)ArkitBlendshape.MouthSmileLeft])
                  && data.ObservedFaceMax[(int)ArkitBlendshape.JawOpen] == 1f
                  && probe.GetWeight(ArkitBlendshape.MouthSmileLeft) > 0.98f && Mathf.Approximately(probe.GetWeight(ArkitBlendshape.JawOpen), 0.5f)
                  && round != null && Mathf.Abs(round[(int)ArkitBlendshape.MouthSmileLeft] - cap.Peaks[(int)ArkitBlendshape.MouthSmileLeft]) < 0.001f,
                "captured peaks: your full smile now reads 1.0; uncaptured channels keep 0–1; saved and loaded");

            // Vowel blend: mic says "O" while the camera jaw is half open.
            var face = new UnifiedFaceFrame { IsValid = true };
            face.SetWeight(ArkitBlendshape.JawOpen, 0.5f);
            TrackingFusionRouter.ApplyVowelBlend(face, 0f, 0f, 0f, 0f, 0.8f, 0.4f);
            var silent = new UnifiedFaceFrame { IsValid = true };
            silent.SetWeight(ArkitBlendshape.JawOpen, 0.5f);
            TrackingFusionRouter.ApplyVowelBlend(silent, 0f, 0f, 0f, 0f, 0.01f, 0f);
            Check(face.GetWeight(ArkitBlendshape.MouthFunnel) > 0.7f && Mathf.Abs(face.GetWeight(ArkitBlendshape.JawOpen) - 0.35f) < 0.02f
                  && face.GetWeight(ArkitBlendshape.MouthPucker) < 0.01f && Mathf.Approximately(silent.GetWeight(ArkitBlendshape.JawOpen), 0.5f),
                "mic lip sync: the mic picks the O shape, the camera jaw sets the opening; silence leaves the camera mouth");

            // Face lost while talking: the mic keeps the mouth moving.
            var src = new ReplaySource();
            var mic = new FakeMic();
            var router = new TrackingFusionRouter(src, null, null, mic) { ActiveMode = TrackingSourceMode.WebcamOnly, LipSyncMode = LipSyncBlendMode.VowelBlend };
            var live = new UnifiedFaceFrame { IsValid = true, TimestampSeconds = 1.0 };
            src.SetFace(live);
            var outFace = new UnifiedFaceFrame();
            router.Tick(1.0, outFace, null);
            src.SetFace(new UnifiedFaceFrame { IsValid = false });
            mic.A = 0.8f; mic.Jaw = 0.8f;
            bool moved = false;
            for (int i = 1; i <= 10; i++)
            {
                router.Tick(1.0 + i / 30.0, outFace, null);
                if (outFace.GetWeight(ArkitBlendshape.JawOpen) > 0.2f) moved = true;
            }
            Check(moved, "mic lip sync: with the face lost, talking still opens the mouth");
        }

        /// <summary>Builds one OpenSeeFace packet (layout as facetracker.py sends it).</summary>
        private static byte[] OsfPacket(float openR, float openL, Quaternion q, float mouthOpen, float cornerL, float pupilShiftX)
        {
            var b = new List<byte>();
            void Fl(float v) => b.AddRange(BitConverter.GetBytes(v));
            b.AddRange(BitConverter.GetBytes(0.0)); b.AddRange(BitConverter.GetBytes(0));
            Fl(640); Fl(480); Fl(openR); Fl(openL); b.Add(1); Fl(10f);
            Fl(q.x); Fl(q.y); Fl(q.z); Fl(q.w); Fl(0); Fl(0); Fl(0); Fl(0); Fl(0); Fl(0);
            for (int i = 0; i < 68; i++) Fl(1f);
            var pts = new Vector2[68];
            pts[36] = new Vector2(200, 200); pts[39] = new Vector2(240, 200); pts[37] = pts[38] = new Vector2(220, 195); pts[40] = pts[41] = new Vector2(220, 205);
            pts[42] = new Vector2(300, 200); pts[45] = new Vector2(340, 200); pts[43] = pts[44] = new Vector2(320, 195); pts[46] = pts[47] = new Vector2(320, 205);
            pts[66] = new Vector2(220 + pupilShiftX, 200); pts[67] = new Vector2(320 + pupilShiftX, 200);
            foreach (Vector2 p in pts) { Fl(p.x); Fl(p.y); }
            for (int i = 0; i < 210; i++) Fl(0);
            float[] f = new float[14]; f[8] = cornerL; f[10] = cornerL; f[12] = mouthOpen;
            foreach (float v in f) Fl(v);
            return b.ToArray();
        }

        private static void OpenSeeFaceChecks()
        {
            var face = new UnifiedFaceFrame();
            bool have = false; Quaternion neutral = Quaternion.identity;
            Quaternion start = new Quaternion(0.65f, 0.72f, 0.22f, 0.09f).normalized; // a real resting pose from facetracker
            byte[] p0 = OsfPacket(1f, 1f, start, 0f, 0f, 0f);
            Check(p0.Length == OpenSeeFaceSource.PacketSize, $"OpenSeeFace packet size {p0.Length} = {OpenSeeFaceSource.PacketSize}");
            for (int i = 0; i < 20; i++) OpenSeeFaceSource.Parse(p0, 0, face, false, ref have, ref neutral, 1.0); // settles
            float rest = Quaternion.Angle(face.HeadRotation, Quaternion.identity);
            Quaternion turned = start * Quaternion.Euler(0f, 0f, 20f);
            byte[] p1 = OsfPacket(0.05f, 1f, turned, 0.5f, 0.6f, 12f);
            OpenSeeFaceSource.Parse(p1, 0, face, false, ref have, ref neutral, 1.1);
            float turn = Quaternion.Angle(face.HeadRotation, Quaternion.identity);
            Check(face.IsValid && rest < 0.5f && Mathf.Abs(turn - 20f) < 1f
                  && face.GetWeight(ArkitBlendshape.EyeBlinkRight) > 0.95f && face.GetWeight(ArkitBlendshape.EyeBlinkLeft) < 0.05f
                  && face.GetWeight(ArkitBlendshape.JawOpen) > 0.6f && face.GetWeight(ArkitBlendshape.MouthSmileLeft) > 0.6f
                  && face.GetWeight(ArkitBlendshape.EyeLookInLeft) + face.GetWeight(ArkitBlendshape.EyeLookOutLeft) > 0.5f,
                $"OpenSeeFace: first frame is straight ahead ({rest:F1}°), a 20° turn reads {turn:F1}°, one-eye blink, open mouth, smile, gaze");
            Check(OpenSeeFaceSource.Available, "OpenSeeFace facetracker.exe is present (ThirdParty in the editor)");
        }

        private static void Phase4Checks()
        {
            // VMC: a bundle with ARKit + VRM preset blendshapes, Apply, and head/neck/arm bones.
            var vmc = new VmcReceiver(0);
            Quaternion headQ = Quaternion.Euler(0f, 20f, 0f), neckQ = Quaternion.Euler(10f, 0f, 0f), armQ = Quaternion.Euler(0f, 0f, 60f);
            byte[] Bone(string n, Quaternion q) => Osc.Message("/VMC/Ext/Bone/Pos", n, 0f, 0f, 0f, q.x, q.y, q.z, q.w);
            byte[] packet = Osc.Bundle(
                Osc.Message("/VMC/Ext/Blend/Val", "jawOpen", 0.7f),
                Osc.Message("/VMC/Ext/Blend/Val", "Blink_L", 0.9f),
                Osc.Message("/VMC/Ext/Blend/Val", "Joy", 0.5f),
                Osc.Message("/VMC/Ext/Blend/Apply"),
                Bone("Neck", neckQ), Bone("Head", headQ), Bone("LeftUpperArm", armQ), Bone("Spine", Quaternion.identity));
            typeof(VmcReceiver).GetField("_running", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(vmc, true);
            vmc.Feed(packet, packet.Length);
            var vf = new UnifiedFaceFrame();
            var vb = new UnifiedUpperBodyFrame();
            bool gotF = vmc.TryReadLatestFaceFrame(vf), gotB = vmc.TryReadLatestBodyFrame(vb);
            Check(gotF && gotB && Mathf.Approximately(vf.GetWeight(ArkitBlendshape.JawOpen), 0.7f) && Mathf.Approximately(vf.GetWeight(ArkitBlendshape.EyeBlinkLeft), 0.9f)
                  && Mathf.Abs(vf.GetWeight(ArkitBlendshape.MouthSmileLeft) - 0.5f) < 0.01f
                  && Quaternion.Angle(vf.HeadRotation, neckQ * headQ) < 0.5f && Quaternion.Angle(vb.LeftUpperArmRotation, armQ) < 0.5f,
                $"VMC receive: ARKit and VRM preset blendshapes, head (neck+head) and arm bones from one OSC bundle (jaw {vf.GetWeight(ArkitBlendshape.JawOpen):F2})");

            var router = new TrackingFusionRouter(null, null, null, null) { ActiveMode = TrackingSourceMode.Hybrid, VmcFace = vmc, VmcBody = vmc };
            var of = new UnifiedFaceFrame(); var ob = new UnifiedUpperBodyFrame();
            router.Tick(1.0, of, ob);
            Check(router.UsingVmcFace && router.UsingVmcBody && router.ActiveFaceSource == "VMC", "VMC drives face and body in Auto");
            vmc.Dispose();

            // Auto re-zero: after sitting 15 s turned 15 degrees, the neutral has moved most of the way there.
            var cal = new CalibrationController();
            cal.Data.HasBodyCalibration = true;
            Quaternion lean = Quaternion.Euler(0f, 15f, 0f);
            for (int i = 0; i < 30 * 4; i++) cal.AutoRezero(Quaternion.Euler(0f, (i % 2) * 20f, 0f), 1f / 30f); // moving: nothing
            bool movingKept = Quaternion.Angle(cal.Data.NeutralHeadRotation, Quaternion.identity) < 0.1f;
            for (int i = 0; i < 30 * 15; i++) cal.AutoRezero(lean, 1f / 30f);
            float left = Quaternion.Angle(cal.Data.NeutralHeadRotation, lean);
            Check(movingKept && left < 5f, $"auto re-zero: moving keeps the neutral; resting 15 s in a new pose moves it there ({left:F1} degrees left)");

            // Camera diagnostics.
            var ok = CameraDiagnostics.Warnings("Brio 100", 0.45f, 30f, 30, 10);
            var bad = CameraDiagnostics.Warnings("OBS Virtual Camera", 0.01f, 10f, 30, 10);
            var ir = CameraDiagnostics.Warnings("Integrated IR Camera", 0.3f, 30f, 30, 10);
            var dark = CameraDiagnostics.Warnings("USB Camera", 0.1f, 30f, 30, 2);
            Check(ok.Count == 0 && bad.Count == 3 && ir.Count == 1 && dark.Count == 1,
                $"camera warnings: none for a good webcam; virtual + covered + slow ({bad.Count}); IR ({ir.Count}); dark ({dark.Count})");
        }

        private static void VrcftChecks()
        {
            var face = new UnifiedFaceFrame();
            face.SetWeight(ArkitBlendshape.JawOpen, 0.6f);
            face.SetWeight(ArkitBlendshape.EyeBlinkLeft, 1f);
            face.SetWeight(ArkitBlendshape.EyeLookInLeft, 0.5f);
            face.SetWeight(ArkitBlendshape.MouthSmileLeft, 0.8f);
            face.SetWeight(ArkitBlendshape.MouthLeft, 0.4f);
            var v = new Dictionary<string, float>();
            AvaTrack.Core.Avatars.UnifiedExpressions.Compute(face, v);
            Check(Mathf.Approximately(v["JawOpen"], 0.6f) && Mathf.Approximately(v["EyeClosedLeft"], 1f) && Mathf.Approximately(v["EyeLidLeft"], 0f)
                  && Mathf.Approximately(v["EyeLidRight"], 0.75f) && Mathf.Approximately(v["EyeLeftX"], 0.5f)
                  && Mathf.Approximately(v["MouthCornerPullLeft"], 0.8f) && Mathf.Approximately(v["MouthX"], -0.4f),
                "ARKit → Unified Expressions: jaw, closed eye lid 0 / open 0.75, gaze X, corner pull, mouth X");
            Check(AvaTrack.Core.Avatars.UnifiedExpressions.ParameterKey("FT/v2/JawOpen") == "JawOpen"
                  && AvaTrack.Core.Avatars.UnifiedExpressions.ParameterKey("OSCm/Proxy/FT/v2/EyeLidLeft") == "EyeLidLeft"
                  && AvaTrack.Core.Avatars.UnifiedExpressions.ParameterKey("GestureLeft") == null,
                "VRCFT parameter names resolve with any prefix up to v2/");
            Check(AvaTrack.Core.Avatars.UnifiedExpressions.BinaryBit(0.8f, 4, 4) && !AvaTrack.Core.Avatars.UnifiedExpressions.BinaryBit(0.8f, 1, 4)
                  && AvaTrack.Core.Avatars.UnifiedExpressions.BinaryBit(0.8f, 8, 4),
                "binary parameters: 0.8 in 4 bits = 12 = bits 4 and 8");

            // A synthetic avatar: FX animator with float + binary FT/v2 params, and a face mesh with UE shapes.
            var root = new GameObject("VrcftTest");
            try
            {
                var controller = new UnityEditor.Animations.AnimatorController();
                controller.AddLayer("Base");
                controller.AddParameter("FT/v2/JawOpen", AnimatorControllerParameterType.Float);
                controller.AddParameter("FT/v2/EyeLidLeft", AnimatorControllerParameterType.Float);
                foreach (int b in new[] { 1, 2, 4, 8 }) controller.AddParameter("FT/v2/MouthSmileLeft" + b, AnimatorControllerParameterType.Bool);
                controller.AddParameter("FT/v2/MouthXNegative", AnimatorControllerParameterType.Bool);
                controller.AddParameter("FT/v2/MouthX1", AnimatorControllerParameterType.Bool);
                controller.AddParameter("EyeTrackingActive", AnimatorControllerParameterType.Bool);
                var animator = root.AddComponent<Animator>();
                animator.runtimeAnimatorController = controller;
                animator.Rebind();
                var driver = new AvaTrack.Avatars.VrcftDriver();
                driver.Bind(root, animator);
                driver.Apply(face);
                Check(driver.UsesParameters && Mathf.Approximately(animator.GetFloat("FT/v2/JawOpen"), 0.6f)
                      && Mathf.Approximately(animator.GetFloat("FT/v2/EyeLidLeft"), 0f)
                      && animator.GetBool("FT/v2/MouthSmileLeft4") && animator.GetBool("FT/v2/MouthSmileLeft8") && !animator.GetBool("FT/v2/MouthSmileLeft1")
                      && animator.GetBool("FT/v2/MouthXNegative") && animator.GetBool("EyeTrackingActive"),
                    $"VRCFT mode sets the avatar's FT/v2 float and binary parameters ({driver.ParameterCount} found)");

                var meshGo = new GameObject("Body");
                meshGo.transform.SetParent(root.transform);
                var smr = meshGo.AddComponent<SkinnedMeshRenderer>();
                var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
                foreach (string n in new[] { "JawOpen", "EyeClosedLeft", "MouthCornerPullLeft", "MouthUpperLeft" })
                    mesh.AddBlendShapeFrame(n, 100f, new Vector3[3], null, null);
                smr.sharedMesh = mesh;
                var shapes = new AvaTrack.Avatars.VrcftDriver();
                shapes.Bind(root, null);
                shapes.Apply(face);
                Check(!shapes.UsesParameters && shapes.ShapeCount == 4 && Mathf.Approximately(smr.GetBlendShapeWeight(1), 100f)
                      && Mathf.Approximately(smr.GetBlendShapeWeight(2), 80f) && Mathf.Approximately(smr.GetBlendShapeWeight(3), 40f),
                    "without VRCFT parameters, Unified Expressions blendshapes are written directly");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static void FaceKitChecks()
        {
            float W(float[] w, ArkitBlendshape s) => w[(int)s];

            // Iris toward the image right (the person's left): left eye looks out, right eye looks in.
            var w = new float[(int)ArkitBlendshape.Count];
            FaceKit.ApplyGaze(EyePoints(0.35f, 0f), w);
            Check(W(w, ArkitBlendshape.EyeLookOutLeft) > 0.3f && W(w, ArkitBlendshape.EyeLookInRight) > 0.3f
                  && W(w, ArkitBlendshape.EyeLookInLeft) < 0.01f && W(w, ArkitBlendshape.EyeLookOutRight) < 0.01f,
                "iris gaze: looking to the person's left drives LookOutLeft and LookInRight");
            w = new float[(int)ArkitBlendshape.Count];
            FaceKit.ApplyGaze(EyePoints(0f, 0.3f), w);
            bool down = W(w, ArkitBlendshape.EyeLookDownLeft) > 0.3f && W(w, ArkitBlendshape.EyeLookUpLeft) < 0.01f;
            w = new float[(int)ArkitBlendshape.Count];
            w[(int)ArkitBlendshape.EyeBlinkLeft] = 0.9f; w[(int)ArkitBlendshape.EyeLookOutLeft] = 0.05f;
            FaceKit.ApplyGaze(EyePoints(0.35f, 0f), w);
            Check(down && Mathf.Approximately(W(w, ArkitBlendshape.EyeLookOutLeft), 0.05f),
                "iris gaze: iris low looks down; a closing eye keeps the model's look value");

            // Blink stabilizer: the right eye is foreshortened (head turned), so it copies the left.
            w = new float[(int)ArkitBlendshape.Count];
            w[(int)ArkitBlendshape.EyeBlinkRight] = 0.8f; w[(int)ArkitBlendshape.EyeBlinkLeft] = 0.1f;
            FaceKit.StabilizeBlink(EyePoints(0f, 0f, 0.025f, 0.06f), w);
            bool copied = Mathf.Approximately(W(w, ArkitBlendshape.EyeBlinkRight), 0.1f);
            w[(int)ArkitBlendshape.EyeBlinkRight] = 0.8f;
            FaceKit.StabilizeBlink(EyePoints(0f, 0f), w);
            Check(copied && Mathf.Approximately(W(w, ArkitBlendshape.EyeBlinkRight), 0.8f),
                "blink stabilizer: a far-turned eye copies the near eye; a frontal face is left alone");

            w = new float[(int)ArkitBlendshape.Count];
            w[(int)ArkitBlendshape.EyeBlinkLeft] = 0.3f; w[(int)ArkitBlendshape.EyeBlinkRight] = 0.4f;
            FaceKit.MatchEyes(w);
            bool matched = Mathf.Approximately(W(w, ArkitBlendshape.EyeBlinkLeft), 0.35f) && Mathf.Approximately(W(w, ArkitBlendshape.EyeBlinkRight), 0.35f);
            w[(int)ArkitBlendshape.EyeBlinkLeft] = 0f; w[(int)ArkitBlendshape.EyeBlinkRight] = 0.9f;
            FaceKit.MatchEyes(w);
            Check(matched && Mathf.Approximately(W(w, ArkitBlendshape.EyeBlinkRight), 0.9f), "match both eyes: near-equal blinks merge, a real wink stays");
            Check(FaceKit.EyeOpenCorrection(0.08f) == 0f && FaceKit.EyeOpenCorrection(0.62f) == 1f && Mathf.Abs(FaceKit.EyeOpenCorrection(0.35f) - 0.5f) < 0.01f,
                "eye-open correction: under 0.1 is open, 0.6+ is fully closed");

            // Head guard: a one-frame 20° spike the face points don't show is mostly rejected; a real turn passes.
            var guard = new FaceKit.HeadGuard();
            Quaternion g0 = Quaternion.identity;
            guard.Filter(Quaternion.identity, true, g0);
            Quaternion spike = guard.Filter(Quaternion.Euler(0f, 20f, 0f), true, g0);
            var guard2 = new FaceKit.HeadGuard();
            guard2.Filter(Quaternion.identity, true, g0);
            Quaternion turn = guard2.Filter(Quaternion.Euler(0f, 8f, 0f), true, Quaternion.Euler(0f, 7f, 0f));
            var guard3 = new FaceKit.HeadGuard();
            guard3.Filter(Quaternion.identity, true, g0);
            Quaternion nod = guard3.Filter(Quaternion.Euler(10f, 0f, 0f), true, Quaternion.Euler(0.5f, 0f, 0f));
            Check(Quaternion.Angle(Quaternion.identity, spike) < 5f && Quaternion.Angle(turn, Quaternion.Euler(0f, 8f, 0f)) < 0.01f
                  && Quaternion.Angle(nod, Quaternion.Euler(10f, 0f, 0f)) < 0.01f,
                $"head cross-check: a 20° one-frame spike is damped ({Quaternion.Angle(Quaternion.identity, spike):F1}°); turns and nods the 2D points barely show pass");
            Vector3[] tilted = EyePoints(0f, 0f);
            tilted[FaceKit.Chin] += new Vector3(0.04f, 0f, 0f);
            bool built = FaceKit.GeometricHead(EyePoints(0f, 0f), 4f / 3f, out Quaternion gh);
            FaceKit.GeometricHead(tilted, 4f / 3f, out Quaternion gt);
            Check(built && Quaternion.Angle(gh, gt) > 3f, $"geometric head follows the face points (tilt {Quaternion.Angle(gh, gt):F1}°)");

            // Source cross-fade.
            var a = new UnifiedFaceFrame(); var b = new UnifiedFaceFrame();
            a.Blendshapes[(int)ArkitBlendshape.JawOpen] = 1f; a.HeadRotation = Quaternion.Euler(0f, 30f, 0f);
            TrackingFusionRouter.BlendFace(a, b, 0.5f);
            Check(Mathf.Approximately(b.Blendshapes[(int)ArkitBlendshape.JawOpen], 0.5f) && Mathf.Abs(Quaternion.Angle(b.HeadRotation, Quaternion.identity) - 15f) < 0.1f,
                "Auto source cross-fade blends face and head halfway at t=0.5");

            // Recorder keeps face points.
            string tmp = Path.Combine(Path.GetTempPath(), "avt-facekit.avtrec");
            using (var rec = new LandmarkRecorder(tmp, 10f))
            {
                rec.Add(new FaceSample { t = 1.0, points = EyePoints(0.2f, 0f), matrix = null });
            }
            var loaded = LandmarkRecorder.Load(tmp);
            Check(loaded.Any(e => e.Face != null && e.Face.points != null && Mathf.Abs(e.Face.points[FaceKit.LIris].x - EyePoints(0.2f, 0f)[FaceKit.LIris].x) < 1e-4f),
                "recordings keep the face points for replay");
        }

        private static void TrackingFeelChecks()
        {
            // Smoothest is calmer than Slow.
            var slow = OneEuroFilter.FromResponsiveness(ResponsivenessPreset.Slow);
            var smoothest = OneEuroFilter.FromResponsiveness(ResponsivenessPreset.Smoothest);
            Check(smoothest.minCutoff < slow.minCutoff && smoothest.beta < slow.beta, "Smoothest smoothing level is calmer than Slow");

            // Fingertip gating.
            Check(HandSample.TipOutside(0.99f, 0.5f) && HandSample.TipOutside(0.5f, 0.005f) && !HandSample.TipOutside(0.5f, 0.5f),
                "fingertips at the frame edge count as cut off");
            var frame = new HandPoseFrame();
            for (int i = 0; i < frame.FingerRotations.Length; i++) frame.FingerRotations[i] = Quaternion.Euler(70f, 0f, 0f);
            frame.WristRotation = Quaternion.Euler(0f, 40f, 0f);
            MediaPipeFrameAssembler.RelaxFingers(frame);
            Check(frame.FingerRotations.All(q => Quaternion.Angle(q, Quaternion.identity) < 0.01f)
                  && Quaternion.Angle(frame.WristRotation, Quaternion.Euler(0f, 40f, 0f)) < 0.01f,
                "a cut-off hand relaxes its fingers but keeps the wrist");

            // Hand over face.
            var asm = new MediaPipeFrameAssembler();
            var hands = new HandsSample { t = 5.0 };
            var h = new HandSample { label = "Left", score = 1f, middleImage = new Vector3(0.5f, 0.4f, 0f), wristImage = new Vector3(0.5f, 0.5f, 0f) };
            for (int i = 0; i < 21; i++) h.world[i] = new Vector3(0f, -0.01f * i, 0f);
            for (int f = 0; f < 5; f++) { h.world[1 + f * 4] = new Vector3(f * 0.02f - 0.04f, -0.03f, 0f); for (int k = 1; k < 4; k++) h.world[1 + f * 4 + k] = h.world[1 + f * 4] + new Vector3(0f, -0.02f * k, 0f); }
            hands.hands.Add(h);
            asm.SolveHands(hands, new UnifiedUpperBodyFrame());
            Rect face = Rect.MinMaxRect(0.4f, 0.3f, 0.6f, 0.55f);
            Check(asm.HandOverFace(face, 5.1) && !asm.HandOverFace(face, 6.0) && !asm.HandOverFace(Rect.MinMaxRect(0f, 0f, 0.2f, 0.2f), 5.1),
                "a recent hand inside the face box holds the face; old or distant hands don't");

            // Tracker modes.
            int skip = 0;
            bool fluid = MediaPipeTrackingSource.ShouldRun(TrackerMode.Fluid, 1.010, 1.0, -1, ref skip, out bool fluidHands);
            skip = 0;
            bool ecoTooSoon = MediaPipeTrackingSource.ShouldRun(TrackerMode.Eco, 1.030, 1.0, -1, ref skip, out _);
            int ran = 0, handRuns = 0;
            skip = 0;
            for (int i = 0; i < 9; i++)
            {
                if (MediaPipeTrackingSource.ShouldRun(TrackerMode.Eco, 10.0 + i * 0.06, 10.0 + (i - 1) * 0.06, -1, ref skip, out bool hr)) { ran++; if (hr) handRuns++; }
            }
            skip = 0;
            MediaPipeTrackingSource.ShouldRun(TrackerMode.Eco, 20.0, 19.9, 19.95, ref skip, out bool handsVisible);
            Check(fluid && fluidHands && !ecoTooSoon && ran == 9 && handRuns == 3 && handsVisible,
                $"tracker modes: Fluid runs every frame; Eco caps at 20/s and searches for absent hands every third frame ({handRuns}/9)");
        }

        private static void InterpolationChecks()
        {
            var interp = new FrameInterpolator();
            var frame = new UnifiedFaceFrame { IsValid = true };
            const double cam = 1.0 / 15.0, app = 1.0 / 120.0;
            float maxStep = 0f, prevYaw = 0f, lagAtNext = 0f;
            int ticks = 0;
            for (double t = 0; t < 2.0; t += app, ticks++)
            {
                int sample = (int)(t / cam);
                float target = sample * 6f;
                frame.HeadRotation = Quaternion.Euler(0f, target, 0f);
                interp.Face(frame, sample * cam, t);
                float yaw = frame.HeadRotation.eulerAngles.y;
                if (ticks > 30) maxStep = Mathf.Max(maxStep, Mathf.Abs(Mathf.DeltaAngle(prevYaw, yaw)));
                // Just before the next sample arrives, the output should have caught up with the current one.
                if (t > 1.0 && ((t + app) / cam) % 1.0 < app / cam) lagAtNext = Mathf.Max(lagAtNext, Mathf.Abs(Mathf.DeltaAngle(yaw, target)));
                prevYaw = yaw;
            }
            Check(maxStep < 6f * 0.3f, $"output glides between 15 fps samples (largest step per app frame {maxStep:F2} deg, camera step 6 deg)");
            Check(lagAtNext < 1.0f, $"and catches up within one camera frame ({lagAtNext:F2} deg behind when the next sample lands)");
        }

        private static void VisemeChecks()
        {
            UnifiedFaceFrame F(params (ArkitBlendshape s, float v)[] w)
            {
                var f = new UnifiedFaceFrame { IsValid = true };
                foreach (var (sh, v) in w) f.Blendshapes[(int)sh] = v;
                return f;
            }
            float Sum(AvaTrack.Core.Avatars.VrmExpressionWeights w) => w.Aa + w.Ih + w.Ou + w.Ee + w.Oh;

            var open = AvaTrack.Core.Avatars.ArkitToVrmExpression.Synthesize(F((ArkitBlendshape.JawOpen, 1f)));
            Check(open.Aa > 0.95f && Sum(open) < 1.01f && open.Surprised < 0.05f,
                $"open jaw is A only, not surprise (A {open.Aa:F2}, total {Sum(open):F2}, surprised {open.Surprised:F2})");
            var talk = AvaTrack.Core.Avatars.ArkitToVrmExpression.Synthesize(F((ArkitBlendshape.JawOpen, 0.4f),
                (ArkitBlendshape.MouthStretchLeft, 0.5f), (ArkitBlendshape.MouthStretchRight, 0.5f), (ArkitBlendshape.MouthFunnel, 0.3f)));
            Check(Sum(talk) <= 0.41f && Sum(talk) > 0.3f, $"mixed mouth shapes share one total ({Sum(talk):F2} for jaw 0.40)");
            var pout = AvaTrack.Core.Avatars.ArkitToVrmExpression.Synthesize(F((ArkitBlendshape.MouthPucker, 0.8f)));
            Check(pout.Ou > pout.Aa && pout.Ou > 0.5f, $"pursed lips read as U ({pout.Ou:F2})");
        }

        private static void HandArmChecks()
        {
            var asm = new MediaPipeFrameAssembler { Mirror = true, FilterLandmarks = false, ImageAspect = 4f / 3f, DistanceToCameraCm = 80f };
            PoseSample pose = UprightPose();
            pose.world[11] = new Vector3(0.165f, -0.35f, 0f);
            pose.world[12] = new Vector3(-0.165f, -0.35f, 0f);
            pose.image = new Vector3[33];
            pose.image[11] = new Vector3(0.62f, 0.75f, 0f);
            pose.image[12] = new Vector3(0.38f, 0.75f, 0f);
            for (int i = 13; i <= 16; i++) pose.visibility[i] = 0.05f; // elbows and wrists out of view
            var body = new UnifiedUpperBodyFrame();
            asm.SolvePose(pose, body);

            var hands = new HandsSample { t = 1.0 };
            var hand = new HandSample { label = "Right", score = 0.95f, wristImage = new Vector3(0.30f, 0.45f, 0f), middleImage = new Vector3(0.30f, 0.33f, 0f) };
            for (int f = 0; f < 5; f++)
            {
                int b = 1 + f * 4;
                float x = (f - 2) * 0.02f;
                for (int j = 0; j < 4; j++) hand.world[b + j] = new Vector3(x, -0.03f - j * 0.025f, 0f);
            }
            hand.world[9] = new Vector3(0f, -0.09f, 0f);
            hands.hands.Add(hand);
            asm.SolveHands(hands, body);

            HandPoseFrame h = body.LeftHand;
            Vector3 upperDir = h.ArmUpper * Vector3.left;
            Vector3 lowerDir = h.ArmLower * upperDir;
            Check(h.HasArm && lowerDir.y > 0.5f && upperDir.y < lowerDir.y - 0.4f && lowerDir.z > -0.2f,
                $"hand raised by the face with elbows out of view: elbow well below the hand (upper {upperDir.y:F2}), forearm points up ({lowerDir.y:F2})");

            // The router uses that arm while the body model can't see the elbow.
            body.LeftArmVisibility = 0.05f;
            var src = new ReplaySource();
            var router = new TrackingFusionRouter(src, null, src, null) { ActiveMode = TrackingSourceMode.WebcamOnly };
            var outFace = new UnifiedFaceFrame();
            var outBody = new UnifiedUpperBodyFrame();
            for (int i = 0; i < 40; i++)
            {
                src.SetBody(body, 1.0 + i * Dt);
                router.Tick(1.0 + i * Dt, outFace, outBody);
            }
            float off = Vector3.Angle(outBody.LeftUpperArmRotation * Vector3.left, upperDir);
            Check(off < 5f, $"router drives the arm from the hand when the elbow is hidden ({off:F1} deg off)");
        }

        private static float[] MatrixValues(Matrix4x4 m)
        {
            var v = new float[16];
            for (int i = 0; i < 16; i++) v[i] = m[i];
            return v;
        }

        // ---- Filters ----------------------------------------------------------------------------------

        private static void FilterChecks(Dictionary<string, object> details)
        {
            var rng = new Random(1);
            Quaternion still = Quaternion.Euler(10f, 25f, -5f);
            var raw = new List<Quaternion>();
            for (int i = 0; i < 150; i++) raw.Add(still * Noise(rng, 1.0f));

            var legacy = new LegacyQuaternionFilter();
            var slerp = new OneEuroFilterQuaternion();
            var outLegacy = raw.Select((q, i) => legacy.Filter(q, i * Dt)).ToList();
            var outNew = raw.Select((q, i) => slerp.Filter(q, i * Dt)).ToList();

            float jRaw = Jitter(raw, 30), jLegacy = Jitter(outLegacy, 30), jNew = Jitter(outNew, 30);
            details["filterStillJitterDeg"] = new { raw = jRaw, legacy = jLegacy, slerp = jNew };
            Check(jNew < jRaw * 0.5f, $"slerp 1-Euro cuts still jitter at least in half ({jRaw:F3} -> {jNew:F3} deg/frame)");
            // Alone, the slerp filter trades a little stillness for speed (the dead zone downstream takes the rest;
            // see the head pipeline check for the combined result).
            Check(jNew <= jLegacy * 1.25f, $"slerp filter within 25% of the old filter's stillness on its own ({jLegacy:F3} vs {jNew:F3})");
            Check(outNew.All(q => Mathf.Abs(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w - 1f) < 1e-3f), "filtered rotations stay unit length");

            // Lag on a fast 40-degree turn.
            float lagLegacy = StepLag(new LegacyQuaternionFilter().Filter);
            float lagNew = StepLag(new OneEuroFilterQuaternion().Filter);
            details["filterStepLagSeconds"] = new { legacy = lagLegacy, slerp = lagNew };
            Check(lagNew <= lagLegacy, $"fast turns no slower than before (lag {lagNew * 1000f:F0} ms, old {lagLegacy * 1000f:F0} ms)");
        }

        private static float StepLag(Func<Quaternion, double, Quaternion> filter)
        {
            Quaternion a = Quaternion.identity, b = Quaternion.Euler(0f, 40f, 0f);
            for (int i = 0; i < 60; i++) filter(a, i * Dt);
            for (int i = 0; i < 60; i++)
            {
                Quaternion q = filter(b, (60 + i) * Dt);
                if (Quaternion.Angle(q, b) < 4f) return (float)(i * Dt);
            }
            return 2f;
        }

        private static void DeadZoneChecks()
        {
            Quaternion held = Quaternion.identity;
            Quaternion small = Quaternion.Euler(0f, 0.2f, 0f);
            Check(DeadZone.Apply(held, small, 0.3f) == held, "dead zone ignores a 0.2 deg wobble");
            Quaternion big = Quaternion.Euler(0f, 5f, 0f);
            Quaternion moved = DeadZone.Apply(held, big, 0.3f);
            Check(Mathf.Abs(Quaternion.Angle(held, moved) - 4.7f) < 0.05f, "real movement passes minus the threshold (no step)");
            Check(Mathf.Approximately(DeadZone.Apply(0.5f, 0.51f, 0.015f), 0.5f)
                  && Mathf.Abs(DeadZone.Apply(0.5f, 0.6f, 0.015f) - 0.585f) < 1e-4f, "blendshape dead zone");
        }

        private static void StabilizerChecks()
        {
            var s = new TrackStabilizer();
            double t = 0;
            bool shownAfterOne = s.Update(t, true, 0.9f, t) && s.IsShown;
            Check(!shownAfterOne && !s.IsActive, "a single detection does not show a hand (no ghost hands)");
            for (int i = 1; i < 3; i++) { t += Dt; s.Update(t, true, 0.9f, t); }
            t += Dt; s.Update(t, true, 0.9f, t);
            Check(s.IsShown && s.IsActive, "three confident samples in a row show the hand");
            for (int i = 0; i < 10; i++) { t += Dt; s.Update(t, true, 0.9f, t); }
            Check(Mathf.Approximately(s.Weight, 1f), "tracked hand eases fully in");

            double lost = t;
            while (t - lost < TrackStabilizer.HoldSeconds - 0.02) { t += Dt; s.Update(t, false, 0f, 0); }
            Check(Mathf.Approximately(s.Weight, 1f), "lost hand holds its pose for the hold time");
            while (t - lost < TrackStabilizer.HoldSeconds + TrackStabilizer.ReleaseSeconds * 0.5) { t += Dt; s.Update(t, false, 0f, 0); }
            Check(s.Weight > 0.2f && s.Weight < 0.8f, $"then eases toward rest ({s.Weight:F2} halfway)");
            while (t - lost < TrackStabilizer.HoldSeconds + TrackStabilizer.ReleaseSeconds + 0.1) { t += Dt; s.Update(t, false, 0f, 0); }
            Check(!s.IsActive && !s.IsShown, "and reaches the rest pose");

            var weak = new TrackStabilizer();
            for (int i = 0; i < 20; i++) weak.Update(i * Dt, true, 0.4f, i * Dt);
            Check(!weak.IsActive, "low-confidence detections never show");

            var flicker = new TrackStabilizer();
            t = 0;
            for (int i = 0; i < 6; i++) { t += Dt; flicker.Update(t, true, 0.9f, t); }
            t += Dt; flicker.Update(t, false, 0f, 0);
            t += Dt; flicker.Update(t, false, 0f, 0);
            t += Dt; flicker.Update(t, true, 0.9f, t);
            Check(Mathf.Approximately(flicker.Weight, 1f), "a two-frame dropout doesn't move the hand");
        }

        private static void AssemblerChecks()
        {
            var assembler = new MediaPipeFrameAssembler { Mirror = true };
            var body = new UnifiedUpperBodyFrame();
            var rng = new Random(2);
            assembler.SolveHands(HandsWith(0.0, rng, 0f, ("Left", 0.9f)), body);
            Check(body.RightHand.IsTracked && !body.LeftHand.IsTracked && Mathf.Approximately(body.RightHand.Confidence, 0.9f),
                "mirrored: MediaPipe 'Left' (the person's left hand) drives the avatar's right hand with its real score");
            assembler.SolveHands(new HandsSample { t = Dt }, body);
            Check(!body.LeftHand.IsTracked && !body.RightHand.IsTracked, "no hands in a frame clears both hands (no frozen hand)");
        }

        // ---- Pipelines with synthetic noise ---------------------------------------------------------

        private static void HeadPipelineChecks(Dictionary<string, object> details)
        {
            var rng = new Random(3);
            var samples = new List<FaceSample>();
            for (int i = 0; i < 300; i++)
            {
                float yaw = i < 150 ? 0f : 30f;
                samples.Add(FaceWith(i * Dt, yaw + Gauss(rng) * 0.6f, Gauss(rng) * 0.6f, 0.3f + Gauss(rng) * 0.02f));
            }

            var raw = new List<Quaternion>();
            var legacyOut = new List<Quaternion>();
            var newOut = new List<Quaternion>();
            var rawBlend = new List<float>();
            var newBlend = new List<float>();
            var legacy = new LegacyQuaternionFilter();
            var assembler = new MediaPipeFrameAssembler();
            var replay = new ReplaySource();
            var router = new TrackingFusionRouter(replay, null, replay, null);
            var face = new UnifiedFaceFrame();
            var outFace = new UnifiedFaceFrame();
            var outBody = new UnifiedUpperBodyFrame();

            foreach (FaceSample s in samples)
            {
                assembler.SolveFace(s, face);
                raw.Add(face.HeadRotation);
                rawBlend.Add(face.GetWeight(ArkitBlendshape.JawOpen));
                legacyOut.Add(legacy.Filter(face.HeadRotation, s.t));
                replay.SetFace(face);
                router.Tick(s.t, outFace, outBody);
                newOut.Add(outFace.HeadRotation);
                newBlend.Add(outFace.GetWeight(ArkitBlendshape.JawOpen));
            }

            float jRaw = Jitter(raw.Take(150).ToList(), 60), jLegacy = Jitter(legacyOut.Take(150).ToList(), 60), jNew = Jitter(newOut.Take(150).ToList(), 60);
            float bRaw = JitterF(rawBlend.Take(150).ToList(), 60), bNew = JitterF(newBlend.Take(150).ToList(), 60);
            float lagLegacy = ArrivalLag(legacyOut, raw[299], 150), lagNew = ArrivalLag(newOut, raw[299], 150);
            details["headPipeline"] = new { stillJitterDeg = new { raw = jRaw, legacy = jLegacy, now = jNew }, jawJitter = new { raw = bRaw, now = bNew }, turnLagSeconds = new { legacy = lagLegacy, now = lagNew } };
            Check(jNew < jLegacy * 0.6f && jNew < jRaw * 0.25f,
                $"head held still: jitter {jRaw:F3} raw / {jLegacy:F3} old -> {jNew:F3} deg/frame");
            Check(bNew < bRaw * 0.35f, $"expressions held still: jaw jitter {bRaw:F4} -> {bNew:F4}");
            Check(lagNew <= lagLegacy + 0.05f && lagNew < 0.2f, $"head turn arrives in {lagNew * 1000f:F0} ms (old {lagLegacy * 1000f:F0} ms)");
        }

        private static void HandPipelineChecks(Dictionary<string, object> details)
        {
            var rng = new Random(4);
            var rawAssembler = new MediaPipeFrameAssembler { FilterLandmarks = false };
            var assembler = new MediaPipeFrameAssembler();
            var replay = new ReplaySource();
            var router = new TrackingFusionRouter(replay, null, replay, null);
            var rawBody = new UnifiedUpperBodyFrame();
            var body = new UnifiedUpperBodyFrame();
            var outFace = new UnifiedFaceFrame();
            var outBody = new UnifiedUpperBodyFrame();
            var rawFingers = new List<Quaternion[]>();
            var newFingers = new List<Quaternion[]>();
            var weights = new List<float>();

            for (int i = 0; i < 240; i++)
            {
                double t = i * Dt;
                // 0-3 s tracked (with 3 mm noise), one-frame dropout at 2 s, lost from 6 s.
                bool present = i < 180 && i != 60;
                HandsSample s = present ? HandsWith(t, rng, 0.003f, ("Left", 0.92f)) : new HandsSample { t = t };
                rawAssembler.SolveHands(s, rawBody);
                assembler.SolveHands(s, body);
                if (i < 180 && i != 60) rawFingers.Add((Quaternion[])rawBody.RightHand.FingerRotations.Clone());
                replay.SetBody(body, t);
                router.Tick(t, outFace, outBody);
                if (i >= 20 && i < 180) newFingers.Add((Quaternion[])outBody.RightHand.FingerRotations.Clone());
                weights.Add(outBody.RightHand.IsTracked ? outBody.RightHand.Weight : 0f);
            }

            float jRaw = FingerJitter(rawFingers.Skip(20).ToList());
            float jNew = FingerJitter(newFingers);
            details["handPipeline"] = new { fingerJitterDeg = new { raw = jRaw, now = jNew } };
            Check(jNew < jRaw * 0.4f, $"finger joints with 3 mm landmark noise: jitter {jRaw:F2} -> {jNew:F2} deg/frame");
            Check(weights[0] == 0f && weights[1] == 0f && weights[10] > 0.99f, "hand appears after a few frames, fully by 0.3 s");
            Check(weights[61] > 0.99f && weights[62] > 0.99f, "a one-frame hand dropout doesn't move the hand");
            Check(weights[180 + 7] > 0.99f, "lost hand held for 0.3 s");
            Check(weights[180 + 15] > 0.05f && weights[180 + 15] < 0.95f, $"then eases out ({weights[180 + 15]:F2})");
            Check(weights[239] == 0f, "and is back at rest within a second");
        }

        // ---- Recorder / readback / models -------------------------------------------------------------

        private static void RecorderChecks()
        {
            string dir = Path.Combine(VerificationReportPaths.ReportDirectory, "tracking");
            string path = Path.Combine(dir, "roundtrip" + LandmarkRecorder.Extension);
            var rng = new Random(5);
            FaceSample face = FaceWith(1.0, 12f, -3f, 0.4f);
            PoseSample pose = PoseWith(1.01, rng);
            HandsSample hands = HandsWith(1.02, rng, 0.002f, ("Right", 0.8f));
            using (var rec = new LandmarkRecorder(path, 20.0))
            {
                rec.Add(face);
                rec.Add(pose);
                rec.Add(hands);
                var outFace = new UnifiedFaceFrame { IsValid = true };
                var outBody = new UnifiedUpperBodyFrame { IsValid = true };
                outBody.RightHand.IsTracked = true;
                rec.AddOutput(1.03, outFace, outBody);
                rec.AddEvent(1.04, "stats", new { faceHz = 30 });
                rec.Add(FaceWith(25.0, 0f, 0f, 0f)); // beyond 20 s: dropped
                rec.Flush();
                Check(rec.IsFull && rec.SampleCount == 5, "recorder stops at 20 s; output and event lines written");
            }
            List<LandmarkRecorder.Entry> entries = LandmarkRecorder.Load(path);
            bool ok = entries.Count == 3
                      && entries[0].Face != null && Mathf.Approximately(entries[0].Face.weights[(int)ArkitBlendshape.JawOpen], face.weights[(int)ArkitBlendshape.JawOpen])
                      && entries[0].Face.matrix != null && Mathf.Approximately(entries[0].Face.matrix[5], face.matrix[5])
                      && entries[1].Pose != null && (entries[1].Pose.world[15] - pose.world[15]).sqrMagnitude < 1e-10f
                      && entries[2].Hands != null && entries[2].Hands.hands.Count == 1 && entries[2].Hands.hands[0].label == "Right"
                      && (entries[2].Hands.hands[0].world[8] - hands.hands[0].world[8]).sqrMagnitude < 1e-10f;
            Check(ok, "recordings round-trip face, pose and hand samples");
        }

        private static void ReadbackChecks()
        {
            if (!SystemInfo.supportsAsyncGPUReadback)
            {
                Check(true, "async readback unsupported here; source falls back to the synchronous copy");
                return;
            }

            var tex = new Texture2D(8, 4, TextureFormat.RGBA32, false);
            var px = new Color32[32];
            for (int i = 0; i < 32; i++) px[i] = new Color32((byte)(i * 7), (byte)(i < 8 ? 255 : 0), (byte)(255 - i), 255);
            tex.SetPixels32(px);
            tex.Apply();
            AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(tex, 0, TextureFormat.RGBA32);
            req.WaitForCompletion();
            byte[] gpu = req.hasError ? null : req.GetData<byte>().ToArray();
            byte[] cpu = new byte[32 * 4];
            for (int i = 0; i < 32; i++) { cpu[i * 4] = px[i].r; cpu[i * 4 + 1] = px[i].g; cpu[i * 4 + 2] = px[i].b; cpu[i * 4 + 3] = px[i].a; }
            Check(gpu != null && gpu.SequenceEqual(cpu), "async GPU readback gives the same pixels and row order as the old GetPixels32 copy");
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static void ModelChecks()
        {
            string dir = Path.Combine(Application.streamingAssetsPath, "MediaPipeModels");
            Check(File.Exists(Path.Combine(dir, "pose_landmarker_full.task")) && File.Exists(Path.Combine(dir, "pose_landmarker_lite.task")),
                "full and lite pose models ship (full by default, lite as fallback)");
            var go = new GameObject("probe");
            var src = go.AddComponent<MediaPipeTrackingSource>();
            Check(src.PoseTier == PoseModelTier.Full, "webcam source defaults to the full pose model");
            UnityEngine.Object.DestroyImmediate(go);
            Check(MediaPipeTrackingSource.HandPresenceConfidence >= 0.6f && MediaPipeTrackingSource.HandTrackingConfidence >= 0.6f,
                "hand presence/tracking thresholds raised above the 0.5 defaults");
        }

        // ---- Real recordings ---------------------------------------------------------------------------

        /// <summary>On real footage, MediaPipe's hand label must match the pose model's wrist on that side.</summary>
        private static void HandednessCheck(string name, List<LandmarkRecorder.Entry> entries)
        {
            PoseSample lastPose = null;
            int agree = 0, total = 0;
            foreach (LandmarkRecorder.Entry e in entries)
            {
                if (e.Pose != null && e.Pose.image != null) lastPose = e.Pose;
                if (e.Hands == null || lastPose == null || e.T - lastPose.t > 0.2) continue;
                foreach (HandSample h in e.Hands.hands)
                {
                    Vector2 w = h.wristImage;
                    float dl = (w - (Vector2)lastPose.image[15]).sqrMagnitude, dr = (w - (Vector2)lastPose.image[16]).sqrMagnitude;
                    bool nearLeft = dl < dr;
                    bool saysLeft = string.Equals(h.label, "Left", StringComparison.OrdinalIgnoreCase);
                    total++;
                    if (nearLeft == saysLeft) agree++;
                }
            }
            if (total >= 20)
            {
                Check(agree >= total * 0.8f, $"{name}: hand labels match the person's side on real footage ({agree}/{total})");
            }
        }

        private static void ReplayRecordings(Dictionary<string, object> details)
        {
            var folders = new[]
            {
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", "artifacts", "tracking-clips")),
                LandmarkRecorder.DefaultFolder,
                LandmarkRecorder.DebugLogFolder,
            };
            var clips = folders.Where(Directory.Exists)
                .SelectMany(d => Directory.GetFiles(d, "*" + LandmarkRecorder.Extension))
                .ToList();
            var results = new List<object>();
            details["recordings"] = results;
            if (clips.Count == 0)
            {
                Debug.Log("[TrackingStabilitySuite] No recordings found; record 'still' and 'moving' clips from the Tracking card.");
                return;
            }

            foreach (string clip in clips)
            {
                List<LandmarkRecorder.Entry> entries = LandmarkRecorder.Load(clip);
                ReplayStats stats = Replay(entries);
                HandednessCheck(Path.GetFileName(clip), entries);
                bool still = Path.GetFileName(clip).StartsWith("still", StringComparison.OrdinalIgnoreCase);
                results.Add(new { clip = Path.GetFileName(clip), still, stats });
                if (still && stats.HeadRaw > 0f)
                {
                    Check(stats.HeadNew < stats.HeadRaw * 0.5f,
                        $"{Path.GetFileName(clip)}: head jitter {stats.HeadRaw:F3} raw / {stats.HeadLegacy:F3} old -> {stats.HeadNew:F3} deg/frame");
                }
                if (still && stats.FingerRaw > 0f)
                {
                    Check(stats.FingerNew < stats.FingerRaw * 0.6f,
                        $"{Path.GetFileName(clip)}: finger jitter {stats.FingerRaw:F2} -> {stats.FingerNew:F2} deg/frame");
                }
                Debug.Log($"[TrackingStabilitySuite] {Path.GetFileName(clip)}: {JsonConvert.SerializeObject(stats)}");
            }
        }

        private sealed class ReplayStats
        {
            public int Samples;
            public float HeadRaw, HeadLegacy, HeadNew;
            public float FingerRaw, FingerNew;
            public int RawHandToggles, NewHandToggles;
            public float HeadLagMs;
        }

        private static ReplayStats Replay(List<LandmarkRecorder.Entry> entries)
        {
            var stats = new ReplayStats { Samples = entries.Count };
            var rawA = new MediaPipeFrameAssembler { FilterLandmarks = false };
            var newA = new MediaPipeFrameAssembler();
            var replay = new ReplaySource();
            var router = new TrackingFusionRouter(replay, null, replay, null);
            var legacy = new LegacyQuaternionFilter();
            var face = new UnifiedFaceFrame();
            var rawBody = new UnifiedUpperBodyFrame();
            var body = new UnifiedUpperBodyFrame();
            var outFace = new UnifiedFaceFrame();
            var outBody = new UnifiedUpperBodyFrame();
            var headRaw = new List<Quaternion>(); var headLegacy = new List<Quaternion>(); var headNew = new List<Quaternion>();
            var fingersRaw = new List<Quaternion[]>(); var fingersNew = new List<Quaternion[]>();
            bool rawPrev = false, newPrev = false;

            foreach (LandmarkRecorder.Entry e in entries)
            {
                if (e.Face != null && rawA.SolveFace(e.Face, face))
                {
                    headRaw.Add(face.HeadRotation);
                    headLegacy.Add(legacy.Filter(face.HeadRotation, e.T));
                    replay.SetFace(face);
                }
                if (e.Pose != null) newA.SolvePose(e.Pose, body);
                if (e.Hands != null)
                {
                    rawA.SolveHands(e.Hands, rawBody);
                    newA.SolveHands(e.Hands, body);
                    HandPoseFrame rh = rawBody.RightHand.IsTracked ? rawBody.RightHand : rawBody.LeftHand;
                    if (rh.IsTracked) fingersRaw.Add((Quaternion[])rh.FingerRotations.Clone());
                    bool rawNow = rawBody.RightHand.IsTracked;
                    if (rawNow != rawPrev) stats.RawHandToggles++;
                    rawPrev = rawNow;
                }
                body.TimestampSeconds = e.T;
                body.IsValid = true;
                replay.SetBody(body, e.T);
                router.Tick(e.T, outFace, outBody);
                if (e.Face != null) headNew.Add(outFace.HeadRotation);
                if (e.Hands != null)
                {
                    HandPoseFrame nh = outBody.RightHand.IsTracked && outBody.RightHand.Weight > 0.99f ? outBody.RightHand
                        : outBody.LeftHand.IsTracked && outBody.LeftHand.Weight > 0.99f ? outBody.LeftHand : null;
                    if (nh != null) fingersNew.Add((Quaternion[])nh.FingerRotations.Clone());
                    bool newNow = outBody.RightHand.IsTracked;
                    if (newNow != newPrev) stats.NewHandToggles++;
                    newPrev = newNow;
                }
            }

            stats.HeadRaw = Jitter(headRaw, 30);
            stats.HeadLegacy = Jitter(headLegacy, 30);
            stats.HeadNew = Jitter(headNew, 30);
            stats.FingerRaw = FingerJitter(fingersRaw);
            stats.FingerNew = FingerJitter(fingersNew);
            stats.HeadLagMs = CrossCorrelationLagMs(headRaw, headNew);
            return stats;
        }

        // ---- Helpers ------------------------------------------------------------------------------------

        private sealed class ReplaySource : IFaceTrackingSource, IBodyTrackingSource
        {
            private readonly UnifiedFaceFrame _face = new UnifiedFaceFrame();
            private readonly UnifiedUpperBodyFrame _body = new UnifiedUpperBodyFrame();

            public string SourceId => "replay";
            public bool IsRunning => true;
            public bool IsReceivingData => true;
            public void StartSource() { }
            public void StopSource() { }
            public void Dispose() { }

            public void SetFace(UnifiedFaceFrame f)
            {
                Array.Copy(f.Blendshapes, _face.Blendshapes, f.Blendshapes.Length);
                _face.HeadRotation = f.HeadRotation;
                _face.HeadPosition = f.HeadPosition;
                _face.LeftEyeRotation = f.LeftEyeRotation;
                _face.RightEyeRotation = f.RightEyeRotation;
                _face.TimestampSeconds = f.TimestampSeconds;
                _face.Confidence = f.Confidence;
                _face.IsValid = f.IsValid;
            }

            public void SetBody(UnifiedUpperBodyFrame b, double t)
            {
                _body.SpineRotation = b.SpineRotation; _body.ChestRotation = b.ChestRotation; _body.NeckRotation = b.NeckRotation;
                _body.HeadRotation = b.HeadRotation; _body.RootPositionOffset = b.RootPositionOffset;
                _body.LeftShoulderRotation = b.LeftShoulderRotation; _body.LeftUpperArmRotation = b.LeftUpperArmRotation; _body.LeftLowerArmRotation = b.LeftLowerArmRotation;
                _body.RightShoulderRotation = b.RightShoulderRotation; _body.RightUpperArmRotation = b.RightUpperArmRotation; _body.RightLowerArmRotation = b.RightLowerArmRotation;
                _body.LeftArmVisibility = b.LeftArmVisibility; _body.RightArmVisibility = b.RightArmVisibility;
                CopyHand(b.LeftHand, _body.LeftHand);
                CopyHand(b.RightHand, _body.RightHand);
                _body.TimestampSeconds = t;
                _body.IsValid = true;
            }

            private static void CopyHand(HandPoseFrame s, HandPoseFrame d)
            {
                d.HasArm = s.HasArm;
                d.ArmUpper = s.ArmUpper;
                d.ArmLower = s.ArmLower;
                d.IsTracked = s.IsTracked; d.Confidence = s.Confidence; d.Weight = s.Weight; d.TimestampSeconds = s.TimestampSeconds;
                d.WristRotation = s.WristRotation; d.WristPosition = s.WristPosition;
                Array.Copy(s.FingerRotations, d.FingerRotations, s.FingerRotations.Length);
            }

            public bool TryReadLatestFaceFrame(UnifiedFaceFrame destination)
            {
                if (!_face.IsValid) return false;
                Array.Copy(_face.Blendshapes, destination.Blendshapes, _face.Blendshapes.Length);
                destination.HeadRotation = _face.HeadRotation; destination.HeadPosition = _face.HeadPosition;
                destination.LeftEyeRotation = _face.LeftEyeRotation; destination.RightEyeRotation = _face.RightEyeRotation;
                destination.TimestampSeconds = _face.TimestampSeconds; destination.Confidence = _face.Confidence; destination.IsValid = true;
                return true;
            }

            public bool TryReadLatestBodyFrame(UnifiedUpperBodyFrame destination)
            {
                if (!_body.IsValid) return false;
                destination.SpineRotation = _body.SpineRotation; destination.ChestRotation = _body.ChestRotation; destination.NeckRotation = _body.NeckRotation;
                destination.HeadRotation = _body.HeadRotation; destination.RootPositionOffset = _body.RootPositionOffset;
                destination.LeftShoulderRotation = _body.LeftShoulderRotation; destination.LeftUpperArmRotation = _body.LeftUpperArmRotation; destination.LeftLowerArmRotation = _body.LeftLowerArmRotation;
                destination.RightShoulderRotation = _body.RightShoulderRotation; destination.RightUpperArmRotation = _body.RightUpperArmRotation; destination.RightLowerArmRotation = _body.RightLowerArmRotation;
                destination.LeftArmVisibility = _body.LeftArmVisibility; destination.RightArmVisibility = _body.RightArmVisibility;
                CopyHand(_body.LeftHand, destination.LeftHand);
                CopyHand(_body.RightHand, destination.RightHand);
                destination.TimestampSeconds = _body.TimestampSeconds; destination.Confidence = 1f; destination.IsValid = true;
                return true;
            }
        }

        /// <summary>The pre-stability-pass quaternion filter (x/y/z/w filtered separately), kept for comparison.</summary>
        private sealed class LegacyQuaternionFilter
        {
            private bool _init;
            private Quaternion _prev;
            private readonly OneEuroFilter _x = new OneEuroFilter(), _y = new OneEuroFilter(), _z = new OneEuroFilter(), _w = new OneEuroFilter();

            public Quaternion Filter(Quaternion v, double t)
            {
                if (!_init) { _init = true; _prev = v.normalized; }
                if (Quaternion.Dot(_prev, v) < 0f) v = new Quaternion(-v.x, -v.y, -v.z, -v.w);
                _prev = new Quaternion(_x.Filter(v.x, t), _y.Filter(v.y, t), _z.Filter(v.z, t), _w.Filter(v.w, t)).normalized;
                return _prev;
            }
        }

        private static FaceSample FaceWith(double t, float yaw, float pitch, float jaw)
        {
            var s = new FaceSample { t = t };
            s.weights[(int)ArkitBlendshape.JawOpen] = Mathf.Clamp01(jaw);
            Matrix4x4 m = Matrix4x4.TRS(new Vector3(0f, 0f, -45f), Quaternion.Euler(pitch, yaw, 0f), Vector3.one);
            s.matrix = new float[16];
            for (int i = 0; i < 16; i++) s.matrix[i] = m[i];
            return s;
        }

        private static PoseSample PoseWith(double t, Random rng)
        {
            var s = new PoseSample { t = t };
            for (int i = 0; i < 33; i++) { s.world[i] = new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble()); s.visibility[i] = 0.9f; }
            return s;
        }

        /// <summary>An open hand in MediaPipe world-landmark axes (metres, y down) with Gaussian noise.</summary>
        private static HandsSample HandsWith(double t, Random rng, float noise, params (string label, float score)[] hands)
        {
            var s = new HandsSample { t = t };
            float[] fx = { -0.03f, -0.02f, 0f, 0.02f, 0.035f };
            foreach ((string label, float score) in hands)
            {
                var h = new HandSample { label = label, score = score, wristImage = new Vector3(0.5f, 0.6f, 0f) };
                h.world[0] = Vector3.zero;
                Vector3[] thumb = { new Vector3(-0.03f, -0.02f, 0f), new Vector3(-0.05f, -0.045f, -0.005f), new Vector3(-0.065f, -0.065f, -0.01f), new Vector3(-0.075f, -0.085f, -0.012f) };
                for (int j = 0; j < 4; j++) h.world[1 + j] = thumb[j];
                for (int f = 1; f < 5; f++)
                {
                    float x = fx[f];
                    h.world[1 + f * 4] = new Vector3(x, -0.08f, 0f);
                    h.world[2 + f * 4] = new Vector3(x * 1.05f, -0.115f, -0.01f);
                    h.world[3 + f * 4] = new Vector3(x * 1.08f, -0.138f, -0.018f);
                    h.world[4 + f * 4] = new Vector3(x * 1.1f, -0.158f, -0.024f);
                }
                for (int j = 0; j < 21; j++) h.world[j] += new Vector3(Gauss(rng), Gauss(rng), Gauss(rng)) * noise;
                s.hands.Add(h);
            }
            return s;
        }

        private static Quaternion Noise(Random rng, float sigmaDeg) =>
            Quaternion.Euler(Gauss(rng) * sigmaDeg, Gauss(rng) * sigmaDeg, Gauss(rng) * sigmaDeg);

        private static float Gauss(Random rng)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
        }

        /// <summary>RMS frame-to-frame rotation (deg) after skipping the warm-up.</summary>
        private static float Jitter(List<Quaternion> q, int skip)
        {
            if (q.Count <= skip + 2) return 0f;
            double sum = 0; int n = 0;
            for (int i = skip + 1; i < q.Count; i++) { float a = Quaternion.Angle(q[i - 1], q[i]); sum += a * a; n++; }
            return (float)Math.Sqrt(sum / n);
        }

        private static float JitterF(List<float> v, int skip)
        {
            if (v.Count <= skip + 2) return 0f;
            double sum = 0; int n = 0;
            for (int i = skip + 1; i < v.Count; i++) { float d = v[i] - v[i - 1]; sum += d * d; n++; }
            return (float)Math.Sqrt(sum / n);
        }

        private static float FingerJitter(List<Quaternion[]> frames)
        {
            if (frames.Count < 3) return 0f;
            double sum = 0; int n = 0;
            for (int i = 1; i < frames.Count; i++)
                for (int j = 0; j < 15; j++) { float a = Quaternion.Angle(frames[i - 1][j], frames[i][j]); sum += a * a; n++; }
            return (float)Math.Sqrt(sum / n);
        }

        private static float ArrivalLag(List<Quaternion> output, Quaternion target, int stepIndex)
        {
            for (int i = stepIndex; i < output.Count; i++)
            {
                if (Quaternion.Angle(output[i], target) < 4f) return (float)((i - stepIndex) * Dt);
            }
            return 2f;
        }

        /// <summary>Delay (ms) that best aligns the filtered head yaw with the raw yaw.</summary>
        private static float CrossCorrelationLagMs(List<Quaternion> raw, List<Quaternion> filtered)
        {
            int n = Mathf.Min(raw.Count, filtered.Count);
            if (n < 30) return 0f;
            float[] a = raw.Take(n).Select(q => Mathf.DeltaAngle(0f, q.eulerAngles.y)).ToArray();
            float[] b = filtered.Take(n).Select(q => Mathf.DeltaAngle(0f, q.eulerAngles.y)).ToArray();
            int best = 0; double bestErr = double.MaxValue;
            for (int lag = 0; lag <= 10; lag++)
            {
                double err = 0;
                for (int i = lag; i < n; i++) { double d = a[i - lag] - b[i]; err += d * d; }
                err /= (n - lag);
                if (err < bestErr) { bestErr = err; best = lag; }
            }
            return (float)(best * Dt * 1000.0);
        }

        private static void Check(bool condition, string label) => (condition ? Passed : Failed).Add(label);
    }
}
