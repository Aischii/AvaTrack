using System.Collections.Generic;
using AvaTrack.Exporter.Editor.Sdk;
using UnityEngine;

namespace AvaTrack.Exporter.Editor.Export
{
    /// <summary>
    /// Converts <c>VRCPhysBone</c> / <c>VRCPhysBoneCollider</c> data into the manifest's SpringBone chains and
    /// colliders (docs/04 §4). The runtime walks each chain through <c>GetChild(0)</c>, so a PhysBone whose
    /// root has several children (a skirt, a multi-strand ponytail) becomes one chain per child branch.
    /// The coefficients are a first baseline and are meant to be tuned against golden reference avatars.
    /// </summary>
    public static class PhysBoneConverter
    {
        public const float PullToStiffness = 2.0f;
        public const float MinDrag = 0.05f;
        public const float MaxDrag = 0.9f;

        public static float ToStiffness(float pull, float stiffness, float immobile)
        {
            // Stiffness (resist bending) adds to pull; immobile is approximated as extra stiffness.
            float baseValue = Mathf.Clamp01(pull) * PullToStiffness + Mathf.Clamp01(stiffness);
            return baseValue * (1f + Mathf.Clamp01(immobile));
        }

        public static float ToDrag(float spring)
        {
            // Higher VRC spring (momentum) means bouncier motion, i.e. less damping.
            return Mathf.Lerp(MaxDrag, MinDrag, Mathf.Clamp01(spring));
        }

        public static void Convert(
            Transform avatarRoot,
            IEnumerable<Component> physBones,
            IEnumerable<Component> standaloneColliders,
            ExportManifest manifest)
        {
            var colliderSet = new HashSet<Component>();
            foreach (Component c in standaloneColliders)
            {
                colliderSet.Add(c);
            }

            var usedNames = new HashSet<string>();

            foreach (Component component in physBones)
            {
                VrcSdkBridge.PhysBoneData pb = VrcSdkBridge.ReadPhysBone(component);
                if (pb.Root == null || !pb.Root.IsChildOf(avatarRoot))
                {
                    manifest.ApproximationWarnings.Add($"PhysBone on '{pb.ComponentName}' has no root under the avatar; skipped.");
                    continue;
                }

                foreach (Component c in pb.Colliders)
                {
                    colliderSet.Add(c);
                }

                var ignored = new HashSet<Transform>(pb.Ignore);
                float scale = RelativeScale(avatarRoot, pb.Root);
                float stiffness = ToStiffness(pb.Pull, pb.Stiffness, pb.Immobile);
                float drag = ToDrag(pb.Spring);

                if (pb.Immobile > 0f)
                {
                    manifest.ApproximationWarnings.Add(
                        $"{pb.ComponentName}: immobile {pb.Immobile:0.##} approximated as extra stiffness.");
                }
                if (pb.GravityFalloff > 0f)
                {
                    manifest.ApproximationWarnings.Add(
                        $"{pb.ComponentName}: gravityFalloff {pb.GravityFalloff:0.##} is not simulated.");
                }
                if (!string.IsNullOrEmpty(pb.LimitType) && pb.LimitType != "None")
                {
                    manifest.ApproximationWarnings.Add(
                        $"{pb.ComponentName}: limitType {pb.LimitType} is not simulated (no angle clamp).");
                }

                var branchRoots = new List<Transform>();
                int liveChildren = CountLiveChildren(pb.Root, ignored);
                if (liveChildren > 1)
                {
                    foreach (Transform child in pb.Root)
                    {
                        if (!ignored.Contains(child))
                        {
                            branchRoots.Add(child);
                        }
                    }
                }
                else
                {
                    branchRoots.Add(pb.Root);
                }

                foreach (Transform branch in branchRoots)
                {
                    WarnOnDeeperBranching(branch, ignored, pb.ComponentName, manifest);

                    var chain = new ExportManifest.Chain
                    {
                        Name = UniqueName(branchRoots.Count > 1 ? $"{pb.ComponentName}/{branch.name}" : pb.ComponentName, usedNames),
                        RootBonePath = PathFrom(avatarRoot, branch),
                        StiffnessForce = stiffness,
                        DragForce = drag,
                        GravityPower = pb.Gravity,
                        HitRadius = Mathf.Max(0f, pb.Radius * scale),
                    };

                    foreach (Transform t in ignored)
                    {
                        if (t != null && t.IsChildOf(branch))
                        {
                            chain.IgnoreBonePaths.Add(PathFrom(avatarRoot, t));
                        }
                    }

                    manifest.Chains.Add(chain);
                }
            }

            foreach (Component component in colliderSet)
            {
                if (component == null)
                {
                    continue;
                }

                VrcSdkBridge.PhysBoneColliderData data = VrcSdkBridge.ReadCollider(component);
                if (data.Root == null || !data.Root.IsChildOf(avatarRoot))
                {
                    continue;
                }

                if (data.InsideBounds)
                {
                    manifest.ApproximationWarnings.Add(
                        $"Collider on '{data.Root.name}': insideBounds is not supported; exported as an outside collider.");
                }

                float scale = RelativeScale(avatarRoot, data.Root);
                var collider = new ExportManifest.Collider
                {
                    BonePath = PathFrom(avatarRoot, data.Root),
                    Shape = data.Shape,
                    Radius = Mathf.Max(0f, data.Radius * scale),
                    Offset = ToArray(data.Position),
                };

                if (data.Shape == "Capsule")
                {
                    // VRC capsules are centred on `position`, aligned to local Y of `rotation`, with total `height`.
                    float half = Mathf.Max(0f, data.Height * 0.5f - data.Radius);
                    Vector3 axis = data.Rotation * Vector3.up * half;
                    collider.Offset = ToArray(data.Position - axis);
                    collider.Tail = ToArray(data.Position + axis);
                }
                else if (data.Shape == "Plane")
                {
                    // Plane normal is local Y of `rotation`; carry it in `tail` so the runtime can orient the plane.
                    collider.Tail = ToArray(data.Rotation * Vector3.up);
                }

                manifest.Colliders.Add(collider);
            }
        }

        public static string PathFrom(Transform root, Transform target)
        {
            if (target == null || target == root)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            for (Transform t = target; t != null && t != root; t = t.parent)
            {
                parts.Add(t.name);
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static int CountLiveChildren(Transform t, HashSet<Transform> ignored)
        {
            int count = 0;
            foreach (Transform child in t)
            {
                if (!ignored.Contains(child))
                {
                    count++;
                }
            }
            return count;
        }

        private static void WarnOnDeeperBranching(Transform branch, HashSet<Transform> ignored, string owner, ExportManifest manifest)
        {
            for (Transform t = branch; t != null; t = t.childCount > 0 ? t.GetChild(0) : null)
            {
                if (CountLiveChildren(t, ignored) > 1)
                {
                    manifest.ApproximationWarnings.Add(
                        $"{owner}: '{t.name}' branches further; only its first child is simulated.");
                    return;
                }
            }
        }

        private static float RelativeScale(Transform avatarRoot, Transform bone)
        {
            float rootScale = Mathf.Max(1e-6f, avatarRoot.lossyScale.x);
            return Mathf.Abs(bone.lossyScale.x) / rootScale;
        }

        private static string UniqueName(string name, HashSet<string> used)
        {
            string candidate = name;
            for (int i = 2; !used.Add(candidate); i++)
            {
                candidate = $"{name} ({i})";
            }
            return candidate;
        }

        private static float[] ToArray(Vector3 v) => new[] { v.x, v.y, v.z };
    }
}
