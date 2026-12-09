using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvaTrack.Exporter.Editor.Export
{
    /// <summary>
    /// Export-time copy of the runtime <c>FaceTierDetector</c> rules: &gt;= 35 of the 52 ARKit channels →
    /// PerfectSync; &gt;= 3 Unified-Expression-only markers → Vrcft; otherwise VrmDefault. The runtime re-detects
    /// from the real mesh at load, so this only has to agree on the common cases.
    /// </summary>
    public static class FaceTierScanner
    {
        public const int PerfectSyncThreshold = 35;
        public const int VrcftMarkerThreshold = 3;

        public static readonly string[] ArkitNames =
        {
            "eyeBlinkLeft", "eyeLookDownLeft", "eyeLookInLeft", "eyeLookOutLeft", "eyeLookUpLeft", "eyeSquintLeft", "eyeWideLeft",
            "eyeBlinkRight", "eyeLookDownRight", "eyeLookInRight", "eyeLookOutRight", "eyeLookUpRight", "eyeSquintRight", "eyeWideRight",
            "jawForward", "jawLeft", "jawRight", "jawOpen",
            "mouthClose", "mouthFunnel", "mouthPucker", "mouthLeft", "mouthRight", "mouthSmileLeft", "mouthSmileRight",
            "mouthFrownLeft", "mouthFrownRight", "mouthDimpleLeft", "mouthDimpleRight", "mouthStretchLeft", "mouthStretchRight",
            "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper", "mouthPressLeft", "mouthPressRight",
            "mouthLowerDownLeft", "mouthLowerDownRight", "mouthUpperUpLeft", "mouthUpperUpRight",
            "browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight",
            "cheekPuff", "cheekSquintLeft", "cheekSquintRight", "noseSneerLeft", "noseSneerRight", "tongueOut",
        };

        private static readonly HashSet<string> ArkitKeys = BuildKeys(ArkitNames);

        private static readonly HashSet<string> VrcftMarkers = new HashSet<string>(StringComparer.Ordinal)
        {
            "eyeclosedleft", "eyeclosedright", "eyedilationleft", "eyedilationright",
            "lippressleft", "lippressright", "lipstretchleft", "lipstretchright",
            "lipsuckleft", "lipsuckright", "jawsuck", "mouthclosed",
            "mouthtightenerleft", "mouthtightenerright",
        };

        public struct Result
        {
            public bool PerfectSync;
            public bool Vrcft;
            public bool VrmDefault;
            public string Tier;
            public int ArkitMatches;
            public int VrcftMatches;
            public int BlendshapeCount;
        }

        public static string Normalize(string input)
        {
            var chars = new List<char>(input.Length);
            foreach (char c in input)
            {
                if (c != '_' && c != '-' && c != ' ')
                {
                    chars.Add(char.ToLowerInvariant(c));
                }
            }
            return new string(chars.ToArray());
        }

        public static Result Scan(SkinnedMeshRenderer mesh)
        {
            var names = new List<string>();
            Mesh shared = mesh != null ? mesh.sharedMesh : null;
            if (shared != null)
            {
                for (int i = 0; i < shared.blendShapeCount; i++)
                {
                    names.Add(shared.GetBlendShapeName(i));
                }
            }
            return Scan(names);
        }

        public static Result Scan(IReadOnlyList<string> names)
        {
            var arkit = new HashSet<string>(StringComparer.Ordinal);
            int vrcft = 0;
            int total = 0;

            foreach (string raw in names)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                total++;
                string key = Normalize(raw);
                if (ArkitKeys.Contains(key))
                {
                    arkit.Add(key);
                }
                else if (VrcftMarkers.Contains(key))
                {
                    vrcft++;
                }
            }

            var result = new Result
            {
                ArkitMatches = arkit.Count,
                VrcftMatches = vrcft,
                BlendshapeCount = total,
                PerfectSync = arkit.Count >= PerfectSyncThreshold,
                Vrcft = vrcft >= VrcftMarkerThreshold,
            };

            // Every avatar can fall back to synthesized VRM-style expressions.
            result.VrmDefault = true;
            result.Tier = result.PerfectSync ? "PerfectSync" : result.Vrcft ? "Vrcft" : "VrmDefault";
            return result;
        }

        /// <summary>Picks the face mesh: the descriptor's viseme mesh, else the skinned mesh with the most blendshapes.</summary>
        public static SkinnedMeshRenderer PickPrimary(GameObject root, SkinnedMeshRenderer visemeMesh)
        {
            if (visemeMesh != null && visemeMesh.sharedMesh != null)
            {
                return visemeMesh;
            }

            SkinnedMeshRenderer best = null;
            int bestCount = -1;
            foreach (SkinnedMeshRenderer smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                int count = smr.sharedMesh != null ? smr.sharedMesh.blendShapeCount : 0;
                if (count > bestCount)
                {
                    best = smr;
                    bestCount = count;
                }
            }
            return best;
        }

        private static HashSet<string> BuildKeys(IEnumerable<string> names)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string n in names)
            {
                set.Add(Normalize(n));
            }
            return set;
        }
    }
}
