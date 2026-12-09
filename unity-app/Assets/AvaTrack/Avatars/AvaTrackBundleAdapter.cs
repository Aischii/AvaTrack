using System;
using System.Collections.Generic;
using System.IO;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Profiles;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// <see cref="IAvatarAdapter"/> for VRChat avatars packaged as <c>.avatrack</c> archives.
    ///
    /// The archive's <c>avatar.bundle</c> is a plain Unity AssetBundle (Built-in Render Pipeline), so the
    /// prefab is instantiated directly — shaders such as lilToon and Poiyomi keep working because the
    /// host runs BiRP too. Expressions are driven through the bundled FX <see cref="Animator"/>;
    /// hair and skirts are simulated by <see cref="AvaTrackSpringBoneRig"/>.
    /// </summary>
    public sealed class AvaTrackBundleAdapter : IAvatarAdapter, IDirectBlendshapeReapplier
    {
        private readonly AssetBundle _bundle;
        private readonly GameObject _root;
        private readonly AvaTrackManifest _manifest;
        private readonly FaceTierDetection _detection;
        private FaceTrackingCapability _supportedTiers;
        private readonly VrcftDriver _vrcft = new VrcftDriver();

        /// <summary>VRCFT mode driver (FT/v2 animator parameters or Unified Expressions blendshapes).</summary>
        public VrcftDriver Vrcft => _vrcft;
        private readonly HumanoidRigDriver _rig;
        private readonly AvaTrackSpringBoneRig _springRig;
        private readonly Animator _animator;
        private readonly string _avatarKey;

        private readonly List<AvatarExpressionItem> _expressions = new List<AvatarExpressionItem>();
        private readonly List<AvaTrackMenuItem> _canonicalItems = new List<AvaTrackMenuItem>();
        private readonly Dictionary<string, AvaTrackMenuItem> _menuItemsByKey =
            new Dictionary<string, AvaTrackMenuItem>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AnimatorControllerParameterType> _animatorParameters =
            new Dictionary<string, AnimatorControllerParameterType>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ArkitBlendshape, BlendshapeSlot> _arkitSlots =
            new Dictionary<ArkitBlendshape, BlendshapeSlot>();
        private readonly Dictionary<string, BlendshapeSlot> _namedSlots =
            new Dictionary<string, BlendshapeSlot>(StringComparer.Ordinal);

        private readonly UnifiedFaceFrame _rangedFrame = new UnifiedFaceFrame();
        private readonly float[] _pendingDirectWeights = new float[(int)ArkitBlendshape.Count];
        private bool _hasPendingDirectWeights;

        private HandGesture? _leftGestureOverride;
        private HandGesture? _rightGestureOverride;
        private FaceTrackingCapability _activeFaceTier;
        private LateBlendshapeReapplier _lateApplier;
        private bool _disposed;

        internal AvaTrackBundleAdapter(
            AssetBundle bundle,
            GameObject instance,
            AvaTrackManifest manifest,
            FaceTierDetection detection)
        {
            _bundle = bundle ?? throw new ArgumentNullException(nameof(bundle));
            _root = instance ?? throw new ArgumentNullException(nameof(instance));
            _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
            _detection = detection;

            _avatarKey = string.IsNullOrWhiteSpace(manifest.AvatarId)
                ? instance.name
                : manifest.AvatarId;

            _supportedTiers = ResolveSupportedTiers(manifest, detection);
            _activeFaceTier = ResolveDefaultTier(_supportedTiers);

            _rig = new HumanoidRigDriver(instance);
            _animator = _rig.Animator;

            BindFxController();
            CacheAnimatorParameters();
            BuildFaceSlots();
            BuildExpressionCatalog();
            _vrcft.Bind(instance, _animator);
            if (_vrcft.UsesParameters || _vrcft.ShapeCount >= 8)
            {
                _supportedTiers |= FaceTrackingCapability.Vrcft;
                _activeFaceTier = ResolveDefaultTier(_supportedTiers);
            }

            _springRig = AvaTrackSpringBoneRig.Build(
                instance.transform,
                manifest.SpringBones,
                _rig,
                includeHandColliders: true);
            _springRig.Attach();
        }

        public string AvatarKey => _avatarKey;

        public string DisplayName => string.IsNullOrWhiteSpace(_manifest.DisplayName)
            ? _root.name
            : _manifest.DisplayName;

        public AvatarFormatKind FormatKind => AvatarFormatKind.AvaTrackBundle;

        public FaceTrackingCapability SupportedFaceTiers => _supportedTiers;

        public FaceTrackingCapability ActiveFaceTier
        {
            get => _activeFaceTier;
            set
            {
                if (value != FaceTrackingCapability.None && !_supportedTiers.HasFlag(value))
                {
                    return;
                }
                _activeFaceTier = value;
            }
        }

        public GameObject RootObject => _root;

        public Animator HumanoidAnimator => _animator;

        public IReadOnlyList<AvatarExpressionItem> Expressions => _expressions;

        public AvaTrackManifest Manifest => _manifest;

        public FaceTierDetection Detection => _detection;

        public AvaTrackSpringBoneRig SpringRig => _springRig;

        /// <summary>True when the FX <see cref="Animator"/> currently has a controller bound.</summary>
        public bool HasFxController => _animator != null && _animator.runtimeAnimatorController != null;

        public bool UsesDirectBlendshapes =>
            _activeFaceTier == FaceTrackingCapability.PerfectSync && _arkitSlots.Count > 0;

        public int BoundArkitChannelCount => _arkitSlots.Count;

        // ------------------------------------------------------------------ upper body

        public void ApplyUpperBody(UnifiedUpperBodyFrame bodyFrame)
        {
            if (bodyFrame == null || _root == null)
            {
                return;
            }

            _rig.ApplyUpperBody(bodyFrame, _leftGestureOverride, _rightGestureOverride);
        }

        // ------------------------------------------------------------------ face

        public void ApplyFace(UnifiedFaceFrame faceFrame, FaceRangeSettings rangeSettings)
        {
            if (faceFrame == null || _root == null)
            {
                return;
            }

            FaceRangeMapper.ApplyTo(faceFrame, _rangedFrame, rangeSettings);

            if (UsesDirectBlendshapes)
            {
                ApplyDirectBlendshapes(_rangedFrame);
                return;
            }

            if (_activeFaceTier == FaceTrackingCapability.Vrcft && _vrcft.HasAnything)
            {
                _vrcft.Apply(_rangedFrame);
                if (_rig.HasHumanoid) _rig.ApplyEyeGaze(_rangedFrame);
                return;
            }

            ApplyStockBlendshapes(_rangedFrame);

            if (_rig.HasHumanoid)
            {
                _rig.ApplyEyeGaze(_rangedFrame);
            }
        }

        public void SetExpression(string expressionId, float weight, bool active)
        {
            if (_root == null || string.IsNullOrWhiteSpace(expressionId))
            {
                return;
            }

            _menuItemsByKey.TryGetValue(expressionId, out AvaTrackMenuItem item);
            string parameterName = item != null && !string.IsNullOrWhiteSpace(item.ParameterName)
                ? item.ParameterName
                : expressionId;

            float onValue = item != null ? item.Value : weight;

            if (_animatorParameters.TryGetValue(parameterName, out AnimatorControllerParameterType type))
            {
                ApplyAnimatorParameter(type, parameterName, weight, onValue, active);
                UpdateExpressionState(expressionId, weight, active);
                return;
            }

            // No FX parameter: fall back to a blendshape of the same name, which is how many
            // single-mesh avatars implement expression toggles.
            if (_namedSlots.TryGetValue(ArkitBlendshapeNames.NormalizeName(parameterName), out BlendshapeSlot slot))
            {
                slot.SetNormalized(active ? Mathf.Clamp01(weight) : 0f);
                UpdateExpressionState(expressionId, weight, active);
            }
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
            _springRig?.SetHandCollision(enabled);
        }

        public void ResetToDefaultPose()
        {
            if (_root == null)
            {
                return;
            }

            _rig.ResetToRest();
            ClearDirectBlendshapes();

            foreach (KeyValuePair<ArkitBlendshape, BlendshapeSlot> pair in _arkitSlots)
            {
                pair.Value.SetRaw(0f);
            }

            foreach (KeyValuePair<string, BlendshapeSlot> pair in _namedSlots)
            {
                pair.Value.SetRaw(0f);
            }

            foreach (AvatarExpressionItem expression in _expressions)
            {
                expression.IsActive = false;
                expression.Weight = 0f;
            }
        }

        // ------------------------------------------------------------------ internals

        private static FaceTrackingCapability ResolveSupportedTiers(
            AvaTrackManifest manifest,
            FaceTierDetection detection)
        {
            FaceTrackingCapability tiers = detection.Capabilities;

            AvaTrackCapabilities caps = manifest.Capabilities;
            if (caps != null)
            {
                if (caps.PerfectSync) tiers |= FaceTrackingCapability.PerfectSync;
                if (caps.Vrcft) tiers |= FaceTrackingCapability.Vrcft;
                if (caps.VrmDefault) tiers |= FaceTrackingCapability.VrmDefault;
            }

            return tiers | FaceTrackingCapability.VrmDefault;
        }

        private static FaceTrackingCapability ResolveDefaultTier(FaceTrackingCapability supported)
        {
            if (supported.HasFlag(FaceTrackingCapability.PerfectSync)) return FaceTrackingCapability.PerfectSync;
            if (supported.HasFlag(FaceTrackingCapability.Vrcft)) return FaceTrackingCapability.Vrcft;
            return FaceTrackingCapability.VrmDefault;
        }

        private void BindFxController()
        {
            if (_animator == null)
            {
                return;
            }

            _animator.applyRootMotion = false;

            // Keep a controller the prefab already carries; only inject the bundled one if absent.
            if (_animator.runtimeAnimatorController != null)
            {
                return;
            }

            string controllerPath = _manifest.Expressions?.FxControllerPath;
            if (!string.IsNullOrWhiteSpace(controllerPath))
            {
                string assetName = Path.GetFileNameWithoutExtension(controllerPath);
                RuntimeAnimatorController fromManifest = _bundle.LoadAsset<RuntimeAnimatorController>(assetName);
                if (fromManifest != null)
                {
                    _animator.runtimeAnimatorController = fromManifest;
                    return;
                }
            }

            foreach (RuntimeAnimatorController candidate in _bundle.LoadAllAssets<RuntimeAnimatorController>())
            {
                if (candidate != null)
                {
                    _animator.runtimeAnimatorController = candidate;
                    return;
                }
            }
        }

        private void CacheAnimatorParameters()
        {
            _animatorParameters.Clear();
            if (_animator == null || _animator.runtimeAnimatorController == null)
            {
                return;
            }

            foreach (AnimatorControllerParameter parameter in _animator.parameters)
            {
                _animatorParameters[parameter.name] = parameter.type;
            }
        }

        private void BuildFaceSlots()
        {
            _arkitSlots.Clear();
            _namedSlots.Clear();
            BlendshapeSlot.FindPrimaryFaceMesh(_root, _arkitSlots, _namedSlots);
        }

        private void BuildExpressionCatalog()
        {
            _expressions.Clear();
            _menuItemsByKey.Clear();
            _canonicalItems.Clear();

            AvaTrackExpressions expressions = _manifest.Expressions;
            if (expressions == null)
            {
                return;
            }

            FlattenMenuItems(expressions.MenuItems);

            // Parameters that have no menu entry are still reachable by name.
            foreach (AvaTrackExpressionParameter parameter in expressions.Parameters)
            {
                if (parameter == null || string.IsNullOrWhiteSpace(parameter.Name))
                {
                    continue;
                }

                if (_menuItemsByKey.ContainsKey(parameter.Name))
                {
                    continue;
                }

                var synthetic = new AvaTrackMenuItem
                {
                    Name = parameter.Name,
                    ParameterName = parameter.Name,
                    ControlType = parameter.ValueType == "Bool" ? "Toggle" : "RadialPuppet",
                    Value = parameter.DefaultValue,
                };

                _menuItemsByKey[parameter.Name] = synthetic;
                _canonicalItems.Add(synthetic);
            }

            // One row per control, keyed by the stable parameter name so a menu label and a parameter
            // name never produce two entries for the same toggle.
            foreach (AvaTrackMenuItem item in _canonicalItems)
            {
                string id = KeyFor(item);
                _expressions.Add(new AvatarExpressionItem
                {
                    Id = id,
                    DisplayName = string.IsNullOrWhiteSpace(item.Name) ? id : item.Name,
                    Category = string.IsNullOrWhiteSpace(item.ControlType) ? "Expression" : item.ControlType,
                    IsToggle = IsToggleControl(item.ControlType),
                    IsActive = false,
                    Weight = 0f,
                });
            }
        }

        private static string KeyFor(AvaTrackMenuItem item)
        {
            return !string.IsNullOrWhiteSpace(item.ParameterName) ? item.ParameterName : item.Name;
        }

        private void FlattenMenuItems(List<AvaTrackMenuItem> items)
        {
            if (items == null)
            {
                return;
            }

            foreach (AvaTrackMenuItem item in items)
            {
                if (item == null)
                {
                    continue;
                }

                string key = KeyFor(item);
                if (!string.IsNullOrWhiteSpace(key))
                {
                    if (!_canonicalItems.Contains(item))
                    {
                        _canonicalItems.Add(item);
                    }

                    _menuItemsByKey[key] = item;

                    // Let callers address the control by its visible menu label as well.
                    if (!string.IsNullOrWhiteSpace(item.Name) && !string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase))
                    {
                        _menuItemsByKey[item.Name] = item;
                    }
                }

                FlattenMenuItems(item.SubMenu);
            }
        }

        private static bool IsToggleControl(string controlType)
        {
            return string.Equals(controlType, "Toggle", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(controlType, "Button", StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyAnimatorParameter(
            AnimatorControllerParameterType type,
            string parameterName,
            float weight,
            float onValue,
            bool active)
        {
            switch (type)
            {
                case AnimatorControllerParameterType.Bool:
                    _animator.SetBool(parameterName, active);
                    break;

                case AnimatorControllerParameterType.Trigger:
                    if (active)
                    {
                        _animator.SetTrigger(parameterName);
                    }
                    break;

                case AnimatorControllerParameterType.Int:
                    _animator.SetInteger(parameterName, active ? Mathf.RoundToInt(onValue) : 0);
                    break;

                case AnimatorControllerParameterType.Float:
                    _animator.SetFloat(parameterName, active ? Mathf.Clamp01(weight) : 0f);
                    break;
            }
        }

        private void UpdateExpressionState(string expressionId, float weight, bool active)
        {
            for (int i = 0; i < _expressions.Count; i++)
            {
                AvatarExpressionItem item = _expressions[i];
                if (string.Equals(item.Id, expressionId, StringComparison.OrdinalIgnoreCase))
                {
                    item.IsActive = active;
                    item.Weight = weight;
                    return;
                }
            }
        }

        private void ApplyDirectBlendshapes(UnifiedFaceFrame frame)
        {
            Array.Clear(_pendingDirectWeights, 0, _pendingDirectWeights.Length);

            foreach (KeyValuePair<ArkitBlendshape, BlendshapeSlot> pair in _arkitSlots)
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
            Array.Clear(_pendingDirectWeights, 0, _pendingDirectWeights.Length);
            _hasPendingDirectWeights = false;
        }

        private void EnsureLateApplier()
        {
            if (_lateApplier != null || _root == null)
            {
                return;
            }

            // An FX animator can drive the same blendshapes; re-apply after it to keep tracking in control.
            _lateApplier = _root.GetComponent<LateBlendshapeReapplier>()
                ?? _root.AddComponent<LateBlendshapeReapplier>();
            _lateApplier.Bind(this);
        }

        public void ReapplyDirectBlendshapes()
        {
            if (!_hasPendingDirectWeights)
            {
                return;
            }

            foreach (KeyValuePair<ArkitBlendshape, BlendshapeSlot> pair in _arkitSlots)
            {
                int index = (int)pair.Key;
                if (index >= 0 && index < _pendingDirectWeights.Length)
                {
                    pair.Value.SetRaw(_pendingDirectWeights[index]);
                }
            }
        }

        /// <summary>
        /// Drives whatever stock blendshapes the avatar actually has (Joy, Blink_L, A/I/U/E/O, vrc.v_*)
        /// from the synthesized expression weights.
        /// </summary>
        private void ApplyStockBlendshapes(UnifiedFaceFrame frame)
        {
            if (_namedSlots.Count == 0)
            {
                return;
            }

            VrmExpressionWeights weights = ArkitToVrmExpression.Synthesize(frame);

            foreach (KeyValuePair<string, BlendshapeSlot> pair in _namedSlots)
            {
                if (ArkitToVrcDefault.TryGetWeight(pair.Key, weights, out float value))
                {
                    pair.Value.SetNormalized(value);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            try
            {
                _springRig?.Dispose();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AvaTrackBundleAdapter] Spring bone dispose failed: {ex.Message}");
            }

            if (_root != null)
            {
                UnityEngine.Object.DestroyImmediate(_root);
            }

            if (_bundle != null)
            {
                _bundle.Unload(true);
            }

            _arkitSlots.Clear();
            _namedSlots.Clear();
            _expressions.Clear();
            _menuItemsByKey.Clear();
            _canonicalItems.Clear();
            _animatorParameters.Clear();
        }
    }
}
