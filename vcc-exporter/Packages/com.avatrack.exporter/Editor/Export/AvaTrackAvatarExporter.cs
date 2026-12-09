using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AvaTrack.Exporter.Editor.Sdk;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using CompressionLevel = System.IO.Compression.CompressionLevel;

namespace AvaTrack.Exporter.Editor.Export
{
    public sealed class ExportOptions
    {
        /// <summary>Full path of the <c>.avatrack</c> file to write.</summary>
        public string OutputPath;

        /// <summary>Optional; defaults to the avatar GameObject name.</summary>
        public string DisplayName;

        public string Author = string.Empty;

        /// <summary>Optional; defaults to a stable hash of the source prefab/scene object.</summary>
        public string AvatarIdOverride;

        public bool RenderPreview = true;
        public int PreviewSize = 512;
    }

    public sealed class ExportResult
    {
        public string ArchivePath;
        public ExportManifest Manifest;
        public long BundleBytes;
        public int PreviewBytes;
        public List<string> StrippedComponents = new List<string>();
        public List<string> Warnings = new List<string>();
        public bool UsedVrcSdk;
    }

    /// <summary>
    /// The docs/04 §3 pipeline: read VRChat metadata from the original, clone it, strip every script,
    /// bind the FX controller, save a temp prefab, render the preview, build a Windows x64 BiRP bundle,
    /// and zip <c>manifest.json</c> + <c>preview.png</c> + <c>avatar.bundle</c>. The source avatar is never modified.
    /// </summary>
    public static class AvaTrackAvatarExporter
    {
        public const string ExporterVersion = "0.2.0";
        private const string TempRoot = "Assets/__AvaTrackExportTemp";
        private const int PreviewLayer = 31;

        private static readonly string[] VisemeKeys =
        {
            "sil", "PP", "FF", "TH", "DD", "kk", "CH", "SS", "nn", "RR", "aa", "E", "I", "O", "U",
        };

        public static ExportResult Export(GameObject avatarRoot, ExportOptions options)
        {
            if (avatarRoot == null) throw new ArgumentNullException(nameof(avatarRoot));
            if (options == null || string.IsNullOrWhiteSpace(options.OutputPath))
                throw new ArgumentException("ExportOptions.OutputPath is required.", nameof(options));
            if (EditorUtility.IsPersistent(avatarRoot))
                throw new ArgumentException("Select the avatar in a scene, not the prefab asset.", nameof(avatarRoot));

            var result = new ExportResult();
            var manifest = new ExportManifest
            {
                DisplayName = string.IsNullOrWhiteSpace(options.DisplayName) ? avatarRoot.name : options.DisplayName.Trim(),
                Author = options.Author ?? string.Empty,
                ExportedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ExporterVersion = ExporterVersion,
                SourceUnityVersion = Application.unityVersion,
            };
            manifest.AvatarId = string.IsNullOrWhiteSpace(options.AvatarIdOverride)
                ? StableAvatarId(avatarRoot)
                : options.AvatarIdOverride.Trim();
            result.Manifest = manifest;

            // 1. Read everything from the untouched original.
            Component descriptor = VrcSdkBridge.FindDescriptor(avatarRoot);
            result.UsedVrcSdk = descriptor != null;
            if (descriptor == null)
            {
                result.Warnings.Add(VrcSdkBridge.IsSdkPresent
                    ? "Selected object has no VRCAvatarDescriptor; exporting without FX, menu and viseme data."
                    : "VRChat SDK not found; exporting without FX, menu and viseme data.");
            }

            VrcSdkBridge.DescriptorData desc = VrcSdkBridge.ReadDescriptor(descriptor);
            ReadFace(avatarRoot, desc, manifest);
            ReadExpressions(desc, manifest, result);

            PhysBoneConverter.Convert(
                avatarRoot.transform,
                VrcSdkBridge.FindAll(avatarRoot, VrcSdkBridge.PhysBoneType),
                VrcSdkBridge.FindAll(avatarRoot, VrcSdkBridge.PhysBoneColliderType),
                manifest);

            Animator sourceAnimator = avatarRoot.GetComponent<Animator>();
            manifest.EyeBones = (desc.LeftEye != null && desc.RightEye != null)
                                || (sourceAnimator != null && sourceAnimator.isHuman
                                    && sourceAnimator.GetBoneTransform(HumanBodyBones.LeftEye) != null);
            manifest.HasHandColliders = HasHandColliders(sourceAnimator, avatarRoot.transform, manifest);
            manifest.ShadersDetected = avatarRoot.GetComponentsInChildren<Renderer>(true)
                .SelectMany(r => r.sharedMaterials)
                .Where(m => m != null && m.shader != null)
                .Select(m => m.shader.name)
                .Distinct()
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            // 2. Clone, strip, save.
            string tempFolder = $"{TempRoot}/{Guid.NewGuid():N}";
            GameObject clone = null;
            try
            {
                EnsureFolder(tempFolder);

                clone = Object.Instantiate(avatarRoot);
                clone.name = avatarRoot.name;
                clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                clone.SetActive(true);

                result.StrippedComponents = StripScripts(clone);

                Animator animator = clone.GetComponent<Animator>() ?? clone.AddComponent<Animator>();
                animator.applyRootMotion = false;
                if (desc.FxController != null)
                {
                    animator.runtimeAnimatorController = desc.FxController;
                }

                string prefabPath = $"{tempFolder}/AvaTrack_{SanitizeFileName(manifest.DisplayName)}.prefab";
                if (PrefabUtility.SaveAsPrefabAsset(clone, prefabPath) == null)
                {
                    throw new InvalidOperationException($"Could not save the export prefab at {prefabPath}.");
                }
                manifest.PrefabAssetPath = prefabPath;

                // 3. Preview from the stripped clone (before it is destroyed, after it is saved).
                byte[] preview = null;
                if (options.RenderPreview)
                {
                    try
                    {
                        preview = RenderPreview(clone, Mathf.Clamp(options.PreviewSize, 64, 2048));
                    }
                    catch (Exception ex)
                    {
                        result.Warnings.Add($"Preview render failed: {ex.Message}");
                    }
                }
                manifest.HasPreview = preview != null && preview.Length > 0;
                result.PreviewBytes = preview?.Length ?? 0;

                Object.DestroyImmediate(clone);
                clone = null;

                // 4. Bundle.
                byte[] bundle = BuildBundle(prefabPath, manifest.FxControllerPath);
                result.BundleBytes = bundle.LongLength;

                // 5. Archive.
                WriteArchive(options.OutputPath, manifest, preview, bundle);
                result.ArchivePath = Path.GetFullPath(options.OutputPath);
                result.Warnings.AddRange(manifest.ApproximationWarnings);
            }
            finally
            {
                if (clone != null)
                {
                    Object.DestroyImmediate(clone);
                }

                AssetDatabase.DeleteAsset(tempFolder);
                if (AssetDatabase.IsValidFolder(TempRoot) && AssetDatabase.FindAssets(string.Empty, new[] { TempRoot }).Length == 0)
                {
                    AssetDatabase.DeleteAsset(TempRoot);
                }
            }

            return result;
        }

        // ---- Metadata ----------------------------------------------------------------------------

        private static void ReadFace(GameObject root, VrcSdkBridge.DescriptorData desc, ExportManifest manifest)
        {
            SkinnedMeshRenderer face = FaceTierScanner.PickPrimary(root, desc.VisemeMesh);
            FaceTierScanner.Result tier = FaceTierScanner.Scan(face);
            manifest.PrimaryMeshPath = face != null ? PhysBoneConverter.PathFrom(root.transform, face.transform) : string.Empty;
            manifest.DetectedTier = tier.Tier;
            manifest.BlendshapeCount = tier.BlendshapeCount;
            manifest.PerfectSync = tier.PerfectSync;
            manifest.Vrcft = tier.Vrcft;
            manifest.VrmDefault = tier.VrmDefault;

            if (desc.LipSyncMode == "VisemeBlendShape" || desc.VisemeBlendShapes.Length > 0)
            {
                for (int i = 0; i < VisemeKeys.Length && i < desc.VisemeBlendShapes.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(desc.VisemeBlendShapes[i]))
                    {
                        manifest.VisemeBlendshapes[VisemeKeys[i]] = desc.VisemeBlendShapes[i];
                    }
                }
            }
        }

        private static void ReadExpressions(VrcSdkBridge.DescriptorData desc, ExportManifest manifest, ExportResult result)
        {
            if (desc.FxController != null)
            {
                manifest.FxAnimator = true;
                manifest.FxControllerPath = AssetDatabase.GetAssetPath(desc.FxController);
                if (string.IsNullOrEmpty(manifest.FxControllerPath))
                {
                    result.Warnings.Add("FX controller is not a saved asset; it will not be bundled.");
                    manifest.FxAnimator = false;
                }
            }

            foreach (VrcSdkBridge.ParameterData p in VrcSdkBridge.ReadParameters(desc.ExpressionParameters))
            {
                string type = p.ValueType == "Int" || p.ValueType == "Float" || p.ValueType == "Bool" ? p.ValueType : "Float";
                manifest.Parameters.Add(new ExportManifest.Parameter
                {
                    Name = p.Name,
                    ValueType = type,
                    DefaultValue = p.DefaultValue,
                    Saved = p.Saved,
                });
            }

            manifest.MenuItems = ReadMenu(desc.ExpressionsMenu, new HashSet<ScriptableObject>(), result);
        }

        private static readonly HashSet<string> KnownControlTypes = new HashSet<string>
        {
            "Button", "Toggle", "SubMenu", "TwoAxisPuppet", "FourAxisPuppet", "RadialPuppet",
        };

        private static List<ExportManifest.MenuItem> ReadMenu(ScriptableObject menu, HashSet<ScriptableObject> visiting, ExportResult result)
        {
            var items = new List<ExportManifest.MenuItem>();
            if (menu == null || !visiting.Add(menu))
            {
                return items;
            }

            foreach (VrcSdkBridge.MenuControlData control in VrcSdkBridge.ReadMenu(menu))
            {
                if (!KnownControlTypes.Contains(control.ControlType))
                {
                    result.Warnings.Add($"Menu control '{control.Name}' has unknown type '{control.ControlType}'; skipped.");
                    continue;
                }

                var item = new ExportManifest.MenuItem
                {
                    Name = control.Name,
                    ControlType = control.ControlType,
                    ParameterName = control.ParameterName,
                    Value = control.Value,
                };

                if (control.ControlType == "SubMenu")
                {
                    item.SubMenu = ReadMenu(control.SubMenu, visiting, result);
                }

                items.Add(item);
            }

            visiting.Remove(menu);
            return items;
        }

        private static bool HasHandColliders(Animator animator, Transform root, ExportManifest manifest)
        {
            if (animator == null || !animator.isHuman)
            {
                return false;
            }

            Transform left = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            Transform right = animator.GetBoneTransform(HumanBodyBones.RightHand);
            foreach (ExportManifest.Collider c in manifest.Colliders)
            {
                Transform bone = root.Find(c.BonePath);
                if (bone != null && ((left != null && bone.IsChildOf(left)) || (right != null && bone.IsChildOf(right))))
                {
                    return true;
                }
            }
            return false;
        }

        // ---- Clone preparation ------------------------------------------------------------------

        /// <summary>
        /// Removes every MonoBehaviour (VRChat SDK, tooling, missing scripts). The Unity 6 runtime loads only
        /// engine components, so anything script-backed would become a missing-script warning or a security hole.
        /// </summary>
        private static List<string> StripScripts(GameObject clone)
        {
            var removed = new SortedSet<string>(StringComparer.Ordinal);

            // Components can [RequireComponent] each other, so repeat until nothing more can be removed.
            for (int pass = 0; pass < 8; pass++)
            {
                bool any = false;
                foreach (MonoBehaviour behaviour in clone.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (behaviour == null)
                    {
                        continue;
                    }

                    string name = behaviour.GetType().FullName;
                    Object.DestroyImmediate(behaviour);
                    if (behaviour == null)
                    {
                        removed.Add(name);
                        any = true;
                    }
                }

                if (!any)
                {
                    break;
                }
            }

            foreach (Transform t in clone.GetComponentsInChildren<Transform>(true))
            {
                int missing = GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
                if (missing > 0)
                {
                    removed.Add("(missing script)");
                }
            }

            return removed.ToList();
        }

        // ---- Preview ------------------------------------------------------------------------------

        private static byte[] RenderPreview(GameObject avatar, int size)
        {
            var originalLayers = new Dictionary<GameObject, int>();
            foreach (Transform t in avatar.GetComponentsInChildren<Transform>(true))
            {
                originalLayers[t.gameObject] = t.gameObject.layer;
                t.gameObject.layer = PreviewLayer;
            }

            var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            var camGo = new GameObject("__AvaTrackPreviewCamera") { hideFlags = HideFlags.HideAndDontSave };
            var lightGo = new GameObject("__AvaTrackPreviewLight") { hideFlags = HideFlags.HideAndDontSave };
            Texture2D tex = null;
            RenderTexture previousActive = RenderTexture.active;

            try
            {
                Bounds bounds = WorldBounds(avatar);
                Animator animator = avatar.GetComponent<Animator>();
                Transform head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;

                Vector3 forward = avatar.transform.forward;
                Vector3 target;
                float frameHeight;
                if (head != null)
                {
                    // Front bust: head plus shoulders.
                    float height = Mathf.Max(0.5f, head.position.y - bounds.min.y);
                    frameHeight = height * 0.42f;
                    target = head.position - Vector3.up * frameHeight * 0.18f;
                }
                else
                {
                    frameHeight = Mathf.Max(bounds.size.y, Mathf.Max(bounds.size.x, bounds.size.z)) * 1.1f;
                    target = bounds.center;
                }

                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                cam.cullingMask = 1 << PreviewLayer;
                cam.fieldOfView = 20f;
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = 100f;
                cam.allowHDR = false;
                cam.allowMSAA = true;
                float distance = frameHeight * 0.5f / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                cam.transform.position = target + forward * distance;
                cam.transform.rotation = Quaternion.LookRotation(-forward, Vector3.up);
                cam.targetTexture = rt;

                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.1f;
                light.cullingMask = 1 << PreviewLayer;
                light.transform.rotation = Quaternion.LookRotation(-forward + Vector3.down * 0.5f + avatar.transform.right * 0.3f);

                cam.Render();

                RenderTexture.active = rt;
                tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                tex.Apply();
                return tex.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previousActive;
                foreach (KeyValuePair<GameObject, int> pair in originalLayers)
                {
                    if (pair.Key != null)
                    {
                        pair.Key.layer = pair.Value;
                    }
                }
                Object.DestroyImmediate(camGo);
                Object.DestroyImmediate(lightGo);
                if (tex != null) Object.DestroyImmediate(tex);
                rt.Release();
                Object.DestroyImmediate(rt);
            }
        }

        private static Bounds WorldBounds(GameObject root)
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                return new Bounds(root.transform.position + Vector3.up, Vector3.one);
            }

            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
            {
                b.Encapsulate(renderers[i].bounds);
            }
            return b;
        }

        // ---- Bundle & archive ---------------------------------------------------------------------

        private static byte[] BuildBundle(string prefabPath, string fxControllerPath)
        {
            var assets = new List<string> { prefabPath };
            if (!string.IsNullOrEmpty(fxControllerPath))
            {
                assets.Add(fxControllerPath);
            }

            string outDir = Path.GetFullPath(Path.Combine("Temp", "AvaTrackExport", Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(outDir);
            try
            {
                var builds = new[]
                {
                    new AssetBundleBuild
                    {
                        assetBundleName = ExportManifest.BundleEntry,
                        assetNames = assets.ToArray(),
                    },
                };

                AssetBundleManifest built = BuildPipeline.BuildAssetBundles(
                    outDir, builds, BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
                string bundlePath = Path.Combine(outDir, ExportManifest.BundleEntry);
                if (built == null || !File.Exists(bundlePath))
                {
                    throw new InvalidOperationException(
                        "AssetBundle build failed. Is 'Windows Build Support' installed for this Unity version?");
                }

                return File.ReadAllBytes(bundlePath);
            }
            finally
            {
                try { Directory.Delete(outDir, true); } catch (IOException) { }
            }
        }

        public static void WriteArchive(string archivePath, ExportManifest manifest, byte[] previewPng, byte[] bundle)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(archivePath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = archivePath + ".tmp";
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                WriteEntry(zip, ExportManifest.ManifestEntry, new UTF8Encoding(false).GetBytes(manifest.ToJson()));
                if (manifest.HasPreview)
                {
                    WriteEntry(zip, ExportManifest.PreviewEntry, previewPng);
                }
                // Bundle is already LZ4-compressed; storing it avoids paying for a second pass.
                WriteEntry(zip, ExportManifest.BundleEntry, bundle, CompressionLevel.NoCompression);
            }

            if (File.Exists(archivePath))
            {
                File.Delete(archivePath);
            }
            File.Move(tempPath, archivePath);
        }

        private static void WriteEntry(ZipArchive zip, string name, byte[] bytes, CompressionLevel level = CompressionLevel.Fastest)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name, level);
            using (Stream s = entry.Open())
            {
                s.Write(bytes, 0, bytes.Length);
            }
        }

        // ---- Helpers ------------------------------------------------------------------------------

        /// <summary>
        /// Same avatar → same id across re-exports, so collab rooms (M5) can match avatars by id.
        /// Keyed on the source prefab GUID when there is one, else on scene path + hierarchy path.
        /// </summary>
        public static string StableAvatarId(GameObject avatarRoot)
        {
            string key;
            string prefabPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(avatarRoot);
            if (!string.IsNullOrEmpty(prefabPath))
            {
                key = "prefab:" + AssetDatabase.AssetPathToGUID(prefabPath);
            }
            else
            {
                key = "scene:" + avatarRoot.scene.path + ":" + PhysBoneConverter.PathFrom(null, avatarRoot.transform);
            }

            using (var sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                var sb = new StringBuilder("vrc-");
                for (int i = 0; i < 8; i++)
                {
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
        }

        public static string SanitizeFileName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name ?? string.Empty)
            {
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            }
            return sb.Length == 0 ? "Avatar" : sb.ToString();
        }

        private static void EnsureFolder(string assetFolder)
        {
            string[] parts = assetFolder.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }
                current = next;
            }
        }
    }
}
