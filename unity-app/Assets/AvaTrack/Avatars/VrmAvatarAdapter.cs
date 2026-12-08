using System;
using System.Collections.Generic;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Profiles;
using AvaTrack.Core.Tracking;
using UniHumanoid;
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
    public sealed class VrmAvatarAdapter : IAvatarAdapter
    {
        /// <summary>Local axis assumed to be the curl axis of Unity humanoid finger bones.</summary>
        private static readonly Vector3 FingerCurlAxis = Vector3.right;

        /// <summary>Execution order used by the direct-blendshape fix-up, after UniVRM's 11000.</summary>
        public const int LateBlendshapeOrder = 12000;

        private readonly Vrm10Instance _instance;
        private readonly Humanoid _humanoid;
        private readonly Animator _animator;
        private readonly string _avatarKey;
        private readonly AvatarFormatKind _formatKind;
        private readonly FaceTierDetection _detection;
        private readonly FaceTrackingCapability _supportedTiers;

        private readonly SkinnedMeshRenderer _primaryFaceMesh;
        private readonly Dictionary<ArkitBlendshape, BlendshapeSlot> _arkitSlots =
            new Dictionary<ArkitBlendshape, BlendshapeSlot>();

        private readonly Dictionary<HumanBodyBones, Quaternion> _restLocalRotations =
            new Dictionary<HumanBodyBones, Quaternion>();
        private readonly Dictionary<HumanBodyBones, Transform> _boneCache =
            new Dictionary<HumanBodyBones, Transform>();

        private readonly List<AvatarExpressionItem> _expressions = new List<AvatarExpressionItem>();
        private readonly Dictionary<string, ExpressionKey> _expressionKeysByPresetName =
            new Dictionary<string, ExpressionKey>(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<ExpressionKey> _runtimeKeys = new HashSet<ExpressionKey>();
        private readonly Dictionary<ExpressionKey, float> _overrides = new Dictionary<ExpressionKey, float>();

        private readonly UnifiedFaceFrame _rangedFrame = new UnifiedFaceFrame();
        private readonly float[] _pendingDirectWeights = new float[(int)ArkitBlendshape.Count];
        private bool _hasPendingDirectWeights;

        private HandGesture? _leftGestureOverride;
        private HandGesture? _rightGestureOverride;

        private VrmLateBlendshapeApplier _lateApplier;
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

            GameObject root = instance.gameObject;
            _animator = root.GetComponent<Animator>();
            _humanoid = root.GetComponent<Humanoid>() ?? root.AddComponent<Humanoid>();

            CaptureRestPose();
            BuildArkitSlots(out _primaryFaceMesh);
            BuildExpressionCatalog();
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

        public Animator HumanoidAnimator => _animator;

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

            ApplyBone(HumanBodyBones.Spine, bodyFrame.SpineRotation);
            ApplyBone(HumanBodyBones.Chest, bodyFrame.ChestRotation);
            ApplyBone(HumanBodyBones.Neck, bodyFrame.NeckRotation);
            ApplyBone(HumanBodyBones.Head, bodyFrame.HeadRotation);

            ApplyBone(HumanBodyBones.LeftShoulder, bodyFrame.LeftShoulderRotation);
            ApplyBone(HumanBodyBones.LeftUpperArm, bodyFrame.LeftUpperArmRotation);
            ApplyBone(HumanBodyBones.LeftLowerArm, bodyFrame.LeftLowerArmRotation);

            ApplyBone(HumanBodyBones.RightShoulder, bodyFrame.RightShoulderRotation);
            ApplyBone(HumanBodyBones.RightUpperArm, bodyFrame.RightUpperArmRotation);
            ApplyBone(HumanBodyBones.RightLowerArm, bodyFrame.RightLowerArmRotation);

            ApplyHand(false, bodyFrame.LeftHand, _leftGestureOverride);
            ApplyHand(true, bodyFrame.RightHand, _rightGestureOverride);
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
            else
            {
                ApplyVrmExpressionWeights(_rangedFrame);
            }

            ApplyEyeGaze(_rangedFrame);
        }

        public void SetExpression(string expressionId, float weight, bool active)
        {
            if (_instance == null || string.IsNullOrWhiteSpace(expressionId))
            {
                return;
            }

            if (!_expressionKeysByPresetName.TryGetValue(expressionId, out ExpressionKey key))
            {
                if (!TryResolveExpressionKey(expressionId, out key))
                {
                    return;
                }
            }

            _overrides[key] = active ? Mathf.Clamp01(weight) : 0f;
            TrySetRuntimeWeight(key, _overrides[key]);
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

        public void SetHandPhysicsCollision(bool enabled)
        {
            if (_instance == null)
            {
                return;
            }

            // VRM spring-bone colliders on the hands are what make hair/skirt react to touch.
            foreach (var collider in _instance.GetComponentsInChildren<VRM10SpringBoneCollider>(true))
            {
                if (collider == null)
                {
                    continue;
                }

                if (IsUnderHand(collider.transform))
                {
                    collider.enabled = enabled;
                }
            }
        }

        public void ResetToDefaultPose()
        {
            if (_instance == null)
            {
                return;
            }

            foreach (var pair in _restLocalRotations)
            {
                Transform bone = GetBone(pair.Key);
                if (bone != null)
                {
                    bone.localRotation = pair.Value;
                }
            }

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

        private void CaptureRestPose()
        {
            foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (bone == HumanBodyBones.LastBone)
                {
                    continue;
                }

                Transform transform = GetBone(bone);
                if (transform != null)
                {
                    _restLocalRotations[bone] = transform.localRotation;
                }
            }
        }

        private Transform GetBone(HumanBodyBones bone)
        {
            if (_boneCache.TryGetValue(bone, out Transform cached))
            {
                return cached;
            }

            Transform resolved = _humanoid != null ? _humanoid.GetBoneTransform(bone) : null;
            if (resolved == null && _animator != null && _animator.isHuman)
            {
                resolved = _animator.GetBoneTransform(bone);
            }

            _boneCache[bone] = resolved;
            return resolved;
        }

        private void ApplyBone(HumanBodyBones bone, Quaternion delta)
        {
            Transform transform = GetBone(bone);
            if (transform == null)
            {
                return;
            }

            Quaternion rest = _restLocalRotations.TryGetValue(bone, out Quaternion stored)
                ? stored
                : Quaternion.identity;
            transform.localRotation = rest * delta;
        }

        private void ApplyHand(bool isRight, HandPoseFrame hand, HandGesture? gestureOverride)
        {
            if (hand == null)
            {
                return;
            }

            if (gestureOverride.HasValue)
            {
                ApplyGesture(isRight, gestureOverride.Value);
                return;
            }

            if (!hand.IsTracked)
            {
                return;
            }

            for (int finger = 0; finger < 5; finger++)
            {
                for (int joint = 0; joint < 3; joint++)
                {
                    Quaternion delta = hand.FingerRotations[finger * 3 + joint];
                    if (delta == Quaternion.identity)
                    {
                        continue;
                    }

                    HumanBodyBones bone = FingerBone(isRight, finger, joint);
                    ApplyBone(bone, delta);
                }
            }
        }

        private void ApplyGesture(bool isRight, HandGesture gesture)
        {
            float[] curls = GestureCurls(gesture);
            if (curls == null)
            {
                return;
            }

            for (int finger = 0; finger < 5; finger++)
            {
                float curl = curls[finger];
                for (int joint = 0; joint < 3; joint++)
                {
                    HumanBodyBones bone = FingerBone(isRight, finger, joint);
                    float angle = curl * (joint == 0 ? 55f : joint == 1 ? 65f : 40f);
                    ApplyBone(bone, Quaternion.AngleAxis(angle, FingerCurlAxis));
                }
            }
        }

        /// <summary>Per-finger curl amount (0 = straight, 1 = fully closed) for the 8 documented gestures.</summary>
        private static float[] GestureCurls(HandGesture gesture)
        {
            switch (gesture)
            {
                case HandGesture.Neutral:
                    return new[] { 0f, 0f, 0f, 0f, 0f };
                case HandGesture.Fist:
                    return new[] { 0.8f, 1f, 1f, 1f, 1f };
                case HandGesture.Open:
                    return new[] { 0f, 0f, 0f, 0f, 0f };
                case HandGesture.Point:
                    return new[] { 0.7f, 0f, 1f, 1f, 1f };
                case HandGesture.Victory:
                    return new[] { 0.7f, 0f, 0f, 1f, 1f };
                case HandGesture.RockNRoll:
                    return new[] { 0.7f, 0f, 1f, 0f, 1f };
                case HandGesture.FingerGun:
                    return new[] { 0f, 0f, 1f, 1f, 1f };
                case HandGesture.ThumbsUp:
                    return new[] { 0f, 1f, 1f, 1f, 1f };
                default:
                    return null;
            }
        }

        private static HumanBodyBones FingerBone(bool isRight, int finger, int joint)
        {
            // Enum layout: 5 fingers * 3 joints per hand, Thumb -> Little, Proximal -> Distal.
            int baseIndex = isRight
                ? (int)HumanBodyBones.RightThumbProximal
                : (int)HumanBodyBones.LeftThumbProximal;

            // Unity humanoid orders each finger as Proximal, Intermediate, Distal, then spread poses.
            return (HumanBodyBones)(baseIndex + finger * 3 + joint);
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

                string presetName = preset.ToString();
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
                pair.Value.Set(weight);
            }

            _hasPendingDirectWeights = true;
            EnsureLateApplier();
        }

        private void ClearDirectBlendshapes()
        {
            foreach (var pair in _arkitSlots)
            {
                pair.Value.Set(0f);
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
            _lateApplier = _instance.gameObject.GetComponent<VrmLateBlendshapeApplier>()
                ?? _instance.gameObject.AddComponent<VrmLateBlendshapeApplier>();
            _lateApplier.Bind(this);
        }

        internal void ReapplyDirectBlendshapes()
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
                    pair.Value.Set(_pendingDirectWeights[index]);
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

            SetIfPresent(expression, ExpressionKey.BlinkLeft, w.BlinkLeft);
            SetIfPresent(expression, ExpressionKey.BlinkRight, w.BlinkRight);
            SetIfPresent(expression, ExpressionKey.Blink, w.Blink);
            SetIfPresent(expression, ExpressionKey.Aa, w.Aa);
            SetIfPresent(expression, ExpressionKey.Ih, w.Ih);
            SetIfPresent(expression, ExpressionKey.Ou, w.Ou);
            SetIfPresent(expression, ExpressionKey.Ee, w.Ee);
            SetIfPresent(expression, ExpressionKey.Oh, w.Oh);
            SetIfPresent(expression, ExpressionKey.Happy, w.Happy);
            SetIfPresent(expression, ExpressionKey.Angry, w.Angry);
            SetIfPresent(expression, ExpressionKey.Sad, w.Sad);
            SetIfPresent(expression, ExpressionKey.Relaxed, w.Relaxed);
            SetIfPresent(expression, ExpressionKey.Surprised, w.Surprised);
            SetIfPresent(expression, ExpressionKey.LookUp, w.LookUp);
            SetIfPresent(expression, ExpressionKey.LookDown, w.LookDown);
            SetIfPresent(expression, ExpressionKey.LookLeft, w.LookLeft);
            SetIfPresent(expression, ExpressionKey.LookRight, w.LookRight);

            // Explicit expression overrides win over tracked weights.
            foreach (var pair in _overrides)
            {
                if (_runtimeKeys.Contains(pair.Key))
                {
                    expression.SetWeight(pair.Key, pair.Value);
                }
            }
        }

        private void ApplyEyeGaze(UnifiedFaceFrame frame)
        {
            // Eye bone gaze is driven by the VRM look-at runtime when expressions are used; for the
            // direct-blendshape path the look-at blendshapes already carry the gaze.
            if (UsesDirectBlendshapes)
            {
                return;
            }

            Transform leftEye = GetBone(HumanBodyBones.LeftEye);
            Transform rightEye = GetBone(HumanBodyBones.RightEye);
            if (leftEye == null && rightEye == null)
            {
                return;
            }

            Quaternion leftRest = _restLocalRotations.TryGetValue(HumanBodyBones.LeftEye, out Quaternion lr)
                ? lr
                : Quaternion.identity;
            Quaternion rightRest = _restLocalRotations.TryGetValue(HumanBodyBones.RightEye, out Quaternion rr)
                ? rr
                : Quaternion.identity;

            if (leftEye != null) leftEye.localRotation = leftRest * frame.LeftEyeRotation;
            if (rightEye != null) rightEye.localRotation = rightRest * frame.RightEyeRotation;
        }

        private static void SetIfPresent(Vrm10RuntimeExpression expression, ExpressionKey key, float weight)
        {
            expression.SetWeight(key, weight);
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
            foreach (var pair in _expressionKeysByPresetName)
            {
                if (string.Equals(pair.Key, expressionId, StringComparison.OrdinalIgnoreCase))
                {
                    key = pair.Value;
                    return true;
                }
            }

            // Custom clips are addressed by their clip name in the VRM object.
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
            Transform left = GetBone(HumanBodyBones.LeftHand);
            Transform right = GetBone(HumanBodyBones.RightHand);

            return IsAncestorOf(left, transform) || IsAncestorOf(right, transform);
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
            _boneCache.Clear();
            _restLocalRotations.Clear();
            _overrides.Clear();
            _runtimeKeys.Clear();
            _expressionKeysByPresetName.Clear();
            _expressions.Clear();
        }

        private readonly struct BlendshapeSlot
        {
            private readonly SkinnedMeshRenderer _renderer;
            private readonly int _index;

            public BlendshapeSlot(SkinnedMeshRenderer renderer, int index)
            {
                _renderer = renderer;
                _index = index;
            }

            public void Set(float weight)
            {
                if (_renderer != null)
                {
                    _renderer.SetBlendShapeWeight(_index, weight);
                }
            }
        }
    }

    /// <summary>
    /// Re-applies direct ARKit blendshape weights after UniVRM's runtime expression pass (order 11000).
    /// </summary>
    [DefaultExecutionOrder(VrmAvatarAdapter.LateBlendshapeOrder)]
    public sealed class VrmLateBlendshapeApplier : MonoBehaviour
    {
        private VrmAvatarAdapter _adapter;

        internal void Bind(VrmAvatarAdapter adapter)
        {
            _adapter = adapter;
        }

        private void LateUpdate()
        {
            _adapter?.ReapplyDirectBlendshapes();
        }
    }
}
