using System;
using AvaTrack.Core.Profiles;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Core.Avatars
{
    /// <summary>
    /// Slider groups from docs/02 §3 (Eyelids, Gaze, Brows, Cheeks, Mouth Open, Mouth Lateral).
    /// </summary>
    public enum FaceGroup
    {
        Eyelids = 0,
        Gaze = 1,
        Brows = 2,
        Cheeks = 3,
        MouthOpen = 4,
        MouthLateral = 5,
        Other = 6,
    }

    /// <summary>
    /// Maps each of the 52 ARKit channels onto the range-slider group that governs it.
    /// </summary>
    public static class FaceGroupMap
    {
        private static readonly FaceGroup[] Groups = BuildGroups();

        public static FaceGroup GroupOf(ArkitBlendshape shape)
        {
            int index = (int)shape;
            if (index < 0 || index >= Groups.Length)
            {
                return FaceGroup.Other;
            }
            return Groups[index];
        }

        /// <summary>Resolves the min/max pair that applies to <paramref name="group"/>.</summary>
        public static RangePair RangeOf(FaceRangeSettings settings, FaceGroup group)
        {
            if (settings == null)
            {
                return null;
            }

            switch (group)
            {
                case FaceGroup.Eyelids: return settings.eyelids;
                case FaceGroup.Gaze: return settings.gaze;
                case FaceGroup.Brows: return settings.brows;
                case FaceGroup.Cheeks: return settings.cheeks;
                case FaceGroup.MouthOpen: return settings.mouthOpen;
                case FaceGroup.MouthLateral: return settings.mouthLateral;
                default: return null;
            }
        }

        private static FaceGroup[] BuildGroups()
        {
            var groups = new FaceGroup[(int)ArkitBlendshape.Count];

            // Default: ungrouped channels pass through untouched.
            for (int i = 0; i < groups.Length; i++)
            {
                groups[i] = FaceGroup.Other;
            }

            Set(groups, FaceGroup.Eyelids,
                ArkitBlendshape.EyeBlinkLeft, ArkitBlendshape.EyeBlinkRight,
                ArkitBlendshape.EyeWideLeft, ArkitBlendshape.EyeWideRight,
                ArkitBlendshape.EyeSquintLeft, ArkitBlendshape.EyeSquintRight);

            Set(groups, FaceGroup.Gaze,
                ArkitBlendshape.EyeLookDownLeft, ArkitBlendshape.EyeLookInLeft,
                ArkitBlendshape.EyeLookOutLeft, ArkitBlendshape.EyeLookUpLeft,
                ArkitBlendshape.EyeLookDownRight, ArkitBlendshape.EyeLookInRight,
                ArkitBlendshape.EyeLookOutRight, ArkitBlendshape.EyeLookUpRight);

            Set(groups, FaceGroup.Brows,
                ArkitBlendshape.BrowDownLeft, ArkitBlendshape.BrowDownRight,
                ArkitBlendshape.BrowInnerUp,
                ArkitBlendshape.BrowOuterUpLeft, ArkitBlendshape.BrowOuterUpRight);

            Set(groups, FaceGroup.Cheeks,
                ArkitBlendshape.CheekPuff,
                ArkitBlendshape.CheekSquintLeft, ArkitBlendshape.CheekSquintRight);

            // TongueOut deliberately stays in FaceGroup.Other: it is not a range-slider channel in docs/02 §3.
            Set(groups, FaceGroup.MouthOpen,
                ArkitBlendshape.JawOpen, ArkitBlendshape.JawForward,
                ArkitBlendshape.MouthClose,
                ArkitBlendshape.MouthFunnel, ArkitBlendshape.MouthPucker);

            Set(groups, FaceGroup.MouthLateral,
                ArkitBlendshape.JawLeft, ArkitBlendshape.JawRight,
                ArkitBlendshape.MouthLeft, ArkitBlendshape.MouthRight,
                ArkitBlendshape.MouthSmileLeft, ArkitBlendshape.MouthSmileRight,
                ArkitBlendshape.MouthFrownLeft, ArkitBlendshape.MouthFrownRight,
                ArkitBlendshape.MouthDimpleLeft, ArkitBlendshape.MouthDimpleRight,
                ArkitBlendshape.MouthStretchLeft, ArkitBlendshape.MouthStretchRight,
                ArkitBlendshape.MouthRollLower, ArkitBlendshape.MouthRollUpper,
                ArkitBlendshape.MouthShrugLower, ArkitBlendshape.MouthShrugUpper,
                ArkitBlendshape.MouthPressLeft, ArkitBlendshape.MouthPressRight,
                ArkitBlendshape.MouthLowerDownLeft, ArkitBlendshape.MouthLowerDownRight,
                ArkitBlendshape.MouthUpperUpLeft, ArkitBlendshape.MouthUpperUpRight);

            return groups;
        }

        private static void Set(FaceGroup[] groups, FaceGroup group, params ArkitBlendshape[] shapes)
        {
            for (int i = 0; i < shapes.Length; i++)
            {
                groups[(int)shapes[i]] = group;
            }
        }
    }

    /// <summary>
    /// Applies per-avatar min/max calibration so a given webcam's smile or blink actually reaches 0 and 1.
    /// </summary>
    public static class FaceRangeMapper
    {
        /// <summary>
        /// Remaps <paramref name="value"/> from the configured [min, max] window into [0, 1].
        /// A degenerate (or inverted) window degrades to a clamp rather than dividing by zero.
        /// </summary>
        public static float Apply(float value, RangePair range)
        {
            if (range == null)
            {
                return Mathf.Clamp01(value);
            }

            float min = range.min;
            float max = range.max;

            if (max <= min)
            {
                return Mathf.Clamp01(value);
            }

            return Mathf.Clamp01((value - min) / (max - min));
        }

        /// <summary>Refreshes a single channel of <paramref name="frame"/> in place using the active ranges.</summary>
        public static void ApplyInPlace(UnifiedFaceFrame frame, FaceRangeSettings settings)
        {
            if (frame == null || settings == null)
            {
                return;
            }

            for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
            {
                var shape = (ArkitBlendshape)i;
                RangePair range = FaceGroupMap.RangeOf(settings, FaceGroupMap.GroupOf(shape));
                if (range == null)
                {
                    continue;
                }

                frame.Blendshapes[i] = Apply(frame.Blendshapes[i], range);
            }
        }

        /// <summary>
        /// Copies <paramref name="source"/> into <paramref name="destination"/> with ranges applied.
        /// Use this when the raw tracking frame must stay untouched for fusion/debugging.
        /// </summary>
        public static void ApplyTo(UnifiedFaceFrame source, UnifiedFaceFrame destination, FaceRangeSettings settings)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            Array.Copy(source.Blendshapes, destination.Blendshapes, source.Blendshapes.Length);
            destination.HeadRotation = source.HeadRotation;
            destination.HeadPosition = source.HeadPosition;
            destination.LeftEyeRotation = source.LeftEyeRotation;
            destination.RightEyeRotation = source.RightEyeRotation;
            destination.Confidence = source.Confidence;
            destination.IsValid = source.IsValid;
            destination.TimestampSeconds = source.TimestampSeconds;

            ApplyInPlace(destination, settings);
        }
    }
}
