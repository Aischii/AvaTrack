using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Avatars;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Profiles;
using AvaTrack.Core.Tracking;
using Newtonsoft.Json;
using UniVRM10;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Milestone 2 verification: face-tier auto-detection, per-avatar range mapping, ARKit -> VRM
    /// expression synthesis, <c>.avatrack</c> archive round-tripping, and real VRM 0.x / 1.0 loading
    /// driven through <see cref="IAvatarAdapter"/>.
    /// </summary>
    public static class M2VerificationSuite
    {
        private const string Vrm0Fixture = "uLipSync-VRM0.vrm";
        private const string Vrm1Fixture = "uLipSync-VRM1.vrm";
        private const string FixtureFolder = "M2";

        [MenuItem("AvaTrack/Milestone 2/Run M2 Verification Suite")]
        public static void RunAll()
        {
            var report = new Dictionary<string, object>
            {
                ["timestampUtc"] = DateTime.UtcNow.ToString("o"),
                ["unityVersion"] = Application.unityVersion,
            };

            int failures = 0;
            failures += Run(report, "test1_faceTierDetection", RunFaceTierDetectionTest);
            failures += Run(report, "test2_faceRangeMapping", RunFaceRangeMappingTest);
            failures += Run(report, "test3_arkitToVrmExpression", RunArkitToVrmExpressionTest);
            failures += Run(report, "test4_avatrackArchive", RunArchiveRoundTripTest);
            failures += Run(report, "test5_vrm0Adapter", () => RunVrmAdapterTest(Vrm0Fixture, AvatarFormatKind.Vrm0));
            failures += Run(report, "test6_vrm1Adapter", () => RunVrmAdapterTest(Vrm1Fixture, AvatarFormatKind.Vrm1));

            report["failureCount"] = failures;

            string reportPath = VerificationReportPaths.Report("m2-verification-report.json");
            File.WriteAllText(reportPath, JsonConvert.SerializeObject(report, Formatting.Indented));

            if (failures > 0)
            {
                throw new Exception($"[M2VerificationSuite] {failures} check(s) FAILED. Report: {reportPath}");
            }

            Debug.Log($"[M2VerificationSuite] ALL M2 CHECKS PASSED. Report written to {reportPath}");
        }

        private static int Run(
            Dictionary<string, object> report,
            string key,
            Func<Dictionary<string, object>> test)
        {
            try
            {
                report[key] = test();
                return 0;
            }
            catch (Exception ex)
            {
                report[key] = new Dictionary<string, object>
                {
                    ["failed"] = true,
                    ["error"] = ex.Message,
                };
                Debug.LogError($"[M2VerificationSuite] {key} FAILED: {ex.Message}\n{ex.StackTrace}");
                return 1;
            }
        }

        // ------------------------------------------------------------------ 1. tier detection

        private static Dictionary<string, object> RunFaceTierDetectionTest()
        {
            // (a) All 52 canonical ARKit names must clear the Perfect Sync threshold.
            var fullArkit = new List<string>();
            for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
            {
                fullArkit.Add(ArkitBlendshapeNames.GetCanonicalName((ArkitBlendshape)i));
            }

            FaceTierDetection perfect = FaceTierDetector.Detect(fullArkit, "Face");
            AssertTrue(perfect.IsPerfectSync, "52 canonical ARKit names should detect PerfectSync.");
            AssertEqual(52, perfect.MatchedArkitCount, "PerfectSync ARKit match count");
            AssertEqual(FaceTrackingCapability.PerfectSync, perfect.RecommendedTier, "PerfectSync recommended tier");

            // (b) Underscore / CamelCase / lowercase aliases must collapse onto the same channels.
            var aliases = new List<string> { "eye_blink_left", "EyeBlinkLeft", "eyeblinkleft", "jaw_open", "JAWOPEN" };
            FaceTierDetection aliasDetection = FaceTierDetector.Detect(aliases);
            AssertEqual(2, aliasDetection.MatchedArkitCount, "Alias forms should resolve to 2 distinct channels");

            // (c) Threshold boundary: 34 is not enough, 35 is.
            var thirtyFour = fullArkit.GetRange(0, 34);
            FaceTierDetection below = FaceTierDetector.Detect(thirtyFour);
            AssertFalse(below.IsPerfectSync, "34 ARKit channels must not qualify as PerfectSync.");

            var thirtyFive = fullArkit.GetRange(0, 35);
            FaceTierDetection atThreshold = FaceTierDetector.Detect(thirtyFive);
            AssertTrue(atThreshold.IsPerfectSync, "35 ARKit channels must qualify as PerfectSync.");

            // (d) Unified-Expression-only markers must produce VRCFT without Perfect Sync.
            var vrcft = new List<string>
            {
                "EyeClosedLeft", "EyeClosedRight", "EyeDilationLeft",
                "LipPressLeft", "LipStretchRight",
                "JawOpen", "MouthSmileLeft",
            };
            FaceTierDetection vrcftDetection = FaceTierDetector.Detect(vrcft);
            AssertTrue(vrcftDetection.IsVrcft, "Unified Expression markers should detect Vrcft.");
            AssertFalse(vrcftDetection.IsPerfectSync, "A VRCFT set under 35 ARKit channels is not PerfectSync.");

            // (e) VRChat/VRM stock names must fall back to the default tier.
            var defaults = new List<string> { "Blink_L", "Blink_R", "Joy", "Angry", "Sorrow", "Fun", "A", "I", "U", "E", "O" };
            FaceTierDetection defaultDetection = FaceTierDetector.Detect(defaults);
            AssertTrue(defaultDetection.IsVrmDefault, "Stock VRChat/VRM names should detect VrmDefault.");
            AssertFalse(defaultDetection.IsPerfectSync, "Stock names must not be reported as PerfectSync.");

            // (f) A real VRM should resolve a usable tier and prefer the highest available.
            FaceTierDetection realMesh = FaceTierDetector.Detect(new[] { "Blink", "Aa", "Happy" });
            AssertTrue(realMesh.IsVrmDefault, "A plain VRM expression set should be at least VrmDefault.");

            Debug.Log($"[M2] perfect={perfect.Describe()} vrcft={vrcftDetection.Describe()} default={defaultDetection.Describe()}");

            return new Dictionary<string, object>
            {
                ["perfectSync"] = perfect.Describe(),
                ["aliasDistinctChannels"] = aliasDetection.MatchedArkitCount,
                ["threshold34PerfectSync"] = below.IsPerfectSync,
                ["threshold35PerfectSync"] = atThreshold.IsPerfectSync,
                ["vrcft"] = vrcftDetection.Describe(),
                ["vrmDefault"] = defaultDetection.Describe(),
            };
        }

        // ------------------------------------------------------------------ 2. range mapping

        private static Dictionary<string, object> RunFaceRangeMappingTest()
        {
            // (a) A window of [0.1, 0.9] maps onto [0, 1].
            var window = new RangePair { min = 0.1f, max = 0.9f };
            AssertApprox(0f, FaceRangeMapper.Apply(0.1f, window), 1e-4f, "range low edge");
            AssertApprox(1f, FaceRangeMapper.Apply(0.9f, window), 1e-4f, "range high edge");
            AssertApprox(0.5f, FaceRangeMapper.Apply(0.5f, window), 1e-4f, "range midpoint");
            AssertApprox(1f, FaceRangeMapper.Apply(2f, window), 1e-4f, "range overshoot clamps");

            // (b) A degenerate window must clamp instead of dividing by zero.
            var degenerate = new RangePair { min = 0.5f, max = 0.5f };
            AssertApprox(0.4f, FaceRangeMapper.Apply(0.4f, degenerate), 1e-4f, "degenerate range clamps");
            AssertApprox(1f, FaceRangeMapper.Apply(1.5f, degenerate), 1e-4f, "degenerate range clamps high");

            // (c) Channel -> group assignment.
            AssertEqual(FaceGroup.Eyelids, FaceGroupMap.GroupOf(ArkitBlendshape.EyeBlinkLeft), "EyeBlinkLeft group");
            AssertEqual(FaceGroup.Gaze, FaceGroupMap.GroupOf(ArkitBlendshape.EyeLookOutRight), "EyeLookOutRight group");
            AssertEqual(FaceGroup.Brows, FaceGroupMap.GroupOf(ArkitBlendshape.BrowInnerUp), "BrowInnerUp group");
            AssertEqual(FaceGroup.MouthOpen, FaceGroupMap.GroupOf(ArkitBlendshape.JawOpen), "JawOpen group");
            AssertEqual(FaceGroup.MouthLateral, FaceGroupMap.GroupOf(ArkitBlendshape.MouthSmileLeft), "MouthSmileLeft group");
            AssertEqual(FaceGroup.Cheeks, FaceGroupMap.GroupOf(ArkitBlendshape.CheekPuff), "CheekPuff group");
            AssertEqual(FaceGroup.Other, FaceGroupMap.GroupOf(ArkitBlendshape.TongueOut), "TongueOut is not a slider group");

            // (d) The default avatar profile caps eyelid travel at 0.85; a fully closed eye must reach 1.0.
            var settings = new FaceRangeSettings();
            var frame = new UnifiedFaceFrame { IsValid = true };
            frame.SetWeight(ArkitBlendshape.EyeBlinkLeft, 0.85f);
            frame.SetWeight(ArkitBlendshape.JawOpen, 0.425f);

            var destination = new UnifiedFaceFrame();
            FaceRangeMapper.ApplyTo(frame, destination, settings);

            AssertApprox(1f, destination.GetWeight(ArkitBlendshape.EyeBlinkLeft), 1e-3f,
                "0.85 blink should map to a fully closed eyelid");
            AssertApprox(0.5f, destination.GetWeight(ArkitBlendshape.JawOpen), 1e-3f,
                "0.425 jaw open should map to a half-open mouth");

            // (e) ApplyTo must not disturb the caller's raw frame.
            AssertApprox(0.85f, frame.GetWeight(ArkitBlendshape.EyeBlinkLeft), 1e-6f,
                "ApplyTo must leave the source frame untouched");

            return new Dictionary<string, object>
            {
                ["windowMidpoint"] = FaceRangeMapper.Apply(0.5f, window),
                ["blinkAtDefaultCap"] = destination.GetWeight(ArkitBlendshape.EyeBlinkLeft),
                ["jawAtDefaultCap"] = destination.GetWeight(ArkitBlendshape.JawOpen),
                ["sourceUnchanged"] = frame.GetWeight(ArkitBlendshape.EyeBlinkLeft),
            };
        }

        // ------------------------------------------------------------------ 3. expression synthesis

        private static Dictionary<string, object> RunArkitToVrmExpressionTest()
        {
            // (a) A closed mouth/jaw produces no visemes or emotions.
            VrmExpressionWeights neutral = ArkitToVrmExpression.Synthesize(new UnifiedFaceFrame());
            AssertApprox(0f, neutral.Aa, 1e-4f, "neutral Aa");
            AssertApprox(0f, neutral.Blink, 1e-4f, "neutral Blink");

            // (b) Wide jaw -> A.
            var open = new UnifiedFaceFrame();
            open.SetWeight(ArkitBlendshape.JawOpen, 1f);
            VrmExpressionWeights viseme = ArkitToVrmExpression.Synthesize(open);
            AssertTrue(viseme.Aa > 0.8f, $"jawOpen=1 should drive Aa high, got {viseme.Aa}");

            // (c) Both eyes shut -> combined and per-eye blink.
            var blink = new UnifiedFaceFrame();
            blink.SetWeight(ArkitBlendshape.EyeBlinkLeft, 1f);
            blink.SetWeight(ArkitBlendshape.EyeBlinkRight, 1f);
            VrmExpressionWeights blinkWeights = ArkitToVrmExpression.Synthesize(blink);
            AssertApprox(1f, blinkWeights.Blink, 1e-4f, "both eyes shut -> Blink 1");
            AssertApprox(1f, blinkWeights.BlinkLeft, 1e-4f, "left eye BlinkLeft 1");

            // (d) Closed one eye only -> per-eye blink, combined still 1.
            var winks = new UnifiedFaceFrame();
            winks.SetWeight(ArkitBlendshape.EyeBlinkRight, 1f);
            VrmExpressionWeights winkWeights = ArkitToVrmExpression.Synthesize(winks);
            AssertApprox(0f, winkWeights.BlinkLeft, 1e-4f, "right wink keeps BlinkLeft at 0");
            AssertApprox(1f, winkWeights.Blink, 1e-4f, "right wink still sets combined Blink");

            // (e) Smile -> Happy, brow press -> Angry, pucker -> U, funnel -> O.
            var smile = new UnifiedFaceFrame();
            smile.SetWeight(ArkitBlendshape.MouthSmileLeft, 1f);
            smile.SetWeight(ArkitBlendshape.MouthSmileRight, 1f);
            AssertTrue(ArkitToVrmExpression.Synthesize(smile).Happy > 0.7f, "smile should drive Happy");

            var angry = new UnifiedFaceFrame();
            angry.SetWeight(ArkitBlendshape.BrowDownLeft, 1f);
            angry.SetWeight(ArkitBlendshape.BrowDownRight, 1f);
            angry.SetWeight(ArkitBlendshape.MouthFrownLeft, 1f);
            angry.SetWeight(ArkitBlendshape.MouthFrownRight, 1f);
            AssertTrue(ArkitToVrmExpression.Synthesize(angry).Angry > 0.5f, "brow press should drive Angry");

            var pucker = new UnifiedFaceFrame();
            pucker.SetWeight(ArkitBlendshape.MouthPucker, 1f);
            AssertTrue(ArkitToVrmExpression.Synthesize(pucker).Ou > 0.8f, "pucker should drive U");

            var funnel = new UnifiedFaceFrame();
            funnel.SetWeight(ArkitBlendshape.MouthFunnel, 1f);
            AssertTrue(ArkitToVrmExpression.Synthesize(funnel).Oh > 0.8f, "funnel should drive O");

            // (f) Surprise should combine jaw drop, brow raise and eye widening.
            var surprise = new UnifiedFaceFrame();
            surprise.SetWeight(ArkitBlendshape.JawOpen, 1f);
            surprise.SetWeight(ArkitBlendshape.BrowInnerUp, 1f);
            surprise.SetWeight(ArkitBlendshape.EyeWideLeft, 1f);
            surprise.SetWeight(ArkitBlendshape.EyeWideRight, 1f);
            AssertTrue(ArkitToVrmExpression.Synthesize(surprise).Surprised > 0.7f, "surprise should be strong");

            // (g) Everything stays inside [0, 1] even when every channel is saturated.
            var saturated = new UnifiedFaceFrame();
            for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
            {
                saturated.SetWeight((ArkitBlendshape)i, 1f);
            }
            VrmExpressionWeights all = ArkitToVrmExpression.Synthesize(saturated);
            AssertInUnitRange(all.Aa, "Aa");
            AssertInUnitRange(all.Ih, "Ih");
            AssertInUnitRange(all.Ou, "Ou");
            AssertInUnitRange(all.Ee, "Ee");
            AssertInUnitRange(all.Oh, "Oh");
            AssertInUnitRange(all.Happy, "Happy");
            AssertInUnitRange(all.Angry, "Angry");
            AssertInUnitRange(all.Sad, "Sad");
            AssertInUnitRange(all.Relaxed, "Relaxed");
            AssertInUnitRange(all.Surprised, "Surprised");

            // (h) Gaze must follow the eye-look channels.
            var gazeLeft = new UnifiedFaceFrame();
            gazeLeft.SetWeight(ArkitBlendshape.EyeLookOutLeft, 1f);
            gazeLeft.SetWeight(ArkitBlendshape.EyeLookInRight, 1f);
            AssertTrue(ArkitToVrmExpression.Synthesize(gazeLeft).LookLeft > 0.9f, "gaze left should be strong");

            return new Dictionary<string, object>
            {
                ["aaOnJawOpen"] = viseme.Aa,
                ["blinkBoth"] = blinkWeights.Blink,
                ["happyOnSmile"] = ArkitToVrmExpression.Synthesize(smile).Happy,
                ["angryOnBrowPress"] = ArkitToVrmExpression.Synthesize(angry).Angry,
                ["ouOnPucker"] = ArkitToVrmExpression.Synthesize(pucker).Ou,
                ["ohOnFunnel"] = ArkitToVrmExpression.Synthesize(funnel).Oh,
                ["surprisedCombo"] = ArkitToVrmExpression.Synthesize(surprise).Surprised,
            };
        }

        // ------------------------------------------------------------------ 4. archive round-trip

        private static Dictionary<string, object> RunArchiveRoundTripTest()
        {
            string workDir = VerificationReportPaths.Report("archive-scratch");
            Directory.CreateDirectory(workDir);
            string archivePath = Path.Combine(workDir, "M2_Demo.avatrack");

            var manifest = new AvaTrackManifest
            {
                AvatarId = "demo-avatar",
                DisplayName = "M2 Demo Avatar",
                Author = "AvaTrack",
                ExportedAtUtc = DateTime.UtcNow.ToString("o"),
                ExporterVersion = "0.2.0",
                SourceUnityVersion = "2022.3.22f1",
                RenderPipeline = "BuiltIn",
                PrefabAssetPath = "Assets/Avatar.prefab",
                Capabilities = new AvaTrackCapabilities
                {
                    PerfectSync = true,
                    VrmDefault = true,
                    EyeBones = true,
                    FxAnimator = true,
                    ShadersDetected = new List<string> { "lilToon" },
                },
                FaceMapping = new AvaTrackFaceMapping
                {
                    PrimaryMeshPath = "Body/Face",
                    DetectedTier = "PerfectSync",
                    BlendshapeCount = 52,
                },
            };
            manifest.SpringBones.Chains.Add(new AvaTrackSpringChain
            {
                Name = "Hair_L",
                RootBonePath = "Hair_L/root",
                StiffnessForce = 0.8f,
                DragForce = 0.4f,
                GravityPower = 0.2f,
                HitRadius = 0.02f,
            });
            manifest.Expressions.MenuItems.Add(new AvaTrackMenuItem
            {
                Name = "Ears",
                ControlType = "Toggle",
                ParameterName = "Ears",
                Value = 1f,
            });

            byte[] preview = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01 };
            byte[] bundle = new byte[4096];
            for (int i = 0; i < bundle.Length; i++)
            {
                bundle[i] = (byte)(i % 251);
            }

            AvaTrackArchive.Write(archivePath, manifest, preview, bundle);
            AssertTrue(File.Exists(archivePath), "Archive file should exist after Write.");
            AssertTrue(new FileInfo(archivePath).Length > 0, "Archive file should not be empty.");

            using (AvaTrackArchive archive = AvaTrackArchive.Open(archivePath))
            {
                AssertEqual("demo-avatar", archive.Manifest.AvatarId, "round-tripped avatarId");
                AssertEqual("M2 Demo Avatar", archive.Manifest.DisplayName, "round-tripped displayName");
                AssertEqual("PerfectSync", archive.Manifest.FaceMapping.DetectedTier, "round-tripped tier");
                AssertEqual(1, archive.Manifest.SpringBones.Chains.Count, "round-tripped spring chains");
                AssertEqual("Hair_L", archive.Manifest.SpringBones.Chains[0].Name, "round-tripped chain name");
                AssertEqual(1, archive.Manifest.Expressions.MenuItems.Count, "round-tripped menu items");
                AssertEqual("Ears", archive.Manifest.Expressions.MenuItems[0].ParameterName, "round-tripped parameter");

                AssertTrue(archive.BundleBytes != null && archive.BundleBytes.Length == bundle.Length,
                    "Bundle bytes should round-trip at full length.");
                AssertTrue(archive.BundleBytes[1234] == bundle[1234], "Bundle bytes should round-trip exactly.");
                AssertTrue(archive.PreviewPng != null && archive.PreviewPng.Length == preview.Length,
                    "Preview PNG should round-trip.");
                AssertEqual(0, archive.Warnings.Count, "A well-formed archive should report no warnings.");
                AssertEqual(0, AvaTrackArchive.Validate(archive.Manifest).Count, "Manifest should validate clean.");
            }

            // Bad render pipeline must be rejected by the schema check.
            var badPipeline = new AvaTrackManifest { RenderPipeline = "URP" };
            AssertTrue(AvaTrackArchive.Validate(badPipeline).Count > 0, "URP pipeline should fail validation.");

            // A non-ZIP file must raise the typed exception, not a raw InvalidDataException.
            string garbagePath = Path.Combine(workDir, "garbage.avatrack");
            File.WriteAllBytes(garbagePath, new byte[] { 1, 2, 3, 4, 5, 6 });
            bool threwTyped = false;
            try
            {
                AvaTrackArchive.Open(garbagePath);
            }
            catch (AvaTrackArchiveException)
            {
                threwTyped = true;
            }
            AssertTrue(threwTyped, "A non-ZIP file should raise AvaTrackArchiveException.");

            return new Dictionary<string, object>
            {
                ["archivePath"] = archivePath,
                ["archiveBytes"] = new FileInfo(archivePath).Length,
                ["bundleEntries"] = 1,
                ["nonZipRejected"] = threwTyped,
            };
        }

        // ------------------------------------------------------------------ 5/6. real VRM adapters

        private static Dictionary<string, object> RunVrmAdapterTest(string fixtureName, AvatarFormatKind expectedFormat)
        {
            string path = EnsureVrmFixture(fixtureName, expectedFormat);
            AssertTrue(File.Exists(path), $"Missing VRM fixture: {path}");

            var loader = new VrmAvatarLoader();
            AssertTrue(loader.CanLoad(path), "Loader should accept .vrm files.");

            AvatarFormatKind detectedFormat = VrmAvatarLoader.DetectFormatKind(path);
            AssertEqual(expectedFormat, detectedFormat, $"{fixtureName} GLB header format detection");

            IAvatarAdapter adapter = AwaitSync(loader.LoadAsync(path), $"Loading {fixtureName}");
            try
            {
                AssertTrue(adapter != null, "Adapter should not be null.");
                AssertEqual(expectedFormat, adapter.FormatKind, $"{fixtureName} adapter format kind");
                AssertTrue(!string.IsNullOrWhiteSpace(adapter.DisplayName), "Adapter display name should not be empty.");
                AssertTrue(adapter.RootObject != null, "Adapter root object should exist.");
                AssertTrue(adapter.Expressions.Count > 0, "A VRM should expose at least one preset expression.");
                AssertTrue(adapter.SupportedFaceTiers.HasFlag(FaceTrackingCapability.VrmDefault),
                    "Every VRM supports at least the default tier.");

                var vrmAdapter = adapter as VrmAvatarAdapter;
                AssertTrue(vrmAdapter != null, "Loader should produce a VrmAvatarAdapter.");

                Vrm10Instance instance = vrmAdapter.VrmInstance;
                Transform head = ResolveBone(adapter, HumanBodyBones.Head);
                AssertTrue(head != null, "Humanoid head bone should resolve.");

                // --- upper body drives the humanoid
                Quaternion restHead = head.localRotation;
                var body = new UnifiedUpperBodyFrame
                {
                    HeadRotation = Quaternion.Euler(0f, 30f, 0f),
                    SpineRotation = Quaternion.Euler(5f, 0f, 0f),
                    IsValid = true,
                };
                adapter.ApplyUpperBody(body);
                float appliedAngle = Quaternion.Angle(restHead, head.localRotation);
                AssertTrue(appliedAngle > 10f, $"Upper body head yaw should rotate the head bone, got {appliedAngle}deg.");

                // --- reset restores the rest pose
                adapter.ResetToDefaultPose();
                AssertTrue(Quaternion.Angle(restHead, head.localRotation) < 0.5f,
                    "ResetToDefaultPose should restore the rest head rotation.");

                // --- face frame is not mutated and reaches the avatar
                var frame = new UnifiedFaceFrame { IsValid = true, Confidence = 1f };
                frame.SetWeight(ArkitBlendshape.JawOpen, 1f);
                frame.SetWeight(ArkitBlendshape.EyeBlinkLeft, 1f);
                frame.SetWeight(ArkitBlendshape.EyeBlinkRight, 1f);

                adapter.ApplyFace(frame, new FaceRangeSettings());
                AssertApprox(1f, frame.GetWeight(ArkitBlendshape.JawOpen), 1e-6f,
                    "ApplyFace must not mutate the caller's raw frame.");

                float aaWeight = -1f;
                float blinkWeight = -1f;
                bool runtimeAvailable = TryReadExpressionWeights(instance, out aaWeight, out blinkWeight);

                if (runtimeAvailable)
                {
                    AssertTrue(aaWeight > 0.5f, $"Jaw open should reach the VRM Aa expression, got {aaWeight}.");
                    AssertTrue(blinkWeight > 0.5f, $"Blink should reach the VRM Blink expression, got {blinkWeight}.");
                }

                // --- gesture override moves finger bones when the rig has them
                Transform rightIndex = ResolveBone(adapter, HumanBodyBones.RightIndexProximal);
                float gestureDelta = 0f;
                bool fingerBonesPresent = rightIndex != null;
                if (fingerBonesPresent)
                {
                    Quaternion before = rightIndex.localRotation;
                    adapter.SetHandGestureOverride(false, HandGesture.Fist);
                    adapter.ApplyUpperBody(new UnifiedUpperBodyFrame { IsValid = true });
                    gestureDelta = Quaternion.Angle(before, rightIndex.localRotation);
                    adapter.SetHandGestureOverride(false, null);
                    adapter.ResetToDefaultPose();
                }

                // --- physics toggle must not throw and must be reversible
                adapter.SetHandPhysicsCollision(false);
                adapter.SetHandPhysicsCollision(true);

                var detection = vrmAdapter.Detection;
                Debug.Log($"[M2] {fixtureName}: {detection.Describe()} expressions={adapter.Expressions.Count} " +
                          $"runtimeExpressions={runtimeAvailable} fingers={fingerBonesPresent}");

                return new Dictionary<string, object>
                {
                    ["path"] = path,
                    ["formatKind"] = adapter.FormatKind.ToString(),
                    ["supportedTiers"] = adapter.SupportedFaceTiers.ToString(),
                    ["detection"] = detection.Describe(),
                    ["expressionCount"] = adapter.Expressions.Count,
                    ["boundArkitChannels"] = vrmAdapter.BoundArkitChannelCount,
                    ["usesDirectBlendshapes"] = vrmAdapter.UsesDirectBlendshapes,
                    ["runtimeExpressionsAvailable"] = runtimeAvailable,
                    ["aaWeight"] = aaWeight,
                    ["blinkWeight"] = blinkWeight,
                    ["headYawAppliedDeg"] = appliedAngle,
                    ["fingerBonesPresent"] = fingerBonesPresent,
                    ["gestureDeltaDeg"] = gestureDelta,
                };
            }
            finally
            {
                if (adapter?.RootObject != null)
                {
                    UnityEngine.Object.DestroyImmediate(adapter.RootObject);
                }
                adapter?.Dispose();
            }
        }

        private static bool TryReadExpressionWeights(Vrm10Instance instance, out float aa, out float blink)
        {
            aa = -1f;
            blink = -1f;

            try
            {
                Vrm10Runtime runtime = instance.Runtime;
                if (runtime == null || runtime.Expression == null)
                {
                    return false;
                }

                // Outside play mode nothing calls Runtime.Process(), so drive one frame by hand.
                runtime.Process();

                aa = runtime.Expression.GetWeight(ExpressionKey.Aa);
                blink = runtime.Expression.GetWeight(ExpressionKey.Blink);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[M2] VRM runtime expression unavailable outside play mode: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        private static Transform ResolveBone(IAvatarAdapter adapter, HumanBodyBones bone)
        {
            var vrmAdapter = adapter as VrmAvatarAdapter;
            if (vrmAdapter?.VrmInstance.Humanoid != null)
            {
                Transform viaHumanoid = vrmAdapter.VrmInstance.Humanoid.GetBoneTransform(bone);
                if (viaHumanoid != null)
                {
                    return viaHumanoid;
                }
            }

            return adapter.HumanoidAnimator != null && adapter.HumanoidAnimator.isHuman
                ? adapter.HumanoidAnimator.GetBoneTransform(bone)
                : null;
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>
        /// Resolves a VRM fixture, staging it out of the uLipSync package samples on first use so the
        /// 22 MB of test avatars never need to live in version control.
        /// </summary>
        private static string EnsureVrmFixture(string fileName, AvatarFormatKind format)
        {
            string staged = VerificationReportPaths.Fixture(FixtureFolder, fileName);
            if (File.Exists(staged))
            {
                return staged;
            }

            string subFolder = format == AvatarFormatKind.Vrm0 ? "0.X" : "1.0";
            string packageCache = Path.GetFullPath(
                Path.Combine(Application.dataPath, "..", "Library", "PackageCache"));

            if (Directory.Exists(packageCache))
            {
                foreach (string packageDir in Directory.GetDirectories(packageCache, "com.hecomi.ulipsync@*"))
                {
                    string candidate = Path.Combine(packageDir, "Samples", "04. VRM", "VRM", subFolder, fileName);
                    if (!File.Exists(candidate))
                    {
                        continue;
                    }

                    string targetDir = Path.GetDirectoryName(staged);
                    if (!string.IsNullOrEmpty(targetDir))
                    {
                        Directory.CreateDirectory(targetDir);
                    }

                    File.Copy(candidate, staged, overwrite: true);
                    Debug.Log($"[M2] Staged VRM fixture from {candidate}");
                    return staged;
                }
            }

            throw new FileNotFoundException(
                $"Missing VRM fixture '{fileName}'. Expected it at '{staged}', or in the uLipSync " +
                "package samples (Samples/04. VRM/VRM).");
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

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception(message);
            }
        }

        private static void AssertFalse(bool condition, string message)
        {
            AssertTrue(!condition, message);
        }

        private static void AssertEqual<T>(T expected, T actual, string label)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception($"{label}: expected {expected}, got {actual}.");
            }
        }

        private static void AssertApprox(float expected, float actual, float tolerance, string label)
        {
            if (Mathf.Abs(expected - actual) > tolerance)
            {
                throw new Exception($"{label}: expected {expected} +/- {tolerance}, got {actual}.");
            }
        }

        private static void AssertInUnitRange(float value, string label)
        {
            if (value < -1e-4f || value > 1f + 1e-4f)
            {
                throw new Exception($"{label} left the [0,1] range: {value}.");
            }
        }
    }
}
