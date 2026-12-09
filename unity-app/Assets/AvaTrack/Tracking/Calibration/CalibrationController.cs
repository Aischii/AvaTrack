using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Tracking.Calibration
{
    /// <summary>
    /// Handles 1-click neutral body/face calibration and 10-second facial expression range capture.
    /// </summary>
    public sealed class CalibrationController
    {
        public CalibrationData Data { get; } = new CalibrationData();

        public bool IsQuickCalibrating { get; private set; }
        public bool IsFaceRangeCalibrating { get; private set; }
        public float CalibrationProgress01 { get; private set; }

        private double _sessionStartTime;
        private float _sessionDuration;

        // Accumulators for quick 3-second averaging
        private int _sampleCount;
        private Vector3 _headEulerAccum;
        private Vector3 _spineEulerAccum;
        private readonly float[] _neutralFaceAccum = new float[(int)ArkitBlendshape.Count];

        public void CaptureNeutralBaseline(UnifiedFaceFrame rawFace, UnifiedUpperBodyFrame rawBody)
        {
            if (rawFace != null && rawFace.IsValid)
            {
                Data.NeutralHeadRotation = rawFace.HeadRotation;
                Data.NeutralHeadPosition = rawFace.HeadPosition;
            }

            if (rawBody != null && rawBody.IsValid)
            {
                Data.NeutralSpineRotation = rawBody.SpineRotation;
                if (rawFace == null || !rawFace.IsValid)
                {
                    Data.NeutralHeadRotation = rawBody.HeadRotation;
                }
                Data.HasBodyCalibration = true;
            }
            else if (rawFace != null && rawFace.IsValid)
            {
                Data.HasBodyCalibration = true;
            }
        }

        // ---- Automatic re-zero ----
        public const float RezeroStillSeconds = 10f, RezeroStillDegrees = 6f, RezeroMinOffsetDegrees = 4f, RezeroBlendSeconds = 8f;
        private Quaternion _rezeroAnchor = Quaternion.identity;
        private float _rezeroStill;

        /// <summary>
        /// When the head has rested in one new position for <see cref="RezeroStillSeconds"/>, the neutral slowly
        /// moves to it (about <see cref="RezeroBlendSeconds"/>), so leaning back in your chair becomes the new
        /// straight-ahead. Any movement restarts the wait. Feed the raw, uncalibrated head every frame.
        /// </summary>
        public void AutoRezero(Quaternion rawHead, float dt)
        {
            if (!Data.HasBodyCalibration || dt <= 0f) return;
            if (Quaternion.Angle(rawHead, _rezeroAnchor) > RezeroStillDegrees)
            {
                _rezeroAnchor = rawHead;
                _rezeroStill = 0f;
                return;
            }
            _rezeroAnchor = Quaternion.Slerp(_rezeroAnchor, rawHead, Mathf.Clamp01(dt * 2f));
            _rezeroStill += dt;
            if (_rezeroStill < RezeroStillSeconds) return;
            if (Quaternion.Angle(Data.NeutralHeadRotation, _rezeroAnchor) < RezeroMinOffsetDegrees) return;
            Data.NeutralHeadRotation = Quaternion.Slerp(Data.NeutralHeadRotation, _rezeroAnchor, Mathf.Clamp01(dt / RezeroBlendSeconds * 3f));
        }

        public void BeginQuickCalibration(double nowSeconds, float durationSeconds = 3.0f)
        {
            IsQuickCalibrating = true;
            IsFaceRangeCalibrating = false;
            _sessionStartTime = nowSeconds;
            _sessionDuration = Mathf.Max(0.1f, durationSeconds);
            CalibrationProgress01 = 0f;
            _sampleCount = 0;
            _headEulerAccum = Vector3.zero;
            _spineEulerAccum = Vector3.zero;
            System.Array.Clear(_neutralFaceAccum, 0, _neutralFaceAccum.Length);
        }

        public void SampleQuickCalibration(UnifiedFaceFrame rawFace, UnifiedUpperBodyFrame rawBody, double nowSeconds)
        {
            if (!IsQuickCalibrating) return;

            if (rawFace != null && rawFace.IsValid)
            {
                _headEulerAccum += WrapSignedEuler(rawFace.HeadRotation.eulerAngles);
                for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
                {
                    _neutralFaceAccum[i] += rawFace.Blendshapes[i];
                }
            }

            if (rawBody != null && rawBody.IsValid)
            {
                _spineEulerAccum += WrapSignedEuler(rawBody.SpineRotation.eulerAngles);
            }

            _sampleCount++;

            float elapsed = (float)(nowSeconds - _sessionStartTime);
            CalibrationProgress01 = Mathf.Clamp01(elapsed / _sessionDuration);

            if (elapsed >= _sessionDuration && _sampleCount > 0)
            {
                float inv = 1.0f / _sampleCount;
                Data.NeutralHeadRotation = Quaternion.Euler(_headEulerAccum * inv);
                Data.NeutralSpineRotation = Quaternion.Euler(_spineEulerAccum * inv);
                Data.HasBodyCalibration = true;

                for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
                {
                    Data.ObservedFaceMin[i] = Mathf.Clamp01(_neutralFaceAccum[i] * inv);
                    if (Data.ObservedFaceMax[i] <= Data.ObservedFaceMin[i] + 0.05f)
                    {
                        Data.ObservedFaceMax[i] = 1f;
                    }
                }
                // The resting face is now the zero point (a relaxed squint or parted lips read as 0).
                Data.HasFaceCalibration = true;

                IsQuickCalibrating = false;
                CalibrationProgress01 = 1f;
            }
        }

        public void BeginFaceRangeCalibration(double nowSeconds, float durationSeconds = 10.0f)
        {
            IsFaceRangeCalibrating = true;
            IsQuickCalibrating = false;
            _sessionStartTime = nowSeconds;
            _sessionDuration = Mathf.Max(0.5f, durationSeconds);
            CalibrationProgress01 = 0f;

            for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
            {
                Data.ObservedFaceMin[i] = 1f;
                Data.ObservedFaceMax[i] = 0f;
            }
        }

        public void SampleFaceRange(UnifiedFaceFrame rawFace, double nowSeconds)
        {
            if (!IsFaceRangeCalibrating) return;

            if (rawFace != null && rawFace.IsValid)
            {
                for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
                {
                    float v = rawFace.Blendshapes[i];
                    if (v < Data.ObservedFaceMin[i]) Data.ObservedFaceMin[i] = v;
                    if (v > Data.ObservedFaceMax[i]) Data.ObservedFaceMax[i] = v;
                }
            }

            float elapsed = (float)(nowSeconds - _sessionStartTime);
            CalibrationProgress01 = Mathf.Clamp01(elapsed / _sessionDuration);

            if (elapsed >= _sessionDuration)
            {
                for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
                {
                    if (Data.ObservedFaceMax[i] - Data.ObservedFaceMin[i] < 0.05f)
                    {
                        Data.ObservedFaceMin[i] = 0f;
                        Data.ObservedFaceMax[i] = 1f;
                    }
                }
                Data.HasFaceCalibration = true;
                IsFaceRangeCalibrating = false;
                CalibrationProgress01 = 1f;
            }
        }

        public void ClearAll()
        {
            IsQuickCalibrating = false;
            IsFaceRangeCalibrating = false;
            CalibrationProgress01 = 0f;
            Data.HasBodyCalibration = false;
            Data.NeutralHeadRotation = Quaternion.identity;
            Data.NeutralHeadPosition = Vector3.zero;
            Data.NeutralSpineRotation = Quaternion.identity;
            Data.ResetFaceRange();
        }

        public void ApplyCalibration(UnifiedFaceFrame face, UnifiedUpperBodyFrame body)
        {
            if (face != null && face.IsValid)
            {
                if (Data.HasBodyCalibration)
                {
                    face.HeadRotation = Quaternion.Inverse(Data.NeutralHeadRotation) * face.HeadRotation;
                    face.HeadPosition -= Data.NeutralHeadPosition;
                }

                if (Data.HasFaceCalibration)
                {
                    for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
                    {
                        float min = Data.ObservedFaceMin[i];
                        float max = Data.ObservedFaceMax[i];
                        float span = max - min;
                        if (span >= 0.05f)
                        {
                            face.Blendshapes[i] = Mathf.Clamp01((face.Blendshapes[i] - min) / span);
                        }
                    }
                }
            }

            if (body != null && body.IsValid && Data.HasBodyCalibration)
            {
                body.SpineRotation = Quaternion.Inverse(Data.NeutralSpineRotation) * body.SpineRotation;
            }
        }

        private static Vector3 WrapSignedEuler(Vector3 euler)
        {
            return new Vector3(
                WrapSignedAngle(euler.x),
                WrapSignedAngle(euler.y),
                WrapSignedAngle(euler.z));
        }

        private static float WrapSignedAngle(float a)
        {
            a %= 360f;
            if (a > 180f) a -= 360f;
            if (a < -180f) a += 360f;
            return a;
        }
    }
}
