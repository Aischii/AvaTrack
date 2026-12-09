using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using AvaTrack.Exporter.Editor.Export;
using AvaTrack.Exporter.Editor.Sdk;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Object = UnityEngine.Object;

namespace AvaTrack.Exporter.Tests
{
    /// <summary>
    /// Builds a synthetic VRChat avatar out of SDK stand-in components, runs the real exporter on it, and
    /// checks the archive, manifest, preview and bundle. The exporter itself only sees the SDK through
    /// reflection, so this also proves the reflection path. Writes ExporterSample.avatrack for the Unity 6
    /// interop suite (unity-app: AvaTrack.Editor.M2ExporterInteropSuite).
    /// </summary>
    public static class ExporterVerificationSuite
    {
        private const string AssetFolder = "Assets/__AvaTrackExporterTestAssets";

        private static readonly List<string> Passed = new List<string>();
        private static readonly List<string> Failed = new List<string>();

        public static string ArtifactsDir =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "artifacts", "verification"));

        public static string SamplePath => Path.Combine(ArtifactsDir, "ExporterSample.avatrack");

        [MenuItem("AvaTrack/Verification/Run Exporter Suite")]
        public static void RunAll()
        {
            Passed.Clear();
            Failed.Clear();
            GameObject avatar = null;
            int exitCode = 1;

            try
            {
                Directory.CreateDirectory(ArtifactsDir);
                avatar = BuildSyntheticAvatar();
                Run(avatar);
                exitCode = Failed.Count == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Fail("Unhandled exception: " + ex);
            }
            finally
            {
                if (avatar != null)
                {
                    Object.DestroyImmediate(avatar);
                }
                AssetDatabase.DeleteAsset(AssetFolder);
                WriteReport();
                Debug.Log($"[ExporterVerificationSuite] passed={Passed.Count} failed={Failed.Count}");
                foreach (string f in Failed)
                {
                    Debug.LogError("[ExporterVerificationSuite] FAIL " + f);
                }

                if (Application.isBatchMode)
                {
                    EditorApplication.Exit(Failed.Count == 0 && exitCode == 0 ? 0 : 1);
                }
            }
        }

        private static void Run(GameObject avatar)
        {
            Check(VrcSdkBridge.IsSdkPresent, "reflection finds VRCAvatarDescriptor");
            Check(typeof(AvaTrackAvatarExporter).Assembly.GetReferencedAssemblies()
                    .All(a => a.Name != "AvaTrack.Exporter.SdkStubs"),
                "exporter assembly has no compile-time SDK reference");

            int sourceComponentsBefore = avatar.GetComponentsInChildren<Component>(true).Length;

            ExportResult result = AvaTrackAvatarExporter.Export(avatar, new ExportOptions
            {
                OutputPath = SamplePath,
                DisplayName = "Exporter Sample",
                Author = "AvaTrack Verification",
            });

            Check(avatar.GetComponent<VRCAvatarDescriptor>() != null
                  && avatar.GetComponentsInChildren<Component>(true).Length == sourceComponentsBefore,
                "source avatar untouched (non-destructive)");
            Check(!AssetDatabase.IsValidFolder("Assets/__AvaTrackExportTemp"), "temp export folder cleaned up");
            Check(result.UsedVrcSdk, "descriptor read via reflection");

            ExportManifest m = result.Manifest;
            Check(m.AvatarId.StartsWith("vrc-") && m.AvatarId.Length == 20, $"stable avatarId format ({m.AvatarId})");
            Check(m.AvatarId == AvaTrackAvatarExporter.StableAvatarId(avatar), "avatarId is deterministic");

            Check(m.DetectedTier == "PerfectSync" && m.PerfectSync, $"face tier PerfectSync ({m.DetectedTier})");
            Check(m.BlendshapeCount == 52 + 15, $"blendshape count 67 ({m.BlendshapeCount})");
            Check(m.PrimaryMeshPath == "Body", $"primary mesh path 'Body' ({m.PrimaryMeshPath})");
            Check(m.VisemeBlendshapes.Count == 15 && m.VisemeBlendshapes["aa"] == "vrc.v_aa", "15 visemes mapped, aa -> vrc.v_aa");
            Check(m.EyeBones, "eye bones from descriptor");
            Check(m.ShadersDetected.Contains("lilToon"), $"shaders detected [{string.Join(", ", m.ShadersDetected)}]");

            // Hair root has two strands -> two chains; tail is one chain.
            Check(m.Chains.Count == 3, $"3 spring chains (hair split per strand + tail) ({m.Chains.Count})");
            ExportManifest.Chain strandA = m.Chains.FirstOrDefault(c => c.RootBonePath.EndsWith("HairRoot/StrandA"));
            Check(strandA != null, "hair strand chain rooted at the strand, not the shared hair root");
            ExportManifest.Chain tail = m.Chains.FirstOrDefault(c => c.RootBonePath.EndsWith("Tail1"));
            Check(tail != null && Mathf.Approximately(tail.StiffnessForce, PhysBoneConverter.ToStiffness(0.4f, 0f, 0f)),
                "tail stiffness = pull * 2");
            Check(tail != null && Mathf.Approximately(tail.DragForce, PhysBoneConverter.ToDrag(0.6f)), "tail drag from spring");
            Check(tail != null && Mathf.Approximately(tail.GravityPower, -0.2f), "negative gravity preserved");
            Check(strandA != null && Mathf.Approximately(strandA.HitRadius, 0.02f), $"hit radius ({strandA?.HitRadius})");
            Check(m.ApproximationWarnings.Any(w => w.Contains("gravityFalloff")), "gravityFalloff approximation reported");

            Check(m.Colliders.Count == 2, $"2 colliders ({m.Colliders.Count})");
            ExportManifest.Collider capsule = m.Colliders.FirstOrDefault(c => c.Shape == "Capsule");
            Check(capsule != null && capsule.Tail != null
                  && Mathf.Approximately(capsule.Tail[1] - capsule.Offset[1], 0.2f),
                "capsule converted to offset/tail segment");

            Check(m.FxAnimator && m.FxControllerPath.EndsWith("TestFX.controller"), "FX controller recorded");
            Check(m.Parameters.Count == 2 && m.Parameters[0].ValueType == "Bool" && m.Parameters[0].DefaultValue == 1f,
                "expression parameters (Ears Bool=1, TailWag Float)");
            Check(m.MenuItems.Count == 2 && m.MenuItems[0].ControlType == "Toggle" && m.MenuItems[0].ParameterName == "Ears",
                "menu toggle 'Ears'");
            Check(m.MenuItems.Count == 2 && m.MenuItems[1].SubMenu != null && m.MenuItems[1].SubMenu.Count == 1
                  && m.MenuItems[1].SubMenu[0].ControlType == "RadialPuppet"
                  && m.MenuItems[1].SubMenu[0].ParameterName == "TailWag",
                "submenu with radial puppet on subParameter 'TailWag'");

            Check(result.StrippedComponents.Contains(typeof(VRCAvatarDescriptor).FullName)
                  && result.StrippedComponents.Contains(typeof(VRCPhysBone).FullName),
                $"VRChat components stripped [{string.Join(", ", result.StrippedComponents)}]");

            VerifyArchive(m);
        }

        private static void VerifyArchive(ExportManifest m)
        {
            Check(File.Exists(SamplePath), "archive written");
            using (ZipArchive zip = ZipFile.OpenRead(SamplePath))
            {
                var names = zip.Entries.Select(e => e.FullName).OrderBy(n => n).ToArray();
                Check(names.SequenceEqual(new[] { "avatar.bundle", "manifest.json", "preview.png" }),
                    $"archive entries [{string.Join(", ", names)}]");

                string json = ReadText(zip.GetEntry("manifest.json"));
                Check(json.Contains("\"schemaVersion\": \"1.0.0\"") && json.Contains("\"renderPipeline\": \"BuiltIn\"")
                      && json.Contains("\"bundleEntry\": \"avatar.bundle\""),
                    "manifest fixed fields");
                Check(BalancedJson(json), "manifest JSON brackets balanced");

                byte[] png = ReadBytes(zip.GetEntry("preview.png"));
                var tex = new Texture2D(2, 2);
                bool decoded = tex.LoadImage(png);
                Check(decoded && tex.width == 512 && tex.height == 512, $"preview.png 512x512 ({tex.width}x{tex.height})");
                Color32[] px = tex.GetPixels32();
                Check(px[0].a == 0, "preview corner is transparent");
                Check(px.Any(p => p.a > 200), "preview contains the avatar");
                Object.DestroyImmediate(tex);

                byte[] bundleBytes = ReadBytes(zip.GetEntry("avatar.bundle"));
                AssetBundle bundle = AssetBundle.LoadFromMemory(bundleBytes);
                Check(bundle != null, $"bundle loads ({bundleBytes.Length} bytes)");
                if (bundle == null)
                {
                    return;
                }

                try
                {
                    GameObject prefab = bundle.LoadAsset<GameObject>(Path.GetFileNameWithoutExtension(m.PrefabAssetPath));
                    Check(prefab != null, "prefab resolves by manifest name");
                    if (prefab != null)
                    {
                        Check(prefab.GetComponentsInChildren<MonoBehaviour>(true).Length == 0, "bundled prefab has no scripts");
                        Animator animator = prefab.GetComponent<Animator>();
                        Check(animator != null && animator.runtimeAnimatorController != null
                              && animator.runtimeAnimatorController.name == "TestFX",
                            "FX controller bound on bundled Animator");
                        var body = prefab.transform.Find("Body")?.GetComponent<SkinnedMeshRenderer>();
                        Check(body != null && body.sharedMesh != null && body.sharedMesh.blendShapeCount == 67,
                            "bundled face mesh keeps 67 blendshapes");
                        Check(body != null && body.sharedMaterial != null && body.sharedMaterial.shader.name == "lilToon",
                            "lilToon material bundled");
                    }
                    Check(bundle.LoadAsset<RuntimeAnimatorController>("TestFX") != null, "FX controller resolves by manifest name");
                }
                finally
                {
                    bundle.Unload(true);
                }
            }
        }

        // ---- Synthetic avatar -------------------------------------------------------------------

        private static GameObject BuildSyntheticAvatar()
        {
            if (!AssetDatabase.IsValidFolder(AssetFolder))
            {
                AssetDatabase.CreateFolder("Assets", AssetFolder.Substring("Assets/".Length));
            }

            var root = new GameObject("SyntheticVrcAvatar");
            root.AddComponent<Animator>();

            // Face mesh: 52 ARKit + 15 VRChat visemes.
            Shader shader = Shader.Find("lilToon") ?? Shader.Find("Standard");
            var material = new Material(shader) { name = "TestBody" };
            AssetDatabase.CreateAsset(material, $"{AssetFolder}/TestBody.mat");

            var primitive = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            Mesh mesh = Object.Instantiate(primitive.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(primitive);
            mesh.name = "TestBodyMesh";
            var zero = new Vector3[mesh.vertexCount];
            var bump = new Vector3[mesh.vertexCount];
            for (int i = 0; i < bump.Length; i++) bump[i] = Vector3.forward * 0.01f;
            foreach (string name in FaceTierScanner.ArkitNames) mesh.AddBlendShapeFrame(name, 100f, bump, zero, zero);
            string[] visemes = { "sil", "pp", "ff", "th", "dd", "kk", "ch", "ss", "nn", "rr", "aa", "e", "ih", "oh", "ou" };
            string[] visemeShapes = visemes.Select(v => "vrc.v_" + v).ToArray();
            foreach (string name in visemeShapes) mesh.AddBlendShapeFrame(name, 100f, bump, zero, zero);
            AssetDatabase.CreateAsset(mesh, $"{AssetFolder}/TestBodyMesh.asset");

            var body = new GameObject("Body");
            body.transform.SetParent(root.transform, false);
            body.transform.localPosition = new Vector3(0f, 1f, 0f);
            var smr = body.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.sharedMaterial = material;
            smr.localBounds = new Bounds(Vector3.zero, new Vector3(1f, 2f, 1f));

            Transform hips = Child(root.transform, "Armature/Hips", new Vector3(0f, 1f, 0f));
            Transform head = Child(hips, "Spine/Head", new Vector3(0f, 0.3f, 0f));
            Transform leftEye = Child(head, "LeftEye", new Vector3(-0.03f, 0.05f, 0.08f));
            Transform rightEye = Child(head, "RightEye", new Vector3(0.03f, 0.05f, 0.08f));
            Transform hairRoot = Child(head, "HairRoot", new Vector3(0f, 0.1f, 0f));
            Child(hairRoot, "StrandA/A1/A2", new Vector3(-0.05f, -0.05f, 0f));
            Child(hairRoot, "StrandB/B1/B2", new Vector3(0.05f, -0.05f, 0f));
            Transform tail1 = Child(hips, "Tail1/Tail2/Tail3", new Vector3(0f, 0f, -0.1f));
            tail1 = hips.Find("Tail1");

            var ears = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ears.name = "Ears";
            Object.DestroyImmediate(ears.GetComponent<BoxCollider>());
            ears.transform.SetParent(head, false);
            ears.transform.localScale = Vector3.one * 0.1f;
            ears.GetComponent<Renderer>().sharedMaterial = material;

            // PhysBones and colliders.
            var headCollider = head.gameObject.AddComponent<VRCPhysBoneCollider>();
            headCollider.shapeType = VRC.Dynamics.VRCPhysBoneColliderBase.ShapeType.Sphere;
            headCollider.radius = 0.1f;

            var hipCollider = hips.gameObject.AddComponent<VRCPhysBoneCollider>();
            hipCollider.shapeType = VRC.Dynamics.VRCPhysBoneColliderBase.ShapeType.Capsule;
            hipCollider.radius = 0.1f;
            hipCollider.height = 0.4f;

            var hair = hairRoot.gameObject.AddComponent<VRCPhysBone>();
            hair.rootTransform = hairRoot;
            hair.pull = 0.2f;
            hair.spring = 0.3f;
            hair.radius = 0.02f;
            hair.colliders.Add(headCollider);

            var tail = tail1.gameObject.AddComponent<VRCPhysBone>();
            tail.rootTransform = tail1;
            tail.pull = 0.4f;
            tail.spring = 0.6f;
            tail.gravity = -0.2f;
            tail.gravityFalloff = 0.5f;
            tail.radius = 0.03f;
            tail.colliders.Add(hipCollider);

            // FX controller toggling the ears.
            AnimatorController fx = AnimatorController.CreateAnimatorControllerAtPath($"{AssetFolder}/TestFX.controller");
            fx.AddParameter("Ears", AnimatorControllerParameterType.Bool);
            fx.AddParameter("TailWag", AnimatorControllerParameterType.Float);
            AnimationClip earsOn = ActiveClip("EarsOn", 1f);
            AnimationClip earsOff = ActiveClip("EarsOff", 0f);
            AnimatorStateMachine sm = fx.layers[0].stateMachine;
            AnimatorState on = sm.AddState("On");
            on.motion = earsOn;
            AnimatorState off = sm.AddState("Off");
            off.motion = earsOff;
            sm.defaultState = on;
            on.AddTransition(off).AddCondition(AnimatorConditionMode.IfNot, 0f, "Ears");
            off.AddTransition(on).AddCondition(AnimatorConditionMode.If, 0f, "Ears");
            AssetDatabase.SaveAssets();

            // Menu & parameters.
            var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            parameters.parameters = new[]
            {
                new VRCExpressionParameters.Parameter { name = "Ears", valueType = VRCExpressionParameters.ValueType.Bool, defaultValue = 1f, saved = true },
                new VRCExpressionParameters.Parameter { name = "TailWag", valueType = VRCExpressionParameters.ValueType.Float, defaultValue = 0f, saved = false },
            };

            var subMenu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            subMenu.controls.Add(new VRCExpressionsMenu.Control
            {
                name = "Wag",
                type = VRCExpressionsMenu.Control.ControlType.RadialPuppet,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = string.Empty },
                subParameters = new[] { new VRCExpressionsMenu.Control.Parameter { name = "TailWag" } },
            });

            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            menu.controls.Add(new VRCExpressionsMenu.Control
            {
                name = "Ears",
                type = VRCExpressionsMenu.Control.ControlType.Toggle,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = "Ears" },
            });
            menu.controls.Add(new VRCExpressionsMenu.Control
            {
                name = "Tail",
                type = VRCExpressionsMenu.Control.ControlType.SubMenu,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = string.Empty },
                subMenu = subMenu,
            });

            var descriptor = root.AddComponent<VRCAvatarDescriptor>();
            descriptor.lipSync = VRCAvatarDescriptor.LipSyncStyle.VisemeBlendShape;
            descriptor.VisemeSkinnedMesh = smr;
            descriptor.VisemeBlendShapes = visemeShapes;
            descriptor.enableEyeLook = true;
            descriptor.customEyeLookSettings = new VRCAvatarDescriptor.CustomEyeLookSettings { leftEye = leftEye, rightEye = rightEye };
            descriptor.customizeAnimationLayers = true;
            descriptor.baseAnimationLayers = new[]
            {
                new VRCAvatarDescriptor.CustomAnimLayer { type = VRCAvatarDescriptor.AnimLayerType.Base, isDefault = true },
                new VRCAvatarDescriptor.CustomAnimLayer { type = VRCAvatarDescriptor.AnimLayerType.FX, animatorController = fx, isEnabled = true },
            };
            descriptor.expressionsMenu = menu;
            descriptor.expressionParameters = parameters;

            return root;
        }

        private static AnimationClip ActiveClip(string name, float value)
        {
            var clip = new AnimationClip { name = name };
            AnimationUtility.SetEditorCurve(clip,
                EditorCurveBinding.FloatCurve("Armature/Hips/Spine/Head/Ears", typeof(GameObject), "m_IsActive"),
                AnimationCurve.Constant(0f, 1f / 60f, value));
            AssetDatabase.CreateAsset(clip, $"{AssetFolder}/{name}.anim");
            return clip;
        }

        private static Transform Child(Transform parent, string path, Vector3 step)
        {
            Transform current = parent;
            foreach (string part in path.Split('/'))
            {
                var go = new GameObject(part);
                go.transform.SetParent(current, false);
                go.transform.localPosition = step;
                current = go.transform;
            }
            return current;
        }

        // ---- Helpers ------------------------------------------------------------------------------

        private static void Check(bool condition, string label)
        {
            (condition ? Passed : Failed).Add(label);
        }

        private static void Fail(string label) => Failed.Add(label);

        private static string ReadText(ZipArchiveEntry entry) => Encoding.UTF8.GetString(ReadBytes(entry));

        private static byte[] ReadBytes(ZipArchiveEntry entry)
        {
            using (Stream s = entry.Open())
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static bool BalancedJson(string json)
        {
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') { if (--depth < 0) return false; }
            }
            return depth == 0 && !inString;
        }

        private static void WriteReport()
        {
            var w = new JsonWriter();
            w.BeginObject();
            w.Prop("suite", "ExporterVerificationSuite");
            w.Prop("unityVersion", Application.unityVersion);
            w.Prop("passed", Passed.Count);
            w.Prop("failed", Failed.Count);
            w.Prop("sample", SamplePath);
            w.Key("failures");
            w.StringArray(Failed);
            w.Key("checks");
            w.StringArray(Passed);
            w.EndObject();
            File.WriteAllText(Path.Combine(ArtifactsDir, "exporter-verification.json"), w.ToString());
        }
    }
}
