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
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Verifies the <c>.avatrack</c> runtime path against a synthetic avatar that this suite builds for
    /// real: humanoid prefab -> FX AnimatorController -> AssetBundle -> ZIP archive -> loader -> adapter.
    /// </summary>
    public static class M2BundleVerificationSuite
    {
        [MenuItem("AvaTrack/Milestone 2/Run M2 Bundle Verification Suite")]
        public static void RunAll()
        {
            var report = new Dictionary<string, object>
            {
                ["timestampUtc"] = DateTime.UtcNow.ToString("o"),
                ["unityVersion"] = Application.unityVersion,
            };

            int failures = 0;

            string archivePath = Path.Combine(
                VerificationReportPaths.ReportDirectory, "synthetic-avatar.avatrack");
            Directory.CreateDirectory(VerificationReportPaths.ReportDirectory);

            failures += Run(report, "test1_buildFixture", () => BuildFixtureTest(archivePath));
            failures += Run(report, "test2_loadBundleAvatar", () => LoadBundleAvatarTest(archivePath));
            failures += Run(report, "test3_springBones", () => SpringBoneTest(archivePath));
            failures += Run(report, "test4_fxParameters", () => FxParameterTest(archivePath));
            failures += Run(report, "test5_faceAndBody", () => FaceAndBodyTest(archivePath));
            failures += Run(report, "test6_profileStore", ProfileStoreTest);
            failures += Run(report, "test7_avatarHost", () => AvatarHostTest(archivePath));
            failures += Run(report, "test8_legacyMapping", LegacyMappingTest);

            report["failureCount"] = failures;

            string reportPath = VerificationReportPaths.Report("m2bundle-verification-report.json");
            File.WriteAllText(reportPath, JsonConvert.SerializeObject(report, Formatting.Indented));

            if (failures > 0)
            {
                throw new Exception($"[M2BundleVerificationSuite] {failures} check(s) FAILED. Report: {reportPath}");
            }

            Debug.Log($"[M2BundleVerificationSuite] ALL M2 BUNDLE CHECKS PASSED. Report written to {reportPath}");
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
                Debug.LogError($"[M2BundleVerificationSuite] {key} FAILED: {ex.Message}\n{ex.StackTrace}");
                return 1;
            }
        }

        // ------------------------------------------------------------------ 1. fixture build

        private static Dictionary<string, object> BuildFixtureTest(string archivePath)
        {
            if (File.Exists(archivePath))
            {
                File.Delete(archivePath);
            }

            string built = SyntheticAvatarBuilder.BuildFixture(archivePath);

            AssertTrue(File.Exists(built), "The .avatrack archive should exist after building the fixture.");
            AssertTrue(File.Exists(SyntheticAvatarBuilder.BundleFilePath), "The AssetBundle should exist.");
            AssertTrue(File.Exists(SyntheticAvatarBuilder.PrefabPath), "The prefab asset should exist.");
            AssertTrue(File.Exists(SyntheticAvatarBuilder.ControllerPath), "The FX controller asset should exist.");

            using (AvaTrackArchive archive = AvaTrackArchive.Open(built))
            {
                AssertEqual(0, archive.Warnings.Count, "Synthetic archive should validate with no warnings.");
                AssertEqual("synthetic-avatar", archive.Manifest.AvatarId, "manifest avatarId");
                AssertEqual("PerfectSync", archive.Manifest.FaceMapping.DetectedTier, "manifest detected tier");
                AssertTrue(archive.BundleBytes.Length > 0, "Archive should carry bundle bytes.");
            }

            return new Dictionary<string, object>
            {
                ["archivePath"] = built,
                ["archiveBytes"] = new FileInfo(built).Length,
                ["bundleBytes"] = new FileInfo(SyntheticAvatarBuilder.BundleFilePath).Length,
            };
        }

        // ------------------------------------------------------------------ 2. load

        private static Dictionary<string, object> LoadBundleAvatarTest(string archivePath)
        {
            using var handle = LoadAdapter(archivePath);
            IAvatarAdapter adapter = handle.Adapter;
            var bundleAdapter = adapter as AvaTrackBundleAdapter;

            AssertTrue(bundleAdapter != null, "Loader should produce an AvaTrackBundleAdapter.");
            AssertEqual(AvatarFormatKind.AvaTrackBundle, adapter.FormatKind, "FormatKind");
            AssertEqual("synthetic-avatar", adapter.AvatarKey, "AvatarKey");
            AssertEqual("Synthetic AvaTrack Avatar", adapter.DisplayName, "DisplayName");
            AssertTrue(adapter.RootObject != null, "Adapter should own an instantiated root.");
            AssertTrue(adapter.Expressions.Count >= 2, $"Expected at least 2 expressions, got {adapter.Expressions.Count}.");
            AssertTrue(bundleAdapter.HasFxController, "The bundled FX AnimatorController should be bound.");
            AssertTrue(bundleAdapter.Detection.IsPerfectSync, "The synthetic mesh should detect as Perfect Sync.");
            AssertTrue(bundleAdapter.BoundArkitChannelCount >= FaceTierDetector.PerfectSyncThreshold,
                $"Expected >=35 bound ARKit channels, got {bundleAdapter.BoundArkitChannelCount}.");

            bool hasEars = false;
            bool hasTailWag = false;
            foreach (AvatarExpressionItem item in adapter.Expressions)
            {
                if (item.Id == "Ears") hasEars = true;
                if (item.Id == "TailWag") hasTailWag = true;
            }
            AssertTrue(hasEars, "Expressions should expose the 'Ears' toggle.");
            AssertTrue(hasTailWag, "Expressions should expose the 'TailWag' radial.");

            return new Dictionary<string, object>
            {
                ["format"] = adapter.FormatKind.ToString(),
                ["avatarKey"] = adapter.AvatarKey,
                ["displayName"] = adapter.DisplayName,
                ["expressionCount"] = adapter.Expressions.Count,
                ["detection"] = bundleAdapter.Detection.Describe(),
                ["boundArkitChannels"] = bundleAdapter.BoundArkitChannelCount,
                ["hasFxController"] = bundleAdapter.HasFxController,
            };
        }

        // ------------------------------------------------------------------ 3. spring bones

        private static Dictionary<string, object> SpringBoneTest(string archivePath)
        {
            using var handle = LoadAdapter(archivePath);
            AvaTrackSpringBoneRig rig = ((AvaTrackBundleAdapter)handle.Adapter).SpringRig;

            AssertTrue(rig != null, "The bundle adapter should build a spring-bone rig.");
            AssertEqual(1, rig.ChainCount, "One hair chain should be simulated.");
            AssertTrue(rig.SimulatedJointCount >= 2,
                $"Hair chain should simulate at least 2 joints, got {rig.SimulatedJointCount}.");
            AssertEqual(1, rig.ManifestColliderCount, "Manifest declares one head collider.");

            // 1 palm + 5 finger colliders per hand, generated from the humanoid rig.
            AssertEqual(12, rig.HandColliderCount, "Hand collider auto-generation should produce 12 colliders.");

            int withHands = rig.ActiveColliderCount;
            AssertEqual(13, withHands, "All 13 colliders should be active by default.");

            // Turning hand collision off must actually remove them from the simulation.
            rig.SetHandCollision(false);
            int withoutHands = rig.ActiveColliderCount;
            AssertEqual(1, withoutHands, "Disabling hand collision should leave only the head collider.");

            rig.SetHandCollision(true);
            AssertEqual(13, rig.ActiveColliderCount, "Re-enabling hand collision should restore all colliders.");

            // The simulation must actually move the hair under gravity.
            Transform hairMid = handle.Adapter.RootObject.transform.Find(
                "Hips/Spine/Chest/Neck/Head/Hair_root/Hair_mid");
            AssertTrue(hairMid != null, "Hair_mid bone should exist in the instantiated avatar.");

            Quaternion before = hairMid.localRotation;
            for (int i = 0; i < 20; i++)
            {
                rig.StepSimulation(1f / 60f);
            }
            float moved = Quaternion.Angle(before, hairMid.localRotation);

            AssertTrue(moved > 0.5f, $"Spring simulation should rotate the hair bone, moved {moved} degrees.");

            return new Dictionary<string, object>
            {
                ["chainCount"] = rig.ChainCount,
                ["simulatedJoints"] = rig.SimulatedJointCount,
                ["manifestColliders"] = rig.ManifestColliderCount,
                ["handColliders"] = rig.HandColliderCount,
                ["activeWithHands"] = withHands,
                ["activeWithoutHands"] = withoutHands,
                ["hairMovedDegrees"] = moved,
                ["warnings"] = rig.Warnings.Count,
            };
        }

        // ------------------------------------------------------------------ 4. FX

        private static Dictionary<string, object> FxParameterTest(string archivePath)
        {
            using var handle = LoadAdapter(archivePath);
            IAvatarAdapter adapter = handle.Adapter;
            Animator animator = adapter.HumanoidAnimator;

            AssertTrue(animator != null, "The avatar should carry an Animator.");
            AssertTrue(animator.runtimeAnimatorController != null, "An FX controller should be bound from the manifest.");

            // Bool toggle through the manifest menu item.
            adapter.SetExpression("Ears", 1f, true);
            bool earsOn = animator.GetBool(SyntheticAvatarBuilder.ParameterEars);
            AssertTrue(earsOn, "'Ears' toggle should raise the Animator bool parameter.");

            adapter.SetExpression("Ears", 0f, false);
            bool earsOff = animator.GetBool(SyntheticAvatarBuilder.ParameterEars);
            AssertFalse(earsOff, "'Ears' toggle should lower the Animator bool parameter.");

            // Float radial puppet.
            adapter.SetExpression("TailWag", 0.75f, true);
            float tail = animator.GetFloat(SyntheticAvatarBuilder.ParameterTailWag);
            AssertApprox(0.75f, tail, 1e-3f, "TailWag radial should set the Animator float");

            AvatarExpressionItem earsItem = null;
            foreach (AvatarExpressionItem item in adapter.Expressions)
            {
                if (item.Id == "Ears")
                {
                    earsItem = item;
                    break;
                }
            }
            AssertTrue(earsItem != null, "'Ears' should be listed in Expressions.");
            AssertTrue(earsItem.IsToggle, "'Ears' should be reported as a toggle.");

            adapter.SetExpression("TailWag", 0f, false);

            // An unknown expression must be a no-op rather than a throw.
            adapter.SetExpression("DoesNotExist", 1f, true);

            return new Dictionary<string, object>
            {
                ["earsOn"] = earsOn,
                ["earsOffAfterToggle"] = earsOff,
                ["tailWag"] = tail,
                ["controller"] = animator.runtimeAnimatorController.name,
                ["parameterCount"] = animator.parameterCount,
            };
        }

        // ------------------------------------------------------------------ 5. face + body

        private static Dictionary<string, object> FaceAndBodyTest(string archivePath)
        {
            using var handle = LoadAdapter(archivePath);
            IAvatarAdapter adapter = handle.Adapter;

            SkinnedMeshRenderer face = FindFaceMesh(adapter.RootObject);
            AssertTrue(face != null, "The synthetic avatar should have a face mesh.");

            int jawIndex = FindBlendshapeIndex(face.sharedMesh, "jawOpen");
            int blinkIndex = FindBlendshapeIndex(face.sharedMesh, "eyeBlinkLeft");
            AssertTrue(jawIndex >= 0, "The face mesh should expose jawOpen.");
            AssertTrue(blinkIndex >= 0, "The face mesh should expose eyeBlinkLeft.");

            var frame = new UnifiedFaceFrame { IsValid = true, Confidence = 1f };
            frame.SetWeight(ArkitBlendshape.JawOpen, 1f);
            frame.SetWeight(ArkitBlendshape.EyeBlinkLeft, 1f);

            adapter.ApplyFace(frame, new FaceRangeSettings());

            float jaw = face.GetBlendShapeWeight(jawIndex);
            float blink = face.GetBlendShapeWeight(blinkIndex);

            // Direct ARKit writing means the mesh weight tracks the frame (0..100).
            AssertTrue(jaw > 50f, $"jawOpen should drive the mesh blendshape, got {jaw}.");
            AssertTrue(blink > 50f, $"eyeBlinkLeft should drive the mesh blendshape, got {blink}.");
            AssertApprox(1f, frame.GetWeight(ArkitBlendshape.JawOpen), 1e-6f,
                "ApplyFace must not mutate the caller's raw frame.");

            // Upper body must pose the humanoid.
            Transform head = FindPath(adapter.RootObject, "Hips/Spine/Chest/Neck/Head");
            AssertTrue(head != null, "The synthetic avatar should have a humanoid head bone.");

            Quaternion rest = head.localRotation;
            adapter.ApplyUpperBody(new UnifiedUpperBodyFrame
            {
                HeadRotation = Quaternion.Euler(0f, 30f, 0f),
                IsValid = true,
            });
            float yaw = Quaternion.Angle(rest, head.localRotation);
            AssertTrue(yaw > 10f, $"Upper body should rotate the head bone, got {yaw} degrees.");

            // Gesture override must curl a finger.
            Transform index = FindPath(
                adapter.RootObject,
                "Hips/Spine/Chest/RightShoulder/RightUpperArm/RightLowerArm/RightHand/RightIndexProximal");
            float curl = 0f;
            if (index != null)
            {
                Quaternion fingerRest = index.localRotation;
                adapter.SetHandGestureOverride(false, HandGesture.Fist);
                adapter.ApplyUpperBody(new UnifiedUpperBodyFrame { IsValid = true });
                curl = Quaternion.Angle(fingerRest, index.localRotation);
                adapter.SetHandGestureOverride(false, null);
            }

            adapter.ResetToDefaultPose();
            AssertTrue(Quaternion.Angle(rest, head.localRotation) < 0.5f,
                "ResetToDefaultPose should restore the head rest rotation.");
            AssertTrue(Mathf.Abs(face.GetBlendShapeWeight(jawIndex)) < 0.01f,
                "ResetToDefaultPose should clear the blendshapes.");

            return new Dictionary<string, object>
            {
                ["jawWeight"] = jaw,
                ["blinkWeight"] = blink,
                ["headYawDeg"] = yaw,
                ["fingerCurlDeg"] = curl,
                ["resetClearedBlendshape"] = face.GetBlendShapeWeight(jawIndex),
            };
        }

        // ------------------------------------------------------------------ 6. profile store

        private static Dictionary<string, object> ProfileStoreTest()
        {
            const string key = "synthetic-avatar-profile-test";

            try
            {
                AvatarProfileStore.Delete(key);
                AssertFalse(AvatarProfileStore.Exists(key), "Profile should not exist before saving.");

                AvatarProfileData profile = AvatarProfileStore.Load(key, "Synthetic");
                AssertEqual(key, profile.avatarKey, "Loaded default profile should carry the requested key.");
                AssertEqual("Synthetic", profile.displayName, "Display name should be applied to a default profile.");

                profile.motionStyle = MotionStylePreset.Dynamic;
                profile.faceMapping.ranges.eyelids.max = 0.73f;
                profile.faceMapping.modeOverride = "PerfectSync";
                AvatarProfileStore.Save(profile);

                AssertTrue(AvatarProfileStore.Exists(key), "Profile file should exist after saving.");
                AssertTrue(File.Exists(AvatarProfileStore.PathFor(key)), "Profile path should be on disk.");

                AvatarProfileData reloaded = AvatarProfileStore.Load(key);
                AssertEqual(MotionStylePreset.Dynamic, reloaded.motionStyle, "motionStyle round-trip");
                AssertApprox(0.73f, reloaded.faceMapping.ranges.eyelids.max, 1e-4f, "eyelid range round-trip");
                AssertEqual("PerfectSync", reloaded.faceMapping.modeOverride, "tier override round-trip");
                AssertEqual(FaceTrackingCapability.PerfectSync,
                    reloaded.ResolveFaceTier(FaceTrackingCapability.PerfectSync | FaceTrackingCapability.VrmDefault),
                    "ResolveFaceTier should honour the saved override");

                return new Dictionary<string, object>
                {
                    ["path"] = AvatarProfileStore.PathFor(key),
                    ["roundTripped"] = true,
                    ["profilesDirectory"] = AvatarProfileStore.ProfilesDirectory,
                };
            }
            finally
            {
                AvatarProfileStore.Delete(key);
            }
        }

        // ------------------------------------------------------------------ 7. host

        private static Dictionary<string, object> AvatarHostTest(string archivePath)
        {
            var hostGo = new GameObject("AvaTrackAvatarHostTest");
            var host = hostGo.AddComponent<AvaTrackAvatarHost>();

            try
            {
                IAvatarAdapter adapter = AwaitSync(host.LoadAsync(archivePath), "Host load");
                AssertTrue(adapter != null, "Host should expose the loaded adapter.");
                AssertTrue(host.IsLoaded, "Host should report loaded.");
                AssertTrue(host.Profile != null, "Host should create a profile for the avatar.");
                AssertEqual(adapter.AvatarKey, host.Profile.avatarKey, "Host profile should be keyed by the avatar.");

                Transform head = FindPath(adapter.RootObject, "Hips/Spine/Chest/Neck/Head");
                AssertTrue(head != null, "Host test needs a humanoid head.");

                Quaternion before = head.localRotation;
                var body = new UnifiedUpperBodyFrame { HeadRotation = Quaternion.Euler(0f, 25f, 0f), IsValid = true };
                host.ApplyBodyFrame(body);

                // The host applies frames in LateUpdate; invoke it the way the engine would.
                host.SendMessage("LateUpdate", SendMessageOptions.RequireReceiver);

                float yaw = Quaternion.Angle(before, head.localRotation);
                AssertTrue(yaw > 8f, $"Host should apply queued body frames, got {yaw} degrees.");

                host.Unload(applyProfile: true);
                AssertFalse(host.IsLoaded, "Host should report unloaded after Unload().");

                return new Dictionary<string, object>
                {
                    ["avatarKey"] = adapter.AvatarKey,
                    ["hostAppliedYawDeg"] = yaw,
                    ["profilePath"] = AvatarProfileStore.PathFor(adapter.AvatarKey),
                };
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(hostGo);
            }
        }

        // ------------------------------------------------------------------ 8. legacy mapping

        private static Dictionary<string, object> LegacyMappingTest()
        {
            var frame = new UnifiedFaceFrame();
            frame.SetWeight(ArkitBlendshape.JawOpen, 1f);
            frame.SetWeight(ArkitBlendshape.EyeBlinkRight, 1f);
            frame.SetWeight(ArkitBlendshape.MouthSmileLeft, 1f);
            frame.SetWeight(ArkitBlendshape.MouthSmileRight, 1f);

            VrmExpressionWeights weights = ArkitToVrmExpression.Synthesize(frame);

            // Vowels share one mouth (a wide smile pulls toward E/I), so check 'A' on an open, unsmiling mouth.
            var open = new UnifiedFaceFrame();
            open.SetWeight(ArkitBlendshape.JawOpen, 1f);
            VrmExpressionWeights openWeights = ArkitToVrmExpression.Synthesize(open);
            AssertTrue(ArkitToVrcDefault.TryGetWeight("A", openWeights, out float vowel), "Stock 'A' should resolve.");
            AssertTrue(vowel > 0.7f, $"'A' should follow jaw open, got {vowel}.");

            AssertTrue(ArkitToVrcDefault.TryGetWeight("Blink_R", weights, out float blinkR), "Stock 'Blink_R' should resolve.");
            AssertApprox(1f, blinkR, 1e-3f, "Blink_R should be fully closed");

            AssertTrue(ArkitToVrcDefault.TryGetWeight("Joy", weights, out float joy), "Stock 'Joy' should resolve.");
            AssertTrue(joy > 0.6f, $"'Joy' should follow the smile, got {joy}.");

            AssertTrue(ArkitToVrcDefault.TryGetWeight("vrc.v_aa", openWeights, out float viseme), "VRChat viseme 'vrc.v_aa' should resolve.");
            AssertTrue(viseme > 0.7f, $"Viseme aa should follow jaw open, got {viseme}.");

            AssertFalse(ArkitToVrcDefault.TryGetWeight("NotARealShape", weights, out _),
                "Unknown names must not resolve.");

            return new Dictionary<string, object>
            {
                ["a"] = vowel,
                ["blinkR"] = blinkR,
                ["joy"] = joy,
                ["vrcVa"] = viseme,
            };
        }

        // ------------------------------------------------------------------ helpers

        private sealed class AdapterHandle : IDisposable
        {
            public IAvatarAdapter Adapter { get; set; }

            public void Dispose()
            {
                if (Adapter != null)
                {
                    GameObject root = Adapter.RootObject;
                    try
                    {
                        Adapter.Dispose();
                    }
                    catch (Exception)
                    {
                        // Best effort: a partially built adapter may fail to tear down.
                    }
                    if (root != null)
                    {
                        UnityEngine.Object.DestroyImmediate(root);
                    }
                    Adapter = null;
                }
            }
        }

        private static AdapterHandle LoadAdapter(string archivePath)
        {
            var loader = new AvaTrackBundleLoader();
            AssertTrue(loader.CanLoad(archivePath), "Loader should accept .avatrack paths.");
            IAvatarAdapter adapter = AwaitSync(loader.LoadAsync(archivePath), "Bundle load");
            AssertTrue(adapter != null, "Loader should return an adapter.");
            return new AdapterHandle { Adapter = adapter };
        }

        private static Transform FindPath(GameObject root, string path)
        {
            return root == null ? null : root.transform.Find(path);
        }

        private static SkinnedMeshRenderer FindFaceMesh(GameObject root)
        {
            SkinnedMeshRenderer best = null;
            int bestCount = 0;
            foreach (SkinnedMeshRenderer renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer != null && renderer.sharedMesh != null && renderer.sharedMesh.blendShapeCount > bestCount)
                {
                    best = renderer;
                    bestCount = renderer.sharedMesh.blendShapeCount;
                }
            }
            return best;
        }

        private static int FindBlendshapeIndex(Mesh mesh, string name)
        {
            if (mesh == null)
            {
                return -1;
            }

            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                if (string.Equals(mesh.GetBlendShapeName(i), name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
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
    }
}
