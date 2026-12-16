using System;
using System.Collections.Generic;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Profiles;
using AvaTrack.Core.Tracking;
using UniVRM10;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// <see cref="IAvatarAdapter"/> for VRM 0.x and VRM 1.0 avatars loaded through UniVRM.
    ///
    /// Face handling has two strategies, chosen by the active tier:
    ///  * <b>PerfectSync</b> — the avatar's own mesh exposes the ARKit 52, so weights are written straight
    ///    onto the underlying <see cref="SkinnedMeshRenderer"/> (exact, zero translation loss).
    ///  * <b>Vrcft / VrmDefault</b> — the 52 channels are synthesized into VRM preset expression weights
    ///    and fed through UniVRM's runtime expression merger.
    /// </summary>
    public sealed class VrmAvatarAdapter : IAvatarAdapter, IDirectBlendshapeReapplier
    {
        private readonly Vrm10Instance _instance;
        private readonly HumanoidRigDriver _rig;
        private readonly string _avatarKey;
        private readonly AvatarFormatKind _formatKind;
        private readonly FaceTierDetection _detection;
        private FaceTrackingCapability _supportedTiers;
        private readonly VrcftDriver _vrcft = new VrcftDriver();

        /// <summary>VRCFT mode driver (Unified Expressions blendshapes on the face mesh).</summary>
        public VrcftDriver Vrcft => _vrcft;

        private readonly SkinnedMeshRenderer _primaryFaceMesh;
        private readonly Dictionary<ArkitBlendshape, BlendshapeSlot> _arkitSlots =
            new Dictionary<ArkitBlendshape, BlendshapeSlot>();

        private readonly List<AvatarExpressionItem> _expressions = new List<AvatarExpressionItem>();
        private readonly Dictionary<string, ExpressionKey> _expressionKeysByPresetName =
            new Dictionary<string, ExpressionKey>(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<ExpressionKey> _runtimeKeys = new HashSet<ExpressionKey>();
        private readonly Dictionary<ExpressionKey, float> _overrides = new Dictionary<ExpressionKey, float>();

        private readonly UnifiedFaceFrame _rangedFrame = new UnifiedFaceFrame();
        private readonly float[] _pendingDirectWeights = new float[(int)ArkitBlendshape.Count];
        private bool _hasPendingDirectWeights;

        /// <summary>Original radii of hand colliders, so the physics toggle is reversible.</summary>
        private readonly Dictionary<VRM10SpringBoneCollider, float> _savedHandColliderRadii =
            new Dictionary<VRM10SpringBoneCollider, float>();

        private HandGesture? _leftGestureOverride;
        private HandGesture? _rightGestureOverride;

        private LateBlendshapeReapplier _lateApplier;
        private FaceTrackingCapability _activeFaceTier;
        private bool _disposed;

        internal VrmAvatarAdapter(
            Vrm10Instance instance,
            string avatarKey,
            AvatarFormatKind formatKind,
            FaceTierDetection detection,
            FaceTrackingCapability supportedTiers)
        {
            _instance = instance ?? throw new ArgumentNullException(nameof(instance));
            _avatarKey = string.IsNullOrWhiteSpace(avatarKey) ? instance.gameObject.name : avatarKey;
            _formatKind = formatKind;
            _detection = detection;
            _supportedTiers = supportedTiers == FaceTrackingCapability.None
                ? FaceTrackingCapability.VrmDefault
                : supportedTiers;

            _activeFaceTier = ResolveDefaultTier(_supportedTiers);

            _rig = new HumanoidRigDriver(instance.gameObject);
            BuildArkitSlots(out _primaryFaceMesh);
            BuildExpressionCatalog();
            _vrcft.Bind(instance.gameObject, _rig.Animator);
            if (_vrcft.ShapeCount >= 8)
            {
                _supportedTiers |= FaceTrackingCapability.Vrcft;
                _activeFaceTier = ResolveDefaultTier(_supportedTiers);
            }
        }

        public string AvatarKey => _avatarKey;

        public string DisplayName => _instance != null ? _instance.gameObject.name : _avatarKey;

        public AvatarFormatKind FormatKind => _formatKind;

        public FaceTrackingCapability SupportedFaceTiers => _supportedTiers;

        public FaceTrackingCapability ActiveFaceTier
        {
            get => _activeFaceTier;
            set
            {
                if (!_supportedTiers.HasFlag(value) && value != FaceTrackingCapability.None)
                {
                    return;
                }
                _activeFaceTier = value;
            }
        }

        public GameObject RootObject => _instance != null ? _instance.gameObject : null;

        public Animator HumanoidAnimator => _rig.Animator;

        public IReadOnlyList<AvatarExpressionItem> Expressions => _expressions;

        /// <summary>The underlying UniVRM instance, exposed for host wiring and verification.</summary>
        public Vrm10Instance VrmInstance => _instance;

        /// <summary>Detection report captured at load time (tier, ARKit match count, primary mesh).</summary>
        public FaceTierDetection Detection => _detection;

        /// <summary>True when the adapter writes ARKit blendshapes directly instead of VRM expressions.</summary>
        public bool UsesDirectBlendshapes =>
            _activeFaceTier == FaceTrackingCapability.PerfectSync && _arkitSlots.Count > 0;

        /// <summary>Number of ARKit channels bound to the primary face mesh.</summary>
        public int BoundArkitChannelCount => _arkitSlots.Count;

        // ------------------------------------------------------------------ upper body

        public void ApplyUpperBody(UnifiedUpperBodyFrame bodyFrame)
        {
            if (bodyFrame == null || _instance == null)
            {
                return;
            }

            _rig.ApplyUpperBody(bodyFrame, _leftGestureOverride, _rightGestureOverride);
        }

        // ------------------------------------------------------------------ face

        public void ApplyFace(UnifiedFaceFrame faceFrame, FaceRangeSettings rangeSettings)
        {
            if (faceFrame == null || _instance == null)
            {
                return;
            }

            // Never mutate the caller's frame: fusion and debug overlays still need the raw values.
            FaceRangeMapper.ApplyTo(faceFrame, _rangedFrame, rangeSettings);

            if (UsesDirectBlendshapes)
            {
                ApplyDirectBlendshapes(_rangedFrame);
            }
            else if (_activeFaceTier == FaceTrackingCapability.Vrcft && _vrcft.HasAnything)
            {
                _vrcft.Apply(_rangedFrame);
            }
            else
            {
                ApplyVrmExpressionWeights(_rangedFrame);
            }

            if (!UsesDirectBlendshapes)
            {
                _rig.ApplyEyeGaze(_rangedFrame);
            }
        }

        public void SetExpression(string expressionId, float weight, bool active)
        {
            if (_instance == null || string.IsNullOrWhiteSpace(expressionId))
            {
                return;
            }

            if (!_expressionKeysByPresetName.TryGetValue(expressionId, out ExpressionKey key)
                && !TryResolveExpressionKey(expressionId, out key))
            {
                return;
            }

            // Switching off hands the expression back to tracking instead of pinning it at zero.
            float value = active ? Mathf.Clamp01(weight) : 0f;
            if (active) _overrides[key] = value;
            else _overrides.Remove(key);
            TrySetRuntimeWeight(key, value);
        }

        public void SetHandGestureOverride(bool isLeftHand, HandGesture? gestureOverride)
        {
            if (isLeftHand)
            {
                _leftGestureOverride = gestureOverride;
            }
            else
            {
                _rightGestureOverride = gestureOverride;
            }
        }

        /// <summary>
        /// Enables or disables hand-touch collision against spring bones.
        ///
        /// UniVRM's spring simulation bakes collider data into a native buffer and never consults
        /// <c>Collider.enabled</c>, so flipping <c>enabled</c> alone has no effect. The collider radius
        /// is part of the baked data, so a zero radius plus a buffer reconstruct is the supported way
        /// to turn hand collision off and back on without losing the original radii.
        /// </summary>
        public void SetHandPhysicsCollision(bool enabled)
        {
            if (_instance == null || _instance.SpringBone == null)
            {
                return;
            }

            bool changed = false;

            foreach (var collider in _instance.GetComponentsInChildren<VRM10SpringBoneCollider>(true))
            {
                if (collider == null || !IsUnderHand(collider.transform))
                {
                    continue;
                }

                if (!_savedHandColliderRadii.TryGetValue(collider, out float originalRadius))
                {
                    originalRadius = collider.Radius;
                    _savedHandColliderRadii[collider] = originalRadius;
                }

                float targetRadius = enabled ? originalRadius : 0f;
                if (!Mathf.Approximately(collider.Radius, targetRadius))
                {
                    collider.Radius = targetRadius;
                    changed = true;
                }

                collider.enabled = enabled;
            }

            if (!changed)
            {
                return;
            }

            try
            {
                _instance.Runtime?.SpringBone?.ReconstructSpringBone();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[VrmAvatarAdapter] Spring bone reconstruct failed: {ex.Message}");
            }
        }

        public void ResetToDefaultPose()
        {
            if (_instance == null)
            {
                return;
            }

            _rig.ResetToRest();
            ClearDirectBlendshapes();
            _overrides.Clear();

            if (TryGetRuntimeExpression(out Vrm10RuntimeExpression expression))
            {
                foreach (ExpressionKey key in _runtimeKeys)
                {
                    expression.SetWeight(key, 0f);
                }
            }
        }

        // ------------------------------------------------------------------ internals

        private static FaceTrackingCapability ResolveDefaultTier(FaceTrackingCapability supported)
        {
            if (supported.HasFlag(FaceTrackingCapability.PerfectSync)) return FaceTrackingCapability.PerfectSync;
            if (supported.HasFlag(FaceTrackingCapability.Vrcft)) return FaceTrackingCapability.Vrcft;
            return FaceTrackingCapability.VrmDefault;
        }

        private void BuildArkitSlots(out SkinnedMeshRenderer primaryMesh)
        {
            primaryMesh = null;
            int bestMatchCount = 0;

            foreach (var renderer in _instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer == null || renderer.sharedMesh == null)
                {
                    continue;
                }

                Mesh mesh = renderer.sharedMesh;
                int matchCount = 0;
                var slots = new List<KeyValuePair<ArkitBlendshape, int>>();

                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string shapeName = mesh.GetBlendShapeName(i);
                    if (!ArkitBlendshapeNames.TryParseName(shapeName, out ArkitBlendshape shape))
                    {
                        continue;
                    }

                    matchCount++;
                    slots.Add(new KeyValuePair<ArkitBlendshape, int>(shape, i));
                }

                if (matchCount <= bestMatchCount)
                {
                    continue;
                }

                bestMatchCount = matchCount;
                primaryMesh = renderer;

                _arkitSlots.Clear();
                foreach (var slot in slots)
                {
                    // First occurrence wins if a mesh lists the same ARKit name twice.
                    if (!_arkitSlots.ContainsKey(slot.Key))
                    {
                        _arkitSlots[slot.Key] = new BlendshapeSlot(renderer, slot.Value);
                    }
                }
            }
        }

        private void BuildExpressionCatalog()
        {
            _expressions.Clear();
            _expressionKeysByPresetName.Clear();
            _runtimeKeys.Clear();

            VRM10Object vrm = _instance.Vrm;
            if (vrm == null || vrm.Expression == null)
            {
                return;
            }

            foreach (var (preset, clip) in vrm.Expression.Clips)
            {
                if (clip == null)
                {
                    continue;
                }

                // Every custom clip has the preset "custom", so those are told apart by name.
                string presetName = preset == ExpressionPreset.custom ? clip.name : preset.ToString();
                ExpressionKey key = vrm.Expression.CreateKey(clip);
                _runtimeKeys.Add(key);
                _expressionKeysByPresetName[presetName] = key;
                _expressionKeysByPresetName[clip.name] = key;

                _expressions.Add(new AvatarExpressionItem
                {
                    Id = presetName,
                    DisplayName = string.IsNullOrWhiteSpace(clip.name) ? presetName : clip.name,
                    Category = preset == ExpressionPreset.custom ? "Custom" : "VRM",
                    IsToggle = false,
                    IsActive = false,
                    Weight = 0f,
                });
            }
        }

        private void ApplyDirectBlendshapes(UnifiedFaceFrame frame)
        {
            Array.Clear(_pendingDirectWeights, 0, _pendingDirectWeights.Length);

            foreach (var pair in _arkitSlots)
            {
                float weight = frame.GetWeight(pair.Key) * 100f;
                _pendingDirectWeights[(int)pair.Key] = weight;
                pair.Value.SetRaw(weight);
            }

            _hasPendingDirectWeights = true;
            EnsureLateApplier();
        }

        private void ClearDirectBlendshapes()
        {
            foreach (var pair in _arkitSlots)
            {
                pair.Value.SetRaw(0f);
            }

            Array.Clear(_pendingDirectWeights, 0, _pendingDirectWeights.Length);
            _hasPendingDirectWeights = false;
        }

        private void EnsureLateApplier()
        {
            if (_lateApplier != null || _instance == null)
            {
                return;
            }

            // UniVRM's expression merger runs at execution order 11000 and would overwrite the
            // direct ARKit weights, so the same values are re-applied from a later order.
            _lateApplier = _instance.gameObject.GetComponent<LateBlendshapeReapplier>()
                ?? _instance.gameObject.AddComponent<LateBlendshapeReapplier>();
            _lateApplier.Bind(this);
        }

        public void ReapplyDirectBlendshapes()
        {
            if (!_hasPendingDirectWeights)
            {
                return;
            }

            foreach (var pair in _arkitSlots)
            {
                int index = (int)pair.Key;
                if (index >= 0 && index < _pendingDirectWeights.Length)
                {
                    pair.Value.SetRaw(_pendingDirectWeights[index]);
                }
            }
        }

        private void ApplyVrmExpressionWeights(UnifiedFaceFrame frame)
        {
            if (!TryGetRuntimeExpression(out Vrm10RuntimeExpression expression))
            {
                return;
            }

            VrmExpressionWeights w = ArkitToVrmExpression.Synthesize(frame);

            expression.SetWeight(ExpressionKey.BlinkLeft, w.BlinkLeft);
            expression.SetWeight(ExpressionKey.BlinkRight, w.BlinkRight);
            expression.SetWeight(ExpressionKey.Blink, w.Blink);
            expression.SetWeight(ExpressionKey.Aa, w.Aa);
            expression.SetWeight(ExpressionKey.Ih, w.Ih);
            expression.SetWeight(ExpressionKey.Ou, w.Ou);
            expression.SetWeight(ExpressionKey.Ee, w.Ee);
            expression.SetWeight(ExpressionKey.Oh, w.Oh);
            expression.SetWeight(ExpressionKey.Happy, w.Happy);
            expression.SetWeight(ExpressionKey.Angry, w.Angry);
            expression.SetWeight(ExpressionKey.Sad, w.Sad);
            expression.SetWeight(ExpressionKey.Relaxed, w.Relaxed);
            expression.SetWeight(ExpressionKey.Surprised, w.Surprised);
            expression.SetWeight(ExpressionKey.LookUp, w.LookUp);
            expression.SetWeight(ExpressionKey.LookDown, w.LookDown);
            expression.SetWeight(ExpressionKey.LookLeft, w.LookLeft);
            expression.SetWeight(ExpressionKey.LookRight, w.LookRight);

            // Explicit expression overrides win over tracked weights.
            foreach (var pair in _overrides)
            {
                if (_runtimeKeys.Contains(pair.Key))
                {
                    expression.SetWeight(pair.Key, pair.Value);
                }
            }
        }

        private bool TrySetRuntimeWeight(ExpressionKey key, float weight)
        {
            if (!TryGetRuntimeExpression(out Vrm10RuntimeExpression expression))
            {
                return false;
            }

            expression.SetWeight(key, weight);
            return true;
        }

        private bool TryGetRuntimeExpression(out Vrm10RuntimeExpression expression)
        {
            expression = null;
            if (_instance == null || _instance.Vrm == null)
            {
                return false;
            }

            try
            {
                expression = _instance.Runtime != null ? _instance.Runtime.Expression : null;
            }
            catch (Exception)
            {
                // Runtime construction can fail for partially initialized instances (e.g. no head bone).
                expression = null;
            }

            return expression != null;
        }

        private bool TryResolveExpressionKey(string expressionId, out ExpressionKey key)
        {
            VRM10Object vrm = _instance.Vrm;
            if (vrm != null && vrm.Expression != null)
            {
                foreach (var (preset, clip) in vrm.Expression.Clips)
                {
                    if (clip != null && string.Equals(clip.name, expressionId, StringComparison.OrdinalIgnoreCase))
                    {
                        key = preset == ExpressionPreset.custom
                            ? ExpressionKey.CreateCustom(clip.name)
                            : new ExpressionKey(preset);
                        return true;
                    }
                }
            }

            key = default;
            return false;
        }

        private bool IsUnderHand(Transform transform)
        {
            return IsAncestorOf(_rig.GetBone(HumanBodyBones.LeftHand), transform)
                   || IsAncestorOf(_rig.GetBone(HumanBodyBones.RightHand), transform);
        }

        private static bool IsAncestorOf(Transform ancestor, Transform candidate)
        {
            if (ancestor == null || candidate == null)
            {
                return false;
            }

            Transform current = candidate;
            while (current != null)
            {
                if (current == ancestor)
                {
                    return true;
                }
                current = current.parent;
            }

            return false;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            _arkitSlots.Clear();
            _overrides.Clear();
            _runtimeKeys.Clear();
            _expressionKeysByPresetName.Clear();
            _expressions.Clear();
            _savedHandColliderRadii.Clear();
        }
    }
}
