using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Mocap;
using AvaTrack.Core.Profiles;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// Runtime entry point that owns the active avatar. Loads either a <c>.vrm</c> or an
    /// <c>.avatrack</c> archive, applies tracking frames once per frame before physics and rendering,
    /// and persists the per-avatar profile.
    ///
    /// Runs at execution order 0 so bones are posed before UniVRM's spring bones (11010) and before
    /// the face-blendshape re-apply pass (12000).
    /// </summary>
    [DefaultExecutionOrder(0)]
    public sealed class AvaTrackAvatarHost : MonoBehaviour
    {
        [Header("Startup")]
        [Tooltip("Optional avatar to load automatically on Start. .vrm or .avatrack")]
        [SerializeField] private string _avatarPath = string.Empty;

        [Tooltip("Generate palm/finger colliders so hair reacts to hands. Requires a humanoid rig.")]
        [SerializeField] private bool _createHandColliders = true;

        [Tooltip("Persist profile changes (calibration, ranges) back to disk automatically.")]
        [SerializeField] private bool _autoSaveProfile = true;

        private readonly VrmAvatarLoader _vrmLoader = new VrmAvatarLoader();
        private readonly UnifiedFaceFrame _pendingFace = new UnifiedFaceFrame();
        private readonly UnifiedUpperBodyFrame _pendingBody = new UnifiedUpperBodyFrame();

        private AvaTrackBundleLoader _bundleLoader;
        private bool _hasFaceFrame;
        private bool _hasBodyFrame;

        /// <summary>The active adapter, or null when nothing is loaded.</summary>
        public IAvatarAdapter Current { get; private set; }

        public bool IsLoaded => Current != null;

        /// <summary>Saved per-avatar profile, created on load and persisted on unload.</summary>
        public AvatarProfileData Profile { get; private set; }

        public bool CreateHandColliders
        {
            get => _createHandColliders;
            set => _createHandColliders = value;
        }

        /// <summary>Face range sliders from the active profile, safe to use with no avatar loaded.</summary>
        public FaceRangeSettings RangeSettings =>
            Profile?.faceMapping?.ranges ?? new FaceRangeSettings();

        private AvaTrackBundleLoader BundleLoader
        {
            get
            {
                if (_bundleLoader == null)
                {
                    _bundleLoader = new AvaTrackBundleLoader(_createHandColliders);
                }
                return _bundleLoader;
            }
        }

        private async void Start()
        {
            if (string.IsNullOrWhiteSpace(_avatarPath) || !File.Exists(_avatarPath))
            {
                return;
            }

            try
            {
                await LoadAsync(_avatarPath);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvaTrackAvatarHost] Failed to load '{_avatarPath}': {ex.Message}");
            }
        }

        /// <summary>
        /// Loads an avatar by path, unloading any previous one. The loader is chosen by extension.
        /// </summary>
        public async Task<IAvatarAdapter> LoadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Avatar path is empty.", nameof(path));
            }

            // Load the replacement first so a corrupt or unsupported file keeps the current avatar intact.
            IAvatarAdapter adapter;

            if (_vrmLoader.CanLoad(path))
            {
                adapter = await _vrmLoader.LoadAsync(path, cancellationToken);
            }
            else if (BundleLoader.CanLoad(path))
            {
                adapter = await BundleLoader.LoadAsync(path, cancellationToken);
            }
            else
            {
                throw new NotSupportedException(
                    $"Unsupported avatar format '{Path.GetExtension(path)}'. Expected .vrm or .avatrack.");
            }

            Unload(applyProfile: true);

            Current = adapter;
            _skeleton = MotionSkeleton.Capture(adapter.RootObject);
            _toggled.Clear();
            _faceSeen = false;
            Profile = AvatarProfileStore.Load(adapter.AvatarKey, adapter.DisplayName);
            adapter.ActiveFaceTier = Profile.ResolveFaceTier(adapter.SupportedFaceTiers);
            adapter.SetHandPhysicsCollision(Profile.handsCollideWithSpringBones);

            _avatarPath = path;
            _hasFaceFrame = false;
            _hasBodyFrame = false;

            return adapter;
        }

        /// <summary>Pushes the latest face frame; applied on the next <see cref="LateUpdate"/>.</summary>
        public void ApplyFaceFrame(UnifiedFaceFrame frame)
        {
            if (frame == null)
            {
                return;
            }

            Array.Copy(frame.Blendshapes, _pendingFace.Blendshapes, frame.Blendshapes.Length);
            _pendingFace.HeadRotation = frame.HeadRotation;
            _pendingFace.HeadPosition = frame.HeadPosition;
            _pendingFace.LeftEyeRotation = frame.LeftEyeRotation;
            _pendingFace.RightEyeRotation = frame.RightEyeRotation;
            _pendingFace.Confidence = frame.Confidence;
            _pendingFace.IsValid = frame.IsValid;
            _pendingFace.TimestampSeconds = frame.TimestampSeconds;
            _hasFaceFrame = true;
        }

        /// <summary>Pushes the latest upper-body frame; applied on the next <see cref="LateUpdate"/>.</summary>
        public void ApplyBodyFrame(UnifiedUpperBodyFrame frame)
        {
            if (frame == null)
            {
                return;
            }

            _pendingBody.SpineRotation = frame.SpineRotation;
            _pendingBody.ChestRotation = frame.ChestRotation;
            _pendingBody.NeckRotation = frame.NeckRotation;
            _pendingBody.HeadRotation = frame.HeadRotation;
            _pendingBody.LeftShoulderRotation = frame.LeftShoulderRotation;
            _pendingBody.LeftUpperArmRotation = frame.LeftUpperArmRotation;
            _pendingBody.LeftLowerArmRotation = frame.LeftLowerArmRotation;
            _pendingBody.RightShoulderRotation = frame.RightShoulderRotation;
            _pendingBody.RightUpperArmRotation = frame.RightUpperArmRotation;
            _pendingBody.RightLowerArmRotation = frame.RightLowerArmRotation;
            _pendingBody.LeftArmVisibility = frame.LeftArmVisibility;
            _pendingBody.RightArmVisibility = frame.RightArmVisibility;
            _pendingBody.RootPositionOffset = frame.RootPositionOffset;
            CopyHand(frame.LeftHand, _pendingBody.LeftHand);
            CopyHand(frame.RightHand, _pendingBody.RightHand);
            _pendingBody.Confidence = frame.Confidence;
            _pendingBody.IsValid = frame.IsValid;
            _hasBodyFrame = true;
        }

        private static void CopyHand(HandPoseFrame src, HandPoseFrame dst)
        {
            dst.IsTracked = src.IsTracked;
            dst.Confidence = src.Confidence;
            dst.Weight = src.Weight;
            dst.TimestampSeconds = src.TimestampSeconds;
            dst.WristRotation = src.WristRotation;
            dst.WristPosition = src.WristPosition;
            dst.HasArm = src.HasArm;
            dst.ArmUpper = src.ArmUpper;
            dst.ArmLower = src.ArmLower;
            Array.Copy(src.FingerRotations, dst.FingerRotations, src.FingerRotations.Length);
        }

        /// <summary>Switches an avatar expression on or off; while on, it replaces the tracked weight.</summary>
        public void SetExpression(string expressionId, float weight, bool active)
        {
            if (active) _toggled[expressionId] = weight;
            else _toggled.Remove(expressionId);
            Current?.SetExpression(expressionId, weight, active);
        }

        private readonly Dictionary<string, float> _toggled = new Dictionary<string, float>();
        private readonly UnifiedFaceFrame _recordedFace = new UnifiedFaceFrame();
        private MotionSkeleton _skeleton;
        private bool _faceSeen;

        /// <summary>Running motion recording, sampled after the avatar is posed. Null when not recording.</summary>
        public MotionRecorder Recorder { get; private set; }

        /// <summary>False when the avatar has no humanoid skeleton to record.</summary>
        public bool CanRecordMotion => Current != null && _skeleton != null;

        public bool StartRecording()
        {
            if (!CanRecordMotion) return false;
            Recorder = new MotionRecorder(_skeleton);
            return true;
        }

        /// <summary>Ends the recording and returns it, or null when there was none.</summary>
        public MotionClip StopRecording()
        {
            MotionClip clip = Recorder?.Clip;
            Recorder = null;
            return clip;
        }

        public void SetHandGestureOverride(bool isLeftHand, HandGesture? gesture)
        {
            Current?.SetHandGestureOverride(isLeftHand, gesture);
        }

        /// <summary>Re-applies profile-driven settings (face tier, hand collision).</summary>
        public void ApplyProfile()
        {
            if (Current == null || Profile == null)
            {
                return;
            }

            Current.ActiveFaceTier = Profile.ResolveFaceTier(Current.SupportedFaceTiers);
            Current.SetHandPhysicsCollision(Profile.handsCollideWithSpringBones);
        }

        public void SaveProfile()
        {
            if (Profile == null || string.IsNullOrWhiteSpace(Profile.avatarKey))
            {
                return;
            }

            try
            {
                AvatarProfileStore.Save(Profile);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AvaTrackAvatarHost] Could not save profile: {ex.Message}");
            }
        }

        /// <summary>Disposes the active avatar, optionally saving its profile first.</summary>
        public void Unload(bool applyProfile = false)
        {
            if (applyProfile && _autoSaveProfile)
            {
                SaveProfile();
            }

            if (Current != null)
            {
                GameObject root = Current.RootObject;
                try
                {
                    Current.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[AvaTrackAvatarHost] Avatar dispose failed: {ex.Message}");
                }

                // The bundle adapter destroys its own instance; anything still standing is cleaned here.
                if (root != null)
                {
                    Destroy(root);
                }
            }

            Current = null;
            _skeleton = null;
            Recorder = null;
        }

        private void LateUpdate()
        {
            if (Current == null)
            {
                return;
            }

            if (_hasBodyFrame)
            {
                Current.ApplyUpperBody(_pendingBody);
                _hasBodyFrame = false;
            }

            if (_hasFaceFrame)
            {
                Current.ApplyFace(_pendingFace, RangeSettings);
                _hasFaceFrame = false;
                _faceSeen = true;
            }

            if (Recorder != null)
            {
                if (_faceSeen) FaceRangeMapper.ApplyTo(_pendingFace, _recordedFace, RangeSettings);
                Recorder.Sample(Time.realtimeSinceStartupAsDouble, _faceSeen ? _recordedFace : null, _toggled);
            }
        }

        private void OnDestroy()
        {
            Unload(applyProfile: true);
        }

        private void OnApplicationQuit()
        {
            SaveProfile();
        }
    }
}
