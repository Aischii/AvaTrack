using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Tracking;
using UniVRM10;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// Loads VRM 0.x and VRM 1.0 files through UniVRM's unified importer and wraps them in a
    /// <see cref="VrmAvatarAdapter"/>.
    /// </summary>
    public sealed class VrmAvatarLoader : IAvatarLoader
    {
        public const string Extension = ".vrm";

        /// <summary>
        /// Control rig generation is deliberately disabled: it retargets the humanoid bones every
        /// frame, which would overwrite the upper-body rotations AvaTrack drives from tracking.
        /// </summary>
        private const ControlRigGenerationOption RigOption = ControlRigGenerationOption.None;

        private const int MaxGlbJsonScanBytes = 4 * 1024 * 1024;

        public bool CanLoad(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            return string.Equals(Path.GetExtension(filePath), Extension, StringComparison.OrdinalIgnoreCase);
        }

        public async Task<IAvatarAdapter> LoadAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (!CanLoad(filePath))
            {
                throw new NotSupportedException($"Not a VRM file: {filePath}");
            }

            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("VRM file not found.", filePath);
            }

            // Determine 0.x vs 1.0 before loading; doing it from the file avoids an extra async
            // thumbnail-deserialization round trip inside the meta callback.
            AvatarFormatKind formatKind = DetectFormatKind(filePath);
            cancellationToken.ThrowIfCancellationRequested();

            Vrm10Instance instance = await Vrm10.LoadPathAsync(
                filePath,
                canLoadVrm0X: true,
                controlRigGenerationOption: RigOption,
                showMeshes: true,
                awaitCaller: new UniGLTF.ImmediateCaller(),
                vrmMetaInformationCallback: null,
                ct: cancellationToken);

            if (instance == null || instance.Vrm == null)
            {
                if (instance != null)
                {
                    UnityEngine.Object.DestroyImmediate(instance.gameObject);
                }
                throw new InvalidOperationException($"Failed to load VRM: {filePath}");
            }

            string avatarKey = Path.GetFileNameWithoutExtension(filePath);
            FaceTierDetection detection = DetectFaceTier(instance);
            FaceTrackingCapability tiers = ResolveSupportedTiers(detection);

            return new VrmAvatarAdapter(instance, avatarKey, formatKind, detection, tiers);
        }

        /// <summary>
        /// Reads the GLB JSON chunk and looks for the VRM 1.0 extension name. VRM 0.x stores its
        /// metadata under the legacy <c>VRM</c> key and has no <c>VRMC_vrm</c> extension.
        /// </summary>
        public static AvatarFormatKind DetectFormatKind(string filePath)
        {
            try
            {
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var header = new byte[20];
                    if (stream.Read(header, 0, 20) != 20
                        || header[0] != (byte)'g' || header[1] != (byte)'l'
                        || header[2] != (byte)'T' || header[3] != (byte)'F')
                    {
                        return AvatarFormatKind.Vrm1;
                    }

                    uint jsonLength = BitConverter.ToUInt32(header, 12);
                    int toRead = (int)Math.Min(jsonLength, (uint)MaxGlbJsonScanBytes);
                    var jsonBytes = new byte[toRead];
                    int read = stream.Read(jsonBytes, 0, toRead);
                    string json = Encoding.UTF8.GetString(jsonBytes, 0, read);

                    if (json.IndexOf("VRMC_vrm", StringComparison.Ordinal) >= 0)
                    {
                        return AvatarFormatKind.Vrm1;
                    }

                    return AvatarFormatKind.Vrm0;
                }
            }
            catch (IOException)
            {
                return AvatarFormatKind.Vrm1;
            }
            catch (UnauthorizedAccessException)
            {
                return AvatarFormatKind.Vrm1;
            }
        }

        /// <summary>
        /// Scans every skinned mesh on a loaded VRM and reports the best face standard it supports.
        /// </summary>
        public static FaceTierDetection DetectFaceTier(Vrm10Instance instance)
        {
            if (instance == null)
            {
                return default;
            }

            FaceTierDetection best = default;
            int bestMatched = -1;

            foreach (var renderer in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer == null || renderer.sharedMesh == null)
                {
                    continue;
                }

                Mesh mesh = renderer.sharedMesh;
                var names = new string[mesh.blendShapeCount];
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    names[i] = mesh.GetBlendShapeName(i);
                }

                FaceTierDetection detection = FaceTierDetector.DetectFromMesh(
                    GetHierarchyPath(renderer.transform, instance.transform), names);

                if (detection.MatchedArkitCount > bestMatched)
                {
                    bestMatched = detection.MatchedArkitCount;
                    best = detection;
                }
            }

            return best;
        }

        /// <summary>
        /// VRM always exposes preset expressions, so even a plain VRM supports the default tier.
        /// </summary>
        public static FaceTrackingCapability ResolveSupportedTiers(FaceTierDetection detection)
        {
            return detection.Capabilities | FaceTrackingCapability.VrmDefault;
        }

        internal static string GetHierarchyPath(Transform target, Transform root)
        {
            if (target == null)
            {
                return string.Empty;
            }

            var stack = new System.Collections.Generic.Stack<string>();
            Transform current = target;
            while (current != null && current != root)
            {
                stack.Push(current.name);
                current = current.parent;
            }

            return string.Join("/", stack);
        }
    }
}
