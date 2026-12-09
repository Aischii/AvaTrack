using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Tracking.Fusion
{
    /// <summary>
    /// Glides the router's output between camera samples so a 15–30 fps tracker moves smoothly at the app's
    /// frame rate. When a new sample arrives, the pose on screen becomes the start point and the output eases to
    /// the router's (still-settling) result over one sample interval: at most one camera frame of extra delay,
    /// never overshoot.
    /// </summary>
    public sealed class FrameInterpolator
    {
        private readonly Stream<UnifiedFaceFrame> _face = new Stream<UnifiedFaceFrame>(() => new UnifiedFaceFrame());
        private readonly Stream<UnifiedUpperBodyFrame> _body = new Stream<UnifiedUpperBodyFrame>(() => new UnifiedUpperBodyFrame());

        public bool Enabled { get; set; } = true;

        /// <summary>Current estimate of the time between camera samples (seconds).</summary>
        public float FaceInterval => _face.Interval;
        public float BodyInterval => _body.Interval;

        public void Reset()
        {
            _face.Reset();
            _body.Reset();
        }

        /// <summary>Interpolates <paramref name="frame"/> in place. <paramref name="sampleStamp"/> changes when a new camera result arrives.</summary>
        public void Face(UnifiedFaceFrame frame, double sampleStamp, double now)
        {
            if (!Enabled || frame == null || !frame.IsValid) return;
            float a = _face.Advance(sampleStamp, now, frame, CopyFace);
            if (a < 0f) return;
            UnifiedFaceFrame from = _face.From;
            for (int i = 0; i < frame.Blendshapes.Length; i++) frame.Blendshapes[i] = Mathf.Lerp(from.Blendshapes[i], frame.Blendshapes[i], a);
            frame.HeadRotation = Quaternion.Slerp(from.HeadRotation, frame.HeadRotation, a);
            frame.HeadPosition = Vector3.Lerp(from.HeadPosition, frame.HeadPosition, a);
            frame.LeftEyeRotation = Quaternion.Slerp(from.LeftEyeRotation, frame.LeftEyeRotation, a);
            frame.RightEyeRotation = Quaternion.Slerp(from.RightEyeRotation, frame.RightEyeRotation, a);
            CopyFace(frame, _face.Shown);
        }

        public void Body(UnifiedUpperBodyFrame frame, double sampleStamp, double now)
        {
            if (!Enabled || frame == null || !frame.IsValid) return;
            float a = _body.Advance(sampleStamp, now, frame, CopyBody);
            if (a < 0f) return;
            UnifiedUpperBodyFrame f = _body.From;
            frame.SpineRotation = Quaternion.Slerp(f.SpineRotation, frame.SpineRotation, a);
            frame.ChestRotation = Quaternion.Slerp(f.ChestRotation, frame.ChestRotation, a);
            frame.NeckRotation = Quaternion.Slerp(f.NeckRotation, frame.NeckRotation, a);
            frame.HeadRotation = Quaternion.Slerp(f.HeadRotation, frame.HeadRotation, a);
            frame.RootPositionOffset = Vector3.Lerp(f.RootPositionOffset, frame.RootPositionOffset, a);
            frame.LeftShoulderRotation = Quaternion.Slerp(f.LeftShoulderRotation, frame.LeftShoulderRotation, a);
            frame.LeftUpperArmRotation = Quaternion.Slerp(f.LeftUpperArmRotation, frame.LeftUpperArmRotation, a);
            frame.LeftLowerArmRotation = Quaternion.Slerp(f.LeftLowerArmRotation, frame.LeftLowerArmRotation, a);
            frame.RightShoulderRotation = Quaternion.Slerp(f.RightShoulderRotation, frame.RightShoulderRotation, a);
            frame.RightUpperArmRotation = Quaternion.Slerp(f.RightUpperArmRotation, frame.RightUpperArmRotation, a);
            frame.RightLowerArmRotation = Quaternion.Slerp(f.RightLowerArmRotation, frame.RightLowerArmRotation, a);
            frame.LeftArmVisibility = Mathf.Lerp(f.LeftArmVisibility, frame.LeftArmVisibility, a);
            frame.RightArmVisibility = Mathf.Lerp(f.RightArmVisibility, frame.RightArmVisibility, a);
            LerpHand(f.LeftHand, frame.LeftHand, a);
            LerpHand(f.RightHand, frame.RightHand, a);
            CopyBody(frame, _body.Shown);
        }

        private static void LerpHand(HandPoseFrame from, HandPoseFrame to, float a)
        {
            // A hand that just appeared or vanished is eased by its Weight already; only glide between two tracked poses.
            if (!from.IsTracked || !to.IsTracked) return;
            to.Weight = Mathf.Lerp(from.Weight, to.Weight, a);
            to.WristRotation = Quaternion.Slerp(from.WristRotation, to.WristRotation, a);
            to.WristPosition = Vector3.Lerp(from.WristPosition, to.WristPosition, a);
            to.ArmUpper = Quaternion.Slerp(from.ArmUpper, to.ArmUpper, a);
            to.ArmLower = Quaternion.Slerp(from.ArmLower, to.ArmLower, a);
            for (int i = 0; i < to.FingerRotations.Length; i++)
            {
                to.FingerRotations[i] = Quaternion.Slerp(from.FingerRotations[i], to.FingerRotations[i], a);
            }
        }

        private sealed class Stream<T> where T : class
        {
            public readonly T Shown;   // what was output last frame
            public readonly T From;    // where the current glide started
            public float Interval = 1f / 15f;
            private double _stamp = double.NaN;
            private double _glideStart;
            private double _lastArrival = double.NaN;
            private double _lastNow = double.NaN;
            private bool _hasShown;
            private bool _haveGap;

            public Stream(System.Func<T> make)
            {
                Shown = make();
                From = make();
            }

            public void Reset()
            {
                _stamp = double.NaN;
                _lastArrival = double.NaN;
                _lastNow = double.NaN;
                _hasShown = false;
                _haveGap = false;
                Interval = 1f / 15f;
            }

            /// <summary>Returns the blend factor towards the live frame, or -1 to pass it through untouched.</summary>
            public float Advance(double stamp, double now, T live, System.Action<T, T> copy)
            {
                if (!_hasShown)
                {
                    copy(live, Shown);
                    _hasShown = true;
                    _stamp = stamp;
                    _lastArrival = now;
                    _lastNow = now;
                    return -1f;
                }

                if (stamp != _stamp)
                {
                    _stamp = stamp;
                    if (!double.IsNaN(_lastArrival))
                    {
                        float gap = Mathf.Clamp((float)(now - _lastArrival), 1f / 240f, 0.25f);
                        Interval = _haveGap ? Mathf.Lerp(Interval, gap, 0.2f) : gap;
                        _haveGap = true;
                    }
                    _lastArrival = now;
                    copy(Shown, From);
                    // The glide starts at the previous output, so this frame already moves on and a source that
                    // updates every frame passes straight through.
                    _glideStart = double.IsNaN(_lastNow) ? now : _lastNow;
                }
                _lastNow = now;
                return Mathf.Clamp01((float)((now - _glideStart) / Mathf.Max(1e-4f, Interval)));
            }
        }

        private static void CopyFace(UnifiedFaceFrame s, UnifiedFaceFrame d)
        {
            System.Array.Copy(s.Blendshapes, d.Blendshapes, s.Blendshapes.Length);
            d.HeadRotation = s.HeadRotation;
            d.HeadPosition = s.HeadPosition;
            d.LeftEyeRotation = s.LeftEyeRotation;
            d.RightEyeRotation = s.RightEyeRotation;
            d.IsValid = s.IsValid;
        }

        private static void CopyBody(UnifiedUpperBodyFrame s, UnifiedUpperBodyFrame d)
        {
            d.SpineRotation = s.SpineRotation; d.ChestRotation = s.ChestRotation; d.NeckRotation = s.NeckRotation;
            d.HeadRotation = s.HeadRotation; d.RootPositionOffset = s.RootPositionOffset;
            d.LeftShoulderRotation = s.LeftShoulderRotation; d.LeftUpperArmRotation = s.LeftUpperArmRotation;
            d.LeftLowerArmRotation = s.LeftLowerArmRotation; d.RightShoulderRotation = s.RightShoulderRotation;
            d.RightUpperArmRotation = s.RightUpperArmRotation; d.RightLowerArmRotation = s.RightLowerArmRotation;
            d.LeftArmVisibility = s.LeftArmVisibility; d.RightArmVisibility = s.RightArmVisibility;
            CopyHand(s.LeftHand, d.LeftHand);
            CopyHand(s.RightHand, d.RightHand);
            d.IsValid = s.IsValid;
        }

        private static void CopyHand(HandPoseFrame s, HandPoseFrame d)
        {
            d.IsTracked = s.IsTracked; d.Confidence = s.Confidence; d.Weight = s.Weight; d.TimestampSeconds = s.TimestampSeconds;
            d.WristRotation = s.WristRotation; d.WristPosition = s.WristPosition;
            d.HasArm = s.HasArm; d.ArmUpper = s.ArmUpper; d.ArmLower = s.ArmLower;
            System.Array.Copy(s.FingerRotations, d.FingerRotations, s.FingerRotations.Length);
        }
    }
}
