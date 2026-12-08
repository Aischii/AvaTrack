using System;
using System.Collections.Generic;
using AvaTrack.Core.Tracking;

namespace AvaTrack.Core.Avatars
{
    /// <summary>
    /// Result of scanning an avatar's blendshape names for a known face-tracking standard.
    /// </summary>
    public readonly struct FaceTierDetection
    {
        public FaceTierDetection(
            FaceTrackingCapability capabilities,
            int matchedArkitCount,
            int matchedVrcftMarkerCount,
            int totalBlendshapeCount,
            string primaryMeshPath)
        {
            Capabilities = capabilities;
            MatchedArkitCount = matchedArkitCount;
            MatchedVrcftMarkerCount = matchedVrcftMarkerCount;
            TotalBlendshapeCount = totalBlendshapeCount;
            PrimaryMeshPath = primaryMeshPath ?? string.Empty;
        }

        /// <summary>Every standard the scan proved, OR-ed together.</summary>
        public FaceTrackingCapability Capabilities { get; }

        public int MatchedArkitCount { get; }

        public int MatchedVrcftMarkerCount { get; }

        public int TotalBlendshapeCount { get; }

        public string PrimaryMeshPath { get; }

        public bool IsPerfectSync => (Capabilities & FaceTrackingCapability.PerfectSync) != 0;

        public bool IsVrcft => (Capabilities & FaceTrackingCapability.Vrcft) != 0;

        public bool IsVrmDefault => (Capabilities & FaceTrackingCapability.VrmDefault) != 0;

        /// <summary>
        /// Highest-priority tier the avatar actually supports: PerfectSync, then Vrcft, then VrmDefault.
        /// Returns <see cref="FaceTrackingCapability.None"/> when nothing recognizable was found.
        /// </summary>
        public FaceTrackingCapability RecommendedTier
        {
            get
            {
                if (IsPerfectSync) return FaceTrackingCapability.PerfectSync;
                if (IsVrcft) return FaceTrackingCapability.Vrcft;
                if (IsVrmDefault) return FaceTrackingCapability.VrmDefault;
                return FaceTrackingCapability.None;
            }
        }

        public string Describe()
        {
            return $"tier={RecommendedTier} arkit={MatchedArkitCount}/{FaceTierDetector.PerfectSyncThreshold} " +
                   $"vrcftMarkers={MatchedVrcftMarkerCount} total={TotalBlendshapeCount}";
        }
    }

    /// <summary>
    /// Detects which facial standard(s) an avatar supports by inspecting its blendshape names.
    /// Pure C# with no Unity scene dependency so it is unit-testable and cheap to run on load.
    /// </summary>
    public static class FaceTierDetector
    {
        /// <summary>Docs/03 §7: an avatar must expose at least this many of the 52 ARKit shapes to count as Perfect Sync.</summary>
        public const int PerfectSyncThreshold = 35;

        /// <summary>Number of Unified-Expression-only markers needed before declaring VRCFT support.</summary>
        public const int VrcftMarkerThreshold = 3;

        /// <summary>
        /// Unified Expressions names that do not exist in the ARKit 52 set, so seeing them is real
        /// evidence of a VRCFT-shaped face rather than a Perfect Sync one.
        /// </summary>
        private static readonly HashSet<string> VrcftOnlyMarkers = new HashSet<string>(StringComparer.Ordinal)
        {
            "eyeclosedleft",
            "eyeclosedright",
            "eyedilationleft",
            "eyedilationright",
            "lippressleft",
            "lippressright",
            "lipstretchleft",
            "lipstretchright",
            "lipsuckleft",
            "lipsuckright",
            "jawsuck",
            "mouthclosed",
            "mouthtightenerleft",
            "mouthtightenerright",
        };

        /// <summary>VRChat stock expressions / visemes and VRM preset names used by "default" avatars.</summary>
        private static readonly HashSet<string> VrmDefaultMarkers = new HashSet<string>(StringComparer.Ordinal)
        {
            "blink",
            "blink_l",
            "blink_r",
            "joy",
            "angry",
            "sorrow",
            "fun",
            "a",
            "i",
            "u",
            "e",
            "o",
            "eyeclose",
            "eyeblink",
        };

        /// <summary>
        /// Scans <paramref name="blendshapeNames"/> and reports every face standard the avatar supports.
        /// </summary>
        /// <param name="blendshapeNames">Raw blendshape names from the avatar's primary face mesh.</param>
        /// <param name="primaryMeshPath">Optional hierarchy path recorded in the detection result.</param>
        public static FaceTierDetection Detect(IEnumerable<string> blendshapeNames, string primaryMeshPath = null)
        {
            if (blendshapeNames == null)
            {
                return new FaceTierDetection(FaceTrackingCapability.None, 0, 0, 0, primaryMeshPath);
            }

            // Track distinct canonical ARKit channels so repeated names across sub-meshes cannot inflate the count.
            var matchedArkit = new bool[(int)ArkitBlendshape.Count];
            int matchedArkitCount = 0;
            int vrcftMarkerCount = 0;
            int total = 0;
            bool vrmDefaultFound = false;

            foreach (string rawName in blendshapeNames)
            {
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    continue;
                }

                total++;

                if (ArkitBlendshapeNames.TryParseName(rawName, out ArkitBlendshape shape))
                {
                    int index = (int)shape;
                    if (!matchedArkit[index])
                    {
                        matchedArkit[index] = true;
                        matchedArkitCount++;
                    }
                    continue;
                }

                string key = ArkitBlendshapeNames.NormalizeName(rawName);
                if (VrcftOnlyMarkers.Contains(key))
                {
                    vrcftMarkerCount++;
                    continue;
                }

                if (!vrmDefaultFound && IsVrmDefaultName(key, rawName))
                {
                    vrmDefaultFound = true;
                }
            }

            FaceTrackingCapability capabilities = FaceTrackingCapability.None;

            if (matchedArkitCount >= PerfectSyncThreshold)
            {
                capabilities |= FaceTrackingCapability.PerfectSync;
            }

            if (vrcftMarkerCount >= VrcftMarkerThreshold)
            {
                capabilities |= FaceTrackingCapability.Vrcft;
            }

            // A default-tier avatar still qualifies when it has no better mapping to offer.
            if (vrmDefaultFound || (capabilities == FaceTrackingCapability.None && total > 0))
            {
                capabilities |= FaceTrackingCapability.VrmDefault;
            }

            return new FaceTierDetection(capabilities, matchedArkitCount, vrcftMarkerCount, total, primaryMeshPath);
        }

        /// <summary>
        /// Convenience overload for a single mesh that already has its blendshape list extracted.
        /// </summary>
        public static FaceTierDetection DetectFromMesh(string meshPath, IEnumerable<string> blendshapeNames)
        {
            return Detect(blendshapeNames, meshPath);
        }

        public static bool IsVrcftOnlyMarker(string rawName)
        {
            return !string.IsNullOrWhiteSpace(rawName)
                   && VrcftOnlyMarkers.Contains(ArkitBlendshapeNames.NormalizeName(rawName));
        }

        private static bool IsVrmDefaultName(string normalizedKey, string rawName)
        {
            if (VrmDefaultMarkers.Contains(normalizedKey))
            {
                return true;
            }

            // VRChat visemes: vrc.v_aa, vrc.v_oh, vrc.v_sil ...
            if (normalizedKey.StartsWith("vrc.v_", StringComparison.Ordinal)
                || (normalizedKey.StartsWith("vrc.", StringComparison.Ordinal) && normalizedKey.Contains("v_")))
            {
                return true;
            }

            // VRM 1.0 preset expression names are also exposed as blendshapes by some exporters.
            if (rawName != null && rawName.IndexOf("preset", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return false;
        }
    }
}
