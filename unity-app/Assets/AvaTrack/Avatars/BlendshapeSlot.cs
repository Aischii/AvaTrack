using System.Collections.Generic;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// One blendshape on one renderer. Shared by the VRM and <c>.avatrack</c> adapters so both write
    /// face weights through the same code path.
    /// </summary>
    internal readonly struct BlendshapeSlot
    {
        private readonly SkinnedMeshRenderer _renderer;
        private readonly int _index;

        public BlendshapeSlot(SkinnedMeshRenderer renderer, int index)
        {
            _renderer = renderer;
            _index = index;
        }

        public SkinnedMeshRenderer Renderer => _renderer;

        public int Index => _index;

        public bool IsValid => _renderer != null;

        /// <summary>Sets the Unity blendshape weight, which is 0..100 rather than 0..1.</summary>
        public void SetNormalized(float weight01)
        {
            if (_renderer != null)
            {
                _renderer.SetBlendShapeWeight(_index, Mathf.Clamp01(weight01) * 100f);
            }
        }

        public void SetRaw(float weight0To100)
        {
            if (_renderer != null)
            {
                _renderer.SetBlendShapeWeight(_index, weight0To100);
            }
        }

        /// <summary>
        /// Scans <paramref name="renderer"/> once, recording ARKit channels by shape and every other
        /// blendshape by its normalized name.
        /// </summary>
        public static void Collect(
            SkinnedMeshRenderer renderer,
            IDictionary<ArkitBlendshape, BlendshapeSlot> arkitSlots,
            IDictionary<string, BlendshapeSlot> namedSlots)
        {
            if (renderer == null || renderer.sharedMesh == null)
            {
                return;
            }

            Mesh mesh = renderer.sharedMesh;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string shapeName = mesh.GetBlendShapeName(i);
                if (string.IsNullOrWhiteSpace(shapeName))
                {
                    continue;
                }

                var slot = new BlendshapeSlot(renderer, i);

                if (ArkitBlendshapeNames.TryParseName(shapeName, out ArkitBlendshape shape))
                {
                    // First occurrence wins if a mesh lists the same ARKit name twice.
                    if (arkitSlots != null && !arkitSlots.ContainsKey(shape))
                    {
                        arkitSlots[shape] = slot;
                    }
                    continue;
                }

                if (namedSlots != null)
                {
                    string key = ArkitBlendshapeNames.NormalizeName(shapeName);
                    if (!namedSlots.ContainsKey(key))
                    {
                        namedSlots[key] = slot;
                    }
                }
            }
        }

        /// <summary>Finds the skinned mesh with the most ARKit matches; falls back to any mesh with blendshapes.</summary>
        public static SkinnedMeshRenderer FindPrimaryFaceMesh(
            GameObject root,
            IDictionary<ArkitBlendshape, BlendshapeSlot> arkitSlots,
            IDictionary<string, BlendshapeSlot> namedSlots)
        {
            if (root == null)
            {
                return null;
            }

            SkinnedMeshRenderer best = null;
            int bestMatchCount = -1;

            foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer == null || renderer.sharedMesh == null || renderer.sharedMesh.blendShapeCount == 0)
                {
                    continue;
                }

                int arkitCount = 0;
                Mesh mesh = renderer.sharedMesh;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    if (ArkitBlendshapeNames.TryParseName(mesh.GetBlendShapeName(i), out _))
                    {
                        arkitCount++;
                    }
                }

                if (arkitCount <= bestMatchCount)
                {
                    continue;
                }

                bestMatchCount = arkitCount;
                best = renderer;
            }

            if (best != null)
            {
                Collect(best, arkitSlots, namedSlots);
            }

            return best;
        }
    }
}
