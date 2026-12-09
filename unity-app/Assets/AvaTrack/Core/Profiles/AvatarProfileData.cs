using System;
using System.Collections.Generic;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Core.Profiles
{
    [Serializable]
    public sealed class RangePair
    {
        public float min = 0f;
        public float max = 1f;
    }

    [Serializable]
    public sealed class FaceRangeSettings
    {
        public RangePair eyelids = new RangePair { min = 0f, max = 0.85f };
        public RangePair gaze = new RangePair { min = 0f, max = 1f };
        public RangePair brows = new RangePair { min = 0f, max = 1f };
        public RangePair cheeks = new RangePair { min = 0f, max = 1f };
        public RangePair mouthOpen = new RangePair { min = 0f, max = 0.85f };
        public RangePair mouthLateral = new RangePair { min = 0f, max = 0.50f };
    }

    [Serializable]
    public sealed class FaceMappingSettings
    {
        public string modeOverride = "Auto";
        public FaceRangeSettings ranges = new FaceRangeSettings();
    }

    [Serializable]
    public sealed class ProfileCalibrationDto
    {
        public bool hasBodyCalibration;
        public bool hasFaceCalibration;
        public Vector3 neutralHeadEuler;
        public Vector3 neutralSpineEuler;
        public Dictionary<string, float> observedFaceMin = new Dictionary<string, float>();
        public Dictionary<string, float> observedFaceMax = new Dictionary<string, float>();
    }

    [Serializable]
    public sealed class ProfileCameraDto
    {
        public float fieldOfView = 20f;
        public Vector3 position = new Vector3(0f, 1.35f, 2.2f);
        public Vector3 eulerAngles = new Vector3(0f, 180f, 0f);

        /// <summary>True once the user has moved the view; false means auto-frame on load.</summary>
        public bool isCustom;

        /// <summary>Distance from the camera to its orbit pivot, in metres.</summary>
        public float orbitDistance = 1.5f;
    }

    [Serializable]
    public sealed class HotkeyBindingDto
    {
        public string keyBinding = string.Empty;
        public string actionType = "Expression";
        public string targetName = string.Empty;
        public float value = 1f;
    }

    /// <summary>
    /// Serializable per-avatar profile matching schemas/avatar-profile.schema.json.
    /// </summary>
    [Serializable]
    public sealed class AvatarProfileData
    {
        public string schemaVersion = "1.0.0";
        public string avatarKey = string.Empty;
        public string displayName = string.Empty;
        public TrackingSourceMode trackingSourceMode = TrackingSourceMode.WebcamOnly;
        public MotionStylePreset motionStyle = MotionStylePreset.Normal;
        public ResponsivenessPreset responsiveness = ResponsivenessPreset.Snappy;
        public bool mirrorTracking = true;
        public bool allowForwardBackMovement = true;
        public float distanceToCameraCm = 80f;
        public bool handsCollideWithSpringBones = true;
        public FaceMappingSettings faceMapping = new FaceMappingSettings();
        public ProfileCalibrationDto calibration = new ProfileCalibrationDto();
        public ProfileCameraDto camera = new ProfileCameraDto();
        public List<HotkeyBindingDto> hotkeys = new List<HotkeyBindingDto>();

        public FaceTrackingCapability ResolveFaceTier(FaceTrackingCapability detected)
        {
            if (Enum.TryParse<FaceTrackingCapability>(faceMapping.modeOverride, true, out var parsed)
                && parsed != FaceTrackingCapability.None
                && detected.HasFlag(parsed))
            {
                return parsed;
            }

            if (detected.HasFlag(FaceTrackingCapability.PerfectSync)) return FaceTrackingCapability.PerfectSync;
            if (detected.HasFlag(FaceTrackingCapability.Vrcft)) return FaceTrackingCapability.Vrcft;
            return FaceTrackingCapability.VrmDefault;
        }
    }
}
