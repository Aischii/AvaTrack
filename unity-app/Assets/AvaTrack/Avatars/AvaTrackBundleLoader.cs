using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// Loads VRChat avatars from <c>.avatrack</c> archives: reads the ZIP, mounts <c>avatar.bundle</c>,
    /// instantiates the prefab named by the manifest, and wraps it in an
    /// <see cref="AvaTrackBundleAdapter"/>.
    /// </summary>
    public sealed class AvaTrackBundleLoader : IAvatarLoader
    {
        public const string Extension = ".avatrack";

        private readonly bool _includeHandColliders;

        public AvaTrackBundleLoader(bool includeHandColliders = true)
        {
            _includeHandColliders = includeHandColliders;
        }

        public bool CanLoad(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            return string.Equals(Path.GetExtension(filePath), Extension, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Loads the archive and builds the adapter. All Unity object creation happens on the calling
        /// (main) thread; the returned task is already complete, matching the other loaders.
        /// </summary>
        public Task<IAvatarAdapter> LoadAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (!CanLoad(filePath))
            {
                throw new NotSupportedException($"Not an .avatrack archive: {filePath}");
            }

            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("Archive not found.", filePath);
            }

            cancellationToken.ThrowIfCancellationRequested();

            AvaTrackArchive archive = AvaTrackArchive.Open(filePath);
            byte[] bundleBytes = archive.BundleBytes;
            AvaTrackManifest manifest = archive.Manifest;
            IReadOnlyList<string> warnings = archive.Warnings;
            archive.Dispose();

            foreach (string warning in warnings)
            {
                Debug.LogWarning($"[AvaTrackBundleLoader] {Path.GetFileName(filePath)}: {warning}");
            }

            AssetBundle bundle = LoadBundle(bundleBytes, Path.GetFileNameWithoutExtension(filePath));
            if (bundle == null)
            {
                throw new AvaTrackArchiveException($"Could not mount avatar.bundle from '{filePath}'.");
            }

            GameObject instance = null;
            try
            {
                GameObject prefab = ResolvePrefab(bundle, manifest.PrefabAssetPath);
                if (prefab == null)
                {
                    throw new AvaTrackArchiveException(
                        $"Bundle in '{filePath}' contains no prefab " +
                        $"(manifest.prefabAssetPath = '{manifest.PrefabAssetPath}').");
                }

                instance = UnityEngine.Object.Instantiate(prefab);
                instance.name = string.IsNullOrWhiteSpace(manifest.DisplayName)
                    ? prefab.name
                    : manifest.DisplayName;

                FaceTierDetection detection = DetectFaceTier(instance, manifest);

                return Task.FromResult<IAvatarAdapter>(
                    new AvaTrackBundleAdapter(bundle, instance, manifest, detection));
            }
            catch
            {
                if (instance != null)
                {
                    UnityEngine.Object.DestroyImmediate(instance);
                }
                bundle.Unload(true);
                throw;
            }
        }

        /// <summary>
        /// Mounts the bundle from memory. The archive already holds the bytes, so this avoids a temp
        /// file; a temp file is used only if the in-memory mount fails.
        /// </summary>
        private static AssetBundle LoadBundle(byte[] bundleBytes, string bundleName)
        {
            if (bundleBytes == null || bundleBytes.Length == 0)
            {
                return null;
            }

            try
            {
                AssetBundle fromMemory = AssetBundle.LoadFromMemory(bundleBytes);
                if (fromMemory != null)
                {
                    return fromMemory;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AvaTrackBundleLoader] LoadFromMemory failed ({ex.Message}); falling back to a temp file.");
            }

            string tempPath = Path.Combine(
                Path.GetTempPath(),
                "AvaTrack",
                $"{bundleName}_{Guid.NewGuid():N}.bundle");

            Directory.CreateDirectory(Path.GetDirectoryName(tempPath));
            File.WriteAllBytes(tempPath, bundleBytes);

            return AssetBundle.LoadFromFile(tempPath);
        }

        private static GameObject ResolvePrefab(AssetBundle bundle, string prefabAssetPath)
        {
            if (!string.IsNullOrWhiteSpace(prefabAssetPath))
            {
                string assetName = Path.GetFileNameWithoutExtension(prefabAssetPath);
                GameObject byManifestPath = bundle.LoadAsset<GameObject>(assetName);
                if (byManifestPath != null)
                {
                    return byManifestPath;
                }
            }

            foreach (GameObject candidate in bundle.LoadAllAssets<GameObject>())
            {
                if (candidate != null)
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// Prefers what the mesh actually proves; the manifest only fills in tiers the mesh cannot show
        /// (for example VRCFT support implemented purely as FX parameters).
        /// </summary>
        public static FaceTierDetection DetectFaceTier(GameObject instance, AvaTrackManifest manifest)
        {
            var arkit = new Dictionary<ArkitBlendshape, BlendshapeSlot>();
            var named = new Dictionary<string, BlendshapeSlot>(StringComparer.Ordinal);
            BlendshapeSlot.FindPrimaryFaceMesh(instance, arkit, named);

            var allNames = new List<string>(arkit.Count + named.Count);
            foreach (ArkitBlendshape shape in arkit.Keys)
            {
                allNames.Add(ArkitBlendshapeNames.GetCanonicalName(shape));
            }
            foreach (string key in named.Keys)
            {
                allNames.Add(key);
            }

            FaceTierDetection detection = FaceTierDetector.Detect(allNames);

            if (manifest?.Capabilities != null && manifest.Capabilities.Vrcft)
            {
                detection = new FaceTierDetection(
                    detection.Capabilities | FaceTrackingCapability.Vrcft,
                    detection.MatchedArkitCount,
                    detection.MatchedVrcftMarkerCount,
                    detection.TotalBlendshapeCount,
                    detection.PrimaryMeshPath);
            }

            return detection;
        }
    }
}
