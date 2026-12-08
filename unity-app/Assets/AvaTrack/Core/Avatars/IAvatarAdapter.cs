using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Core.Avatars
{
    public enum AvatarFormatKind
    {
        Vrm0 = 0,
        Vrm1 = 1,
        AvaTrackBundle = 2
    }

    [Flags]
    public enum FaceTrackingCapability
    {
        None = 0,
        VrmDefault = 1 << 0,
        Vrcft = 1 << 1,
        PerfectSync = 1 << 2
    }

    public enum HandGesture
    {
        Neutral = 0,
        Fist = 1,
        Open = 2,
        Point = 3,
        Victory = 4,
        RockNRoll = 5,
        FingerGun = 6,
        ThumbsUp = 7
    }

    [Serializable]
    public sealed class AvatarExpressionItem
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Category { get; set; } = "Expression";
        public bool IsToggle { get; set; }
        public bool IsActive { get; set; }
        public float Weight { get; set; }
    }

    /// <summary>
    /// Unified runtime contract implemented by both UniVRM and VRChat .avatrack avatar adapters.
    /// </summary>
    public interface IAvatarAdapter : IDisposable
    {
        string AvatarKey { get; }
        string DisplayName { get; }
        AvatarFormatKind FormatKind { get; }
        FaceTrackingCapability SupportedFaceTiers { get; }
        FaceTrackingCapability ActiveFaceTier { get; set; }
        GameObject RootObject { get; }
        Animator HumanoidAnimator { get; }

        IReadOnlyList<AvatarExpressionItem> Expressions { get; }

        void ApplyUpperBody(UnifiedUpperBodyFrame bodyFrame);
        void ApplyFace(UnifiedFaceFrame faceFrame, Profiles.FaceRangeSettings rangeSettings);
        void SetExpression(string expressionId, float weight, bool active);
        void SetHandGestureOverride(bool isLeftHand, HandGesture? gestureOverride);
        void SetHandPhysicsCollision(bool enabled);
        void ResetToDefaultPose();
    }

    public interface IAvatarLoader
    {
        bool CanLoad(string filePath);
        Task<IAvatarAdapter> LoadAsync(string filePath, CancellationToken cancellationToken = default);
    }
}
