using System;
using UnityEngine;

namespace AvaTrack.Core.Tracking
{
    public enum TrackingSourceMode
    {
        // Hybrid is the Tracking Kit's "Auto": every input runs, each part uses the best fresh signal.
        WebcamOnly = 0,
        IPhoneOnly = 1,
        Hybrid = 2
    }

    public enum MotionStylePreset
    {
        Normal = 0,
        Dynamic = 1,
        Flat = 2,
        Custom = 3
    }

    public enum ResponsivenessPreset
    {
        Realtime = 0,
        Snappy = 1,
        Smooth = 2,
        Slow = 3,
        Smoothest = 4
    }

    /// <summary>How much CPU the webcam tracker may use.</summary>
    public enum TrackerMode
    {
        Fluid = 0,  // every camera frame
        Smooth = 1, // up to 30 inferences/s, hands searched less often when none are visible
        Eco = 2,    // up to 20 inferences/s, same hand saving
        Light = 3   // OpenSeeFace face only (lowest CPU); body follows the head
    }

    public enum LipSyncBlendMode
    {
        Disabled = 0,
        MaxBlend = 1,
        MicPriority = 2,
        VowelBlend = 3   // mic picks the vowel shape, the camera's jaw sets how open
    }

    /// <summary>
    /// Normalized facial tracking frame carrying all 52 ARKit weights plus head and eye transforms.
    /// </summary>
    public sealed class UnifiedFaceFrame
    {
        public float[] Blendshapes { get; } = new float[(int)ArkitBlendshape.Count];
        public Quaternion HeadRotation { get; set; } = Quaternion.identity;
        public Vector3 HeadPosition { get; set; } = Vector3.zero;
        public Quaternion LeftEyeRotation { get; set; } = Quaternion.identity;
        public Quaternion RightEyeRotation { get; set; } = Quaternion.identity;
        public double TimestampSeconds { get; set; }
        public float Confidence { get; set; }
        public bool IsValid { get; set; }

        public float GetWeight(ArkitBlendshape shape) => Blendshapes[(int)shape];

        public void SetWeight(ArkitBlendshape shape, float value)
        {
            Blendshapes[(int)shape] = Mathf.Clamp01(value);
        }

        public void Clear()
        {
            Array.Clear(Blendshapes, 0, Blendshapes.Length);
            HeadRotation = Quaternion.identity;
            HeadPosition = Vector3.zero;
            LeftEyeRotation = Quaternion.identity;
            RightEyeRotation = Quaternion.identity;
            TimestampSeconds = 0;
            Confidence = 0f;
            IsValid = false;
        }
    }

    /// <summary>
    /// 15 finger curl/spread rotations + wrist pose for one tracked hand.
    /// </summary>
    public sealed class HandPoseFrame
    {
        public bool IsTracked { get; set; }
        public float Confidence { get; set; }

        /// <summary>How much of the tracked pose to apply (1 = fully, 0 = rest pose); eased by the router.</summary>
        public float Weight { get; set; } = 1f;

        /// <summary>Capture time of the detection this pose came from.</summary>
        public double TimestampSeconds { get; set; }
        public Quaternion WristRotation { get; set; } = Quaternion.identity;
        public Vector3 WristPosition { get; set; } = Vector3.zero;

        /// <summary>
        /// Arm reconstructed from where the hand is (two-bone IK from the shoulder), for when the body model cannot
        /// see the elbow. Same encoding as the body frame's upper/lower arm rotations.
        /// </summary>
        public bool HasArm { get; set; }
        public Quaternion ArmUpper { get; set; } = Quaternion.identity;
        public Quaternion ArmLower { get; set; } = Quaternion.identity;

        // Indexed by 5 fingers * 3 phalanges (Thumb, Index, Middle, Ring, Little)
        public Quaternion[] FingerRotations { get; } = new Quaternion[15];

        public HandPoseFrame()
        {
            Reset();
        }

        public void Reset()
        {
            IsTracked = false;
            Confidence = 0f;
            Weight = 1f;
            TimestampSeconds = 0;
            WristRotation = Quaternion.identity;
            WristPosition = Vector3.zero;
            HasArm = false;
            ArmUpper = Quaternion.identity;
            ArmLower = Quaternion.identity;
            for (int i = 0; i < FingerRotations.Length; i++)
            {
                FingerRotations[i] = Quaternion.identity;
            }
        }
    }

    /// <summary>
    /// Normalized upper-body and dual-hand tracking snapshot.
    /// </summary>
    public sealed class UnifiedUpperBodyFrame
    {
        public Quaternion SpineRotation { get; set; } = Quaternion.identity;
        public Quaternion ChestRotation { get; set; } = Quaternion.identity;
        public Quaternion NeckRotation { get; set; } = Quaternion.identity;
        public Quaternion HeadRotation { get; set; } = Quaternion.identity;
        public Vector3 RootPositionOffset { get; set; } = Vector3.zero;

        public Quaternion LeftShoulderRotation { get; set; } = Quaternion.identity;
        public Quaternion LeftUpperArmRotation { get; set; } = Quaternion.identity;
        public Quaternion LeftLowerArmRotation { get; set; } = Quaternion.identity;

        public Quaternion RightShoulderRotation { get; set; } = Quaternion.identity;
        public Quaternion RightUpperArmRotation { get; set; } = Quaternion.identity;
        public Quaternion RightLowerArmRotation { get; set; } = Quaternion.identity;

        /// <summary>Pose-model visibility (0..1) of each elbow+wrist; low means the arm left the frame.</summary>
        public float LeftArmVisibility { get; set; } = 1f;
        public float RightArmVisibility { get; set; } = 1f;

        public HandPoseFrame LeftHand { get; } = new HandPoseFrame();
        public HandPoseFrame RightHand { get; } = new HandPoseFrame();

        public double TimestampSeconds { get; set; }
        public float Confidence { get; set; }
        public bool IsValid { get; set; }
    }

    /// <summary>
    /// Calibration baseline captured during 1-click Body/Face setup or 10-second Expression Range capture.
    /// </summary>
    public sealed class CalibrationData
    {
        public bool HasBodyCalibration { get; set; }
        public bool HasFaceCalibration { get; set; }
        public Quaternion NeutralHeadRotation { get; set; } = Quaternion.identity;
        public Vector3 NeutralHeadPosition { get; set; } = Vector3.zero;
        public Quaternion NeutralSpineRotation { get; set; } = Quaternion.identity;

        public float[] ObservedFaceMin { get; } = new float[(int)ArkitBlendshape.Count];
        public float[] ObservedFaceMax { get; } = new float[(int)ArkitBlendshape.Count];

        public CalibrationData()
        {
            ResetFaceRange();
        }

        public void ResetFaceRange()
        {
            HasFaceCalibration = false;
            for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
            {
                ObservedFaceMin[i] = 0f;
                ObservedFaceMax[i] = 1f;
            }
        }
    }
}
