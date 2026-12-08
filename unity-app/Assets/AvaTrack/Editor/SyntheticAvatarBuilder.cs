using System;
using System.Collections.Generic;
using System.IO;
using AvaTrack.Core.Avatars;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvaTrack.Editor
{
    /// <summary>
    /// Builds a real, self-contained <c>.avatrack</c> fixture so the bundle path can be verified end
    /// to end: a humanoid prefab with ARKit blendshapes, an FX <see cref="AnimatorController"/>, a
    /// hair spring chain and a head collider are packed into a genuine AssetBundle and zipped up.
    ///
    /// Everything is generated into <c>Assets/AvaTrackFixtures/</c> (gitignored) and is safe to delete.
    /// </summary>
    public static class SyntheticAvatarBuilder
    {
        public const string FixtureFolder = "Assets/AvaTrackFixtures";
        public const string PrefabName = "AvaTrackTestAvatar";
        public const string ControllerName = "AvaTrackFX";
        public const string ParameterEars = "Ears";
        public const string ParameterTailWag = "TailWag";

        /// <summary>Number of ARKit blendshapes added; must clear FaceTierDetector.PerfectSyncThreshold.</summary>
        private const int ArkitShapeCount = 40;

        public static string PrefabPath => $"{FixtureFolder}/{PrefabName}.prefab";
        public static string ControllerPath => $"{FixtureFolder}/{ControllerName}.controller";
        public static string BundleOutputFolder => $"{FixtureFolder}/BundleOutput";
        public static string BundleFilePath => $"{BundleOutputFolder}/avatar.bundle";

        /// <summary>
        /// Creates (or rebuilds) the fixture assets, builds the AssetBundle, and writes the
        /// <c>.avatrack</c> archive. Returns the archive path.
        /// </summary>
        public static string BuildFixture(string archivePath)
        {
            if (!AssetDatabase.IsValidFolder(FixtureFolder))
            {
                AssetDatabase.CreateFolder("Assets", "AvaTrackFixtures");
            }

            GameObject root = CreateAvatarHierarchy(out SkinnedMeshRenderer faceRenderer, out Transform head);
            try
            {
                AssignHumanoid(root);

                AnimatorController controller = CreateController();
                Mesh mesh = SaveMesh(faceRenderer.sharedMesh);
                faceRenderer.sharedMesh = mesh;

                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                if (prefab == null)
                {
                    throw new InvalidOperationException("Failed to save the fixture prefab.");
                }

                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();

                BuildAssetBundle(prefab, controller);

                AvaTrackManifest manifest = BuildManifest(controller);
                byte[] bundleBytes = File.ReadAllBytes(BundleFilePath);
                AvaTrackArchive.Write(archivePath, manifest, previewPng: CreatePreviewPng(), bundleBytes: bundleBytes);

                return archivePath;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        // ------------------------------------------------------------------ scene graph

        private static GameObject CreateAvatarHierarchy(
            out SkinnedMeshRenderer faceRenderer,
            out Transform head)
        {
            var root = new GameObject(PrefabName);

            var animator = root.AddComponent<Animator>();
            animator.applyRootMotion = false;

            Transform hips = Bone(root.transform, "Hips", new Vector3(0f, 0.95f, 0f));

            Transform spine = Bone(hips, "Spine", new Vector3(0f, 0.10f, 0f));
            Transform chest = Bone(spine, "Chest", new Vector3(0f, 0.15f, 0f));
            Transform neck = Bone(chest, "Neck", new Vector3(0f, 0.18f, 0f));
            head = Bone(neck, "Head", new Vector3(0f, 0.10f, 0f));

            BuildArm(chest, true);
            BuildArm(chest, false);
            BuildLeg(hips, true);
            BuildLeg(hips, false);

            // Hair chain: root -> mid -> tip. The tip is consumed by UniVRM as the chain tail.
            Transform hairRoot = Bone(head, "Hair_root", new Vector3(0.08f, 0.02f, -0.04f));
            Transform hairMid = Bone(hairRoot, "Hair_mid", new Vector3(0f, -0.12f, 0.02f));
            Bone(hairMid, "Hair_tip", new Vector3(0f, -0.12f, 0.02f));

            // Face mesh lives on the head so the hierarchy is realistic.
            var faceGo = new GameObject("Face");
            faceGo.transform.SetParent(head, false);
            faceRenderer = faceGo.AddComponent<SkinnedMeshRenderer>();
            faceRenderer.sharedMesh = CreateBlendshapeMesh();
            faceRenderer.bones = new[] { hips };
            faceRenderer.sharedMesh.bindposes = new[] { Matrix4x4.identity };

            return root;
        }

        private static void BuildArm(Transform chest, bool isRight)
        {
            string side = isRight ? "Right" : "Left";
            float sign = isRight ? -1f : 1f;

            Transform shoulder = Bone(chest, $"{side}Shoulder", new Vector3(sign * 0.04f, 0.12f, 0f));
            Transform upperArm = Bone(shoulder, $"{side}UpperArm", new Vector3(sign * 0.10f, 0f, 0f));
            Transform lowerArm = Bone(upperArm, $"{side}LowerArm", new Vector3(sign * 0.26f, 0f, 0f));
            Transform hand = Bone(lowerArm, $"{side}Hand", new Vector3(sign * 0.24f, 0f, 0f));

            string[] fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
            for (int f = 0; f < fingers.Length; f++)
            {
                float z = 0.02f - f * 0.01f;
                Transform proximal = Bone(hand, $"{side}{fingers[f]}Proximal", new Vector3(sign * 0.03f, 0f, z));
                Transform intermediate = Bone(proximal, $"{side}{fingers[f]}Intermediate", new Vector3(sign * 0.03f, 0f, 0f));
                Bone(intermediate, $"{side}{fingers[f]}Distal", new Vector3(sign * 0.025f, 0f, 0f));
            }
        }

        private static void BuildLeg(Transform hips, bool isRight)
        {
            string side = isRight ? "Right" : "Left";
            float sign = isRight ? -1f : 1f;

            Transform upperLeg = Bone(hips, $"{side}UpperLeg", new Vector3(sign * 0.09f, -0.02f, 0f));
            Transform lowerLeg = Bone(upperLeg, $"{side}LowerLeg", new Vector3(0f, -0.42f, 0f));
            Transform foot = Bone(lowerLeg, $"{side}Foot", new Vector3(0f, -0.40f, 0f));
            Bone(foot, $"{side}Toes", new Vector3(0f, -0.05f, 0.10f));
        }

        private static Transform Bone(Transform parent, string name, Vector3 localPosition)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            return go.transform;
        }

        // ------------------------------------------------------------------ humanoid

        /// <summary>
        /// Assigns a UniHumanoid bone map rather than building a Mecanim humanoid Avatar.
        /// UniHumanoid resolves bones by transform reference and does not require
        /// <c>Animator.isHuman</c>, which keeps the fixture small and deterministic.
        /// Bone GameObjects are named exactly like the <see cref="HumanBodyBones"/> entries.
        /// </summary>
        private static void AssignHumanoid(GameObject root)
        {
            var humanoid = root.AddComponent<UniHumanoid.Humanoid>();

            var lookups = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (!lookups.ContainsKey(child.name))
                {
                    lookups[child.name] = child;
                }
            }

            var bones = new List<(HumanBodyBones, Transform)>();
            foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (bone == HumanBodyBones.LastBone)
                {
                    continue;
                }

                if (lookups.TryGetValue(bone.ToString(), out Transform transform))
                {
                    bones.Add((bone, transform));
                }
            }

            humanoid.AssignBones(bones);
        }
        // ------------------------------------------------------------------ assets

        /// <summary>512x512 transparent PNG, matching docs/04 §2's preview entry.</summary>
        private static byte[] CreatePreviewPng()
        {
            const int size = 512;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var pixels = new Color32[size * size];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = new Color32(0, 0, 0, 0);
            }

            texture.SetPixels32(pixels);
            texture.Apply(false);
            byte[] png = texture.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(texture);
            return png;
        }

        private static Mesh CreateBlendshapeMesh()
        {
            var mesh = new Mesh { name = "AvaTrackFaceMesh" };
            mesh.vertices = new[]
            {
                new Vector3(-0.1f, 0f, 0.1f),
                new Vector3(0.1f, 0f, 0.1f),
                new Vector3(-0.1f, 0.2f, 0.1f),
                new Vector3(0.1f, 0.2f, 0.1f),
            };
            mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            mesh.RecalculateBounds();

            // Enough ARKit shapes to be detected as Perfect Sync.
            for (int i = 0; i < ArkitShapeCount; i++)
            {
                var shape = (AvaTrack.Core.Tracking.ArkitBlendshape)i;
                string name = AvaTrack.Core.Tracking.ArkitBlendshapeNames.GetCanonicalName(shape);
                mesh.AddBlendShapeFrame(name, 100f, new[] { Vector3.up * 0.01f, Vector3.up * 0.01f, Vector3.zero, Vector3.zero }, null, null);
            }

            // Plus stock names, so a non-PerfectSync fallback is still testable on the same mesh.
            foreach (string stock in new[] { "Blink_L", "Blink_R", "Joy", "Angry", "Sorrow", "Fun", "A", "I", "U", "E", "O" })
            {
                mesh.AddBlendShapeFrame(stock, 100f, new[] { Vector3.left * 0.01f, Vector3.left * 0.01f, Vector3.zero, Vector3.zero }, null, null);
            }

            return mesh;
        }

        private static Mesh SaveMesh(Mesh runtimeMesh)
        {
            string path = $"{FixtureFolder}/AvaTrackFaceMesh.asset";
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing != null)
            {
                AssetDatabase.DeleteAsset(path);
            }

            AssetDatabase.CreateAsset(runtimeMesh, path);
            return AssetDatabase.LoadAssetAtPath<Mesh>(path);
        }

        private static AnimatorController CreateController()
        {
            AnimatorController existing = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
            if (existing != null)
            {
                AssetDatabase.DeleteAsset(ControllerPath);
            }

            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
            controller.AddParameter(ParameterEars, AnimatorControllerParameterType.Bool);
            controller.AddParameter(ParameterTailWag, AnimatorControllerParameterType.Float);
            return controller;
        }

        private static void BuildAssetBundle(GameObject prefab, AnimatorController controller)
        {
            Directory.CreateDirectory(BundleOutputFolder);

            var build = new AssetBundleBuild
            {
                assetBundleName = "avatar.bundle",
                // The controller is listed explicitly because the prefab's Animator is left empty;
                // the adapter binds it from manifest.expressions.fxControllerPath.
                assetNames = new[]
                {
                    AssetDatabase.GetAssetPath(prefab),
                    AssetDatabase.GetAssetPath(controller),
                },
            };

            AssetBundleManifest result = BuildPipeline.BuildAssetBundles(
                BundleOutputFolder,
                new[] { build },
                BuildAssetBundleOptions.UncompressedAssetBundle | BuildAssetBundleOptions.ForceRebuildAssetBundle,
                BuildTarget.StandaloneWindows64);

            if (result == null || !File.Exists(BundleFilePath))
            {
                throw new InvalidOperationException($"AssetBundle build produced no 'avatar.bundle' in {BundleOutputFolder}.");
            }
        }

        private static AvaTrackManifest BuildManifest(AnimatorController controller)
        {
            var manifest = new AvaTrackManifest
            {
                AvatarId = "synthetic-avatar",
                DisplayName = "Synthetic AvaTrack Avatar",
                Author = "AvaTrack verification",
                ExportedAtUtc = DateTime.UtcNow.ToString("o"),
                ExporterVersion = "0.2.0-synthetic",
                SourceUnityVersion = Application.unityVersion,
                RenderPipeline = "BuiltIn",
                PrefabAssetPath = PrefabPath,
                Capabilities = new AvaTrackCapabilities
                {
                    PerfectSync = true,
                    VrmDefault = true,
                    EyeBones = false,
                    FxAnimator = true,
                    HasHandColliders = false,
                    ShadersDetected = new List<string> { "Standard" },
                },
                FaceMapping = new AvaTrackFaceMapping
                {
                    PrimaryMeshPath = "Hips/Spine/Chest/Neck/Head/Face",
                    DetectedTier = "PerfectSync",
                    BlendshapeCount = ArkitShapeCount,
                },
            };

            manifest.SpringBones.Chains.Add(new AvaTrackSpringChain
            {
                Name = "Hair",
                RootBonePath = "Hips/Spine/Chest/Neck/Head/Hair_root",
                StiffnessForce = 0.8f,
                DragForce = 0.4f,
                // Deliberately strong so the verification can observe movement quickly.
                GravityPower = 1.0f,
                HitRadius = 0.02f,
            });

            manifest.SpringBones.Colliders.Add(new AvaTrackSpringCollider
            {
                BonePath = "Hips/Spine/Chest/Neck/Head",
                Shape = "Sphere",
                Radius = 0.09f,
                Offset = new[] { 0f, 0.05f, 0f },
            });

            manifest.Expressions.FxControllerPath = AssetDatabase.GetAssetPath(controller);
            manifest.Expressions.Parameters.Add(new AvaTrackExpressionParameter
            {
                Name = ParameterEars,
                ValueType = "Bool",
                DefaultValue = 0f,
                Saved = true,
            });
            manifest.Expressions.Parameters.Add(new AvaTrackExpressionParameter
            {
                Name = ParameterTailWag,
                ValueType = "Float",
                DefaultValue = 0f,
                Saved = true,
            });
            manifest.Expressions.MenuItems.Add(new AvaTrackMenuItem
            {
                Name = "Ears",
                ControlType = "Toggle",
                ParameterName = ParameterEars,
                Value = 1f,
            });
            manifest.Expressions.MenuItems.Add(new AvaTrackMenuItem
            {
                Name = "Tail Wag",
                ControlType = "RadialPuppet",
                ParameterName = ParameterTailWag,
                Value = 1f,
            });

            return manifest;
        }
    }
}
