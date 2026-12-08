using System;
using System.Collections.Generic;
using AvaTrack.Core.Avatars;
using UniGLTF.SpringBoneJobs;
using UniGLTF.SpringBoneJobs.Blittables;
using UniGLTF.SpringBoneJobs.InputPorts;
using UniVRM10.FastSpringBones;
using Unity.Mathematics;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// Drives UniVRM's Burst/Jobs spring-bone simulation for an avatar that is not a VRM.
    ///
    /// UniVRM only exposes VRM-bound runtimes (<c>IVrm10SpringBoneRuntime</c> takes a
    /// <c>Vrm10Instance</c>), but the simulation itself is VRM-agnostic: it consumes
    /// <see cref="FastSpringBoneBuffer"/>, which is public and needs only a model root plus plain
    /// spring data. This class builds that data from the <c>.avatrack</c> manifest.
    /// </summary>
    public sealed class AvaTrackSpringBoneRig : IDisposable
    {
        /// <summary>UniVRM treats the last joint of a chain as a non-simulated tail.</summary>
        private const int MinimumChainLength = 2;

        private const float HandPalmRadius = 0.045f;
        private const float HandFingerRadius = 0.015f;

        private readonly Transform _root;
        private readonly List<FastSpringBoneSpring> _springs = new List<FastSpringBoneSpring>();
        private readonly List<SpringColliderData> _manifestColliders = new List<SpringColliderData>();
        private readonly List<SpringColliderData> _handColliders = new List<SpringColliderData>();
        private readonly List<string> _warnings = new List<string>();

        private AvaTrackSpringBones _currentMeta;
        private FastSpringBoneBuffer _buffer;
        private FastSpringBoneBufferCombiner _manualCombiner;
        private FastSpringBoneScheduler _manualScheduler;
        private bool _registeredWithService;
        private bool _handCollisionEnabled = true;
        private bool _disposed;

        private AvaTrackSpringBoneRig(Transform root)
        {
            _root = root;
        }

        public Transform Root => _root;

        /// <summary>Simulated joints across all chains (each chain's tip is excluded, as in UniVRM).</summary>
        public int SimulatedJointCount => _buffer != null ? _buffer.Joints.Length : 0;

        public int ChainCount => _buffer != null ? _buffer.Springs.Length : 0;

        public int ChainCountRequested { get; private set; }

        public int ManifestColliderCount => _manifestColliders.Count;

        public int HandColliderCount => _handColliders.Count;

        public int ActiveColliderCount => _buffer != null ? _buffer.Colliders.Length : 0;

        public bool HandCollisionEnabled => _handCollisionEnabled;

        public bool IsRegistered => _registeredWithService;

        public IReadOnlyList<string> Warnings => _warnings;

        /// <summary>
        /// Builds spring data from manifest chains and colliders. Chains shorter than two bones are
        /// skipped with a warning, because the last joint is consumed as a tail.
        /// </summary>
        public static AvaTrackSpringBoneRig Build(
            Transform root,
            AvaTrackSpringBones meta,
            HumanoidRigDriver rig,
            bool includeHandColliders)
        {
            if (root == null)
            {
                throw new ArgumentNullException(nameof(root));
            }

            var built = new AvaTrackSpringBoneRig(root) { _currentMeta = meta };
            built.BuildColliders(meta, rig, includeHandColliders);
            built.BuildSprings(meta);
            built.RebuildBuffer(register: false);
            return built;
        }

        private void BuildColliders(AvaTrackSpringBones meta, HumanoidRigDriver rig, bool includeHandColliders)
        {
            _manifestColliders.Clear();
            _handColliders.Clear();

            if (meta != null)
            {
                foreach (AvaTrackSpringCollider collider in meta.Colliders)
                {
                    if (collider == null)
                    {
                        continue;
                    }

                    Transform bone = ResolvePath(collider.BonePath);
                    if (bone == null)
                    {
                        _warnings.Add($"Spring collider bone not found: '{collider.BonePath}'.");
                        continue;
                    }

                    _manifestColliders.Add(SpringColliderData.Create(
                        bone,
                        collider.Shape,
                        collider.Radius,
                        ToVector3(collider.Offset),
                        ToVector3(collider.Tail)));
                }
            }

            if (includeHandColliders && rig != null)
            {
                AddHandColliders(rig);
            }

            if (_manifestColliders.Count == 0 && _handColliders.Count == 0)
            {
                _warnings.Add("Avatar declares no spring colliders; hair will pass through the body.");
            }
        }

        /// <summary>
        /// Generates palm and finger colliders from the humanoid hands, covering avatars that were
        /// exported without VRChat hand colliders (docs/04 §4).
        /// </summary>
        private void AddHandColliders(HumanoidRigDriver rig)
        {
            foreach (bool isRight in new[] { false, true })
            {
                Transform hand = rig.GetBone(isRight ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
                if (hand != null)
                {
                    _handColliders.Add(SpringColliderData.Create(hand, "Sphere", HandPalmRadius, Vector3.zero, Vector3.zero));
                }

                int proximalBase = isRight
                    ? (int)HumanBodyBones.RightThumbProximal
                    : (int)HumanBodyBones.LeftThumbProximal;

                for (int finger = 0; finger < 5; finger++)
                {
                    var bone = (HumanBodyBones)(proximalBase + finger * 3);
                    Transform fingerBone = rig.GetBone(bone);
                    if (fingerBone != null)
                    {
                        _handColliders.Add(SpringColliderData.Create(
                            fingerBone, "Sphere", HandFingerRadius, Vector3.zero, Vector3.zero));
                    }
                }
            }
        }

        private void BuildSprings(AvaTrackSpringBones meta)
        {
            _springs.Clear();
            ChainCountRequested = 0;

            if (meta == null || meta.Chains == null)
            {
                return;
            }

            var allColliders = new List<FastSpringBoneCollider>();
            foreach (SpringColliderData data in _handCollisionEnabled ? AllColliders() : _manifestColliders)
            {
                allColliders.Add(data.ToInput());
            }

            FastSpringBoneCollider[] colliderArray = allColliders.ToArray();

            foreach (AvaTrackSpringChain chain in meta.Chains)
            {
                if (chain == null)
                {
                    continue;
                }

                ChainCountRequested++;

                Transform rootBone = ResolvePath(chain.RootBonePath);
                if (rootBone == null)
                {
                    _warnings.Add($"Spring chain '{chain.Name}' root bone not found: '{chain.RootBonePath}'.");
                    continue;
                }

                var joints = new List<FastSpringBoneJoint>();
                CollectChainJoints(rootBone, chain, joints);

                if (joints.Count < MinimumChainLength)
                {
                    _warnings.Add(
                        $"Spring chain '{chain.Name}' has {joints.Count} usable bone(s); at least " +
                        $"{MinimumChainLength} are needed (the last bone acts as the tail).");
                    continue;
                }

                _springs.Add(new FastSpringBoneSpring
                {
                    center = _root,
                    joints = joints.ToArray(),
                    // UniVRM colliders are per-spring, so every chain collides with the same set.
                    colliders = colliderArray,
                });
            }
        }

        private IEnumerable<SpringColliderData> AllColliders()
        {
            foreach (SpringColliderData data in _manifestColliders)
            {
                yield return data;
            }

            foreach (SpringColliderData data in _handColliders)
            {
                yield return data;
            }
        }

        /// <summary>
        /// Walks the transform chain from <paramref name="rootBone"/>, skipping ignored bones, and stops
        /// at the leaf. The leaf is kept so UniVRM has a tail for the final simulated joint.
        /// </summary>
        private void CollectChainJoints(Transform rootBone, AvaTrackSpringChain chain, List<FastSpringBoneJoint> joints)
        {
            var ignored = new HashSet<Transform>();
            if (chain.IgnoreBonePaths != null)
            {
                foreach (string path in chain.IgnoreBonePaths)
                {
                    Transform ignoredBone = ResolvePath(path);
                    if (ignoredBone != null)
                    {
                        ignored.Add(ignoredBone);
                    }
                }
            }

            var mutable = new BlittableJointMutable(
                stiffnessForce: Mathf.Max(0f, chain.StiffnessForce),
                gravityPower: chain.GravityPower,
                gravityDir: new float3(0f, -1f, 0f),
                dragForce: Mathf.Clamp01(chain.DragForce),
                radius: Mathf.Max(0f, chain.HitRadius));

            Transform current = rootBone;
            var guard = 0;

            while (current != null && guard++ < 64)
            {
                if (!ignored.Contains(current))
                {
                    joints.Add(new FastSpringBoneJoint
                    {
                        Transform = current,
                        // Bind pose, captured once: UniVRM treats this as immutable until a rebuild.
                        DefaultLocalRotation = current.localRotation,
                        Joint = mutable,
                    });
                }

                current = current.childCount > 0 ? current.GetChild(0) : null;
            }
        }

        private void RebuildBuffer(bool register)
        {
            _buffer?.Dispose();
            _buffer = null;

            if (_springs.Count == 0)
            {
                return;
            }

            _buffer = new FastSpringBoneBuffer(_root, _springs.ToArray());

            if (register)
            {
                Attach();
            }
        }

        /// <summary>
        /// Registers the buffer with UniVRM's shared spring-bone service, which batches every avatar
        /// into one job set and steps it in <c>LateUpdate</c> at execution order 11010.
        /// </summary>
        public void Attach()
        {
            if (_buffer == null || _disposed)
            {
                return;
            }

            if (!Application.isPlaying)
            {
                // The service is a DontDestroyOnLoad singleton; creating it in edit mode is not valid.
                return;
            }

            try
            {
                FastSpringBoneService.Instance.BufferCombiner.Register(_buffer, null);
                _registeredWithService = true;
            }
            catch (Exception ex)
            {
                _warnings.Add($"Failed to register spring bones with UniVRM: {ex.Message}");
            }
        }

        public void Detach()
        {
            if (!_registeredWithService || _buffer == null)
            {
                return;
            }

            try
            {
                FastSpringBoneService.Instance.BufferCombiner.Register(null, _buffer);
            }
            catch (Exception)
            {
                // Service already torn down.
            }

            _registeredWithService = false;
        }

        /// <summary>
        /// Turns hand-touch collision on or off by rebuilding the buffer, because UniVRM bakes the
        /// collider set into native arrays at construction time and ignores <c>Collider.enabled</c>.
        /// </summary>
        public void SetHandCollision(bool enabled)
        {
            if (_disposed || _handCollisionEnabled == enabled)
            {
                return;
            }

            _handCollisionEnabled = enabled;
            Detach();

            if (_buffer != null)
            {
                _buffer.Dispose();
                _buffer = null;
            }

            // Any test combiner still references the old buffer; start a fresh one.
            _manualScheduler?.Dispose();
            _manualScheduler = null;
            _manualCombiner?.Dispose();
            _manualCombiner = null;

            BuildSprings(_currentMeta);
            RebuildBuffer(register: true);
        }


        /// <summary>
        /// Steps the simulation immediately, outside play mode. Uses a private combiner so it never
        /// touches the shared service; intended for verification and headless simulation.
        /// </summary>
        public void StepSimulation(float deltaTime)
        {
            if (_buffer == null || _disposed)
            {
                return;
            }

            if (_manualCombiner == null)
            {
                _manualCombiner = new FastSpringBoneBufferCombiner();
                _manualScheduler = new FastSpringBoneScheduler(_manualCombiner);
                _manualCombiner.Register(_buffer, null);
            }

            _manualScheduler.Schedule(deltaTime).Complete();
        }

        private Transform ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            Transform direct = _root.Find(path);
            if (direct != null)
            {
                return direct;
            }

            // Tolerate paths that were recorded relative to a parent of the avatar root.
            string trimmed = path.Trim('/');
            int slash = trimmed.IndexOf('/');
            while (slash >= 0 && slash + 1 < trimmed.Length)
            {
                Transform candidate = _root.Find(trimmed.Substring(slash + 1));
                if (candidate != null)
                {
                    return candidate;
                }
                slash = trimmed.IndexOf('/', slash + 1);
            }

            return null;
        }

        private static Vector3 ToVector3(float[] values)
        {
            if (values == null || values.Length < 3)
            {
                return Vector3.zero;
            }
            return new Vector3(values[0], values[1], values[2]);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            Detach();

            if (_manualCombiner != null && _buffer != null)
            {
                try
                {
                    _manualCombiner.Register(null, _buffer);
                }
                catch (Exception)
                {
                    // Combiner already disposed.
                }
            }

            _buffer?.Dispose();
            _buffer = null;

            try
            {
                _manualScheduler?.Dispose();
            }
            catch (Exception)
            {
                // Scheduler already disposed.
            }
            _manualScheduler = null;

            try
            {
                _manualCombiner?.Dispose();
            }
            catch (Exception)
            {
                // Combiner already disposed.
            }
            _manualCombiner = null;

            _springs.Clear();
            _manifestColliders.Clear();
            _handColliders.Clear();
        }

        /// <summary>Manifest collider data plus the resolved transform, convertible to UniVRM input.</summary>
        private readonly struct SpringColliderData
        {
            private readonly Transform _transform;
            private readonly BlittableColliderType _type;
            private readonly float _radius;
            private readonly Vector3 _offset;
            private readonly Vector3 _tailOrNormal;

            private SpringColliderData(
                Transform transform,
                BlittableColliderType type,
                float radius,
                Vector3 offset,
                Vector3 tailOrNormal)
            {
                _transform = transform;
                _type = type;
                _radius = radius;
                _offset = offset;
                _tailOrNormal = tailOrNormal;
            }

            public static SpringColliderData Create(
                Transform transform,
                string shape,
                float radius,
                Vector3 offset,
                Vector3 tail)
            {
                BlittableColliderType type;
                switch (shape)
                {
                    case "Capsule":
                        type = BlittableColliderType.Capsule;
                        break;
                    case "Plane":
                        type = BlittableColliderType.Plane;
                        // A plane uses the tail slot as its normal.
                        if (tail == Vector3.zero)
                        {
                            tail = Vector3.up;
                        }
                        break;
                    default:
                        type = BlittableColliderType.Sphere;
                        break;
                }

                return new SpringColliderData(transform, type, Mathf.Max(0f, radius), offset, tail);
            }

            public FastSpringBoneCollider ToInput()
            {
                return new FastSpringBoneCollider
                {
                    Transform = _transform,
                    Collider = new BlittableCollider(
                        offset: new float3(_offset.x, _offset.y, _offset.z),
                        radius: _radius,
                        tailOrNormal: new float3(_tailOrNormal.x, _tailOrNormal.y, _tailOrNormal.z),
                        colliderType: _type),
                };
            }
        }
    }
}
