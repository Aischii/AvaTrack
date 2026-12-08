using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Tracking.Fusion
{
    /// <summary>
    /// Smoothly transitions the avatar between live tracking and a natural idle breathing + blinking pose.
    /// </summary>
    public sealed class AwayModeController
    {
        private const float BlendDurationSeconds = 0.4f;

        private float _awayWeight;
        private double _lastUpdateSeconds = -1;
        private double _nextBlinkTime = 3.5;

        public bool IsAwayModeActive { get; set; }
        public float AwayBlendWeight => _awayWeight;
        public float AutoAwayTimeoutSeconds { get; set; } = 0f;

        public void Apply(
            double currentTimeSeconds,
            bool hasLiveTracking,
            double lastTrackingTimeSeconds,
            UnifiedFaceFrame face,
            UnifiedUpperBodyFrame body)
        {
            if (_lastUpdateSeconds < 0)
            {
                _lastUpdateSeconds = currentTimeSeconds;
            }

            float dt = Mathf.Clamp((float)(currentTimeSeconds - _lastUpdateSeconds), 0f, 0.25f);
            _lastUpdateSeconds = currentTimeSeconds;

            bool timedOut = AutoAwayTimeoutSeconds > 0f &&
                            (!hasLiveTracking || (currentTimeSeconds - lastTrackingTimeSeconds) > AutoAwayTimeoutSeconds);

            float target = (IsAwayModeActive || timedOut) ? 1f : 0f;
            float step = dt / BlendDurationSeconds;
            _awayWeight = Mathf.MoveTowards(_awayWeight, target, step);

            if (_awayWeight <= 0.0001f)
            {
                return;
            }

            float smooth = Mathf.SmoothStep(0f, 1f, _awayWeight);
            float breathCycle = Mathf.Sin((float)currentTimeSeconds * 1.4f);

            // Auto-blink pulse every ~3.8 seconds while away
            float blink = 0f;
            if (currentTimeSeconds >= _nextBlinkTime)
            {
                double elapsedBlink = currentTimeSeconds - _nextBlinkTime;
                if (elapsedBlink < 0.18)
                {
                    blink = Mathf.Sin((float)(elapsedBlink / 0.18) * Mathf.PI);
                }
                else
                {
                    _nextBlinkTime = currentTimeSeconds + 3.6;
                }
            }

            if (face != null)
            {
                for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
                {
                    float idleTarget = 0f;
                    if (i == (int)ArkitBlendshape.EyeBlinkLeft || i == (int)ArkitBlendshape.EyeBlinkRight)
                    {
                        idleTarget = blink;
                    }
                    face.Blendshapes[i] = Mathf.Lerp(face.Blendshapes[i], idleTarget, smooth);
                }

                Quaternion idleHead = Quaternion.Euler(breathCycle * 1.5f, Mathf.Sin((float)currentTimeSeconds * 0.5f) * 2.5f, 0f);
                face.HeadRotation = Quaternion.Slerp(face.HeadRotation, idleHead, smooth);
                face.HeadPosition = Vector3.Lerp(face.HeadPosition, Vector3.zero, smooth);
                face.LeftEyeRotation = Quaternion.Slerp(face.LeftEyeRotation, Quaternion.identity, smooth);
                face.RightEyeRotation = Quaternion.Slerp(face.RightEyeRotation, Quaternion.identity, smooth);
                face.IsValid = true;
            }

            if (body != null)
            {
                Quaternion idleChest = Quaternion.Euler(breathCycle * 1.2f, 0f, 0f);
                Quaternion leftRelaxedArm = Quaternion.Euler(0f, 0f, 65f);
                Quaternion rightRelaxedArm = Quaternion.Euler(0f, 0f, -65f);

                body.SpineRotation = Quaternion.Slerp(body.SpineRotation, Quaternion.identity, smooth);
                body.ChestRotation = Quaternion.Slerp(body.ChestRotation, idleChest, smooth);
                body.NeckRotation = Quaternion.Slerp(body.NeckRotation, Quaternion.identity, smooth);
                body.HeadRotation = Quaternion.Slerp(body.HeadRotation, Quaternion.identity, smooth);
                body.RootPositionOffset = Vector3.Lerp(body.RootPositionOffset, Vector3.zero, smooth);

                body.LeftShoulderRotation = Quaternion.Slerp(body.LeftShoulderRotation, Quaternion.identity, smooth);
                body.LeftUpperArmRotation = Quaternion.Slerp(body.LeftUpperArmRotation, leftRelaxedArm, smooth);
                body.LeftLowerArmRotation = Quaternion.Slerp(body.LeftLowerArmRotation, Quaternion.identity, smooth);

                body.RightShoulderRotation = Quaternion.Slerp(body.RightShoulderRotation, Quaternion.identity, smooth);
                body.RightUpperArmRotation = Quaternion.Slerp(body.RightUpperArmRotation, rightRelaxedArm, smooth);
                body.RightLowerArmRotation = Quaternion.Slerp(body.RightLowerArmRotation, Quaternion.identity, smooth);

                if (smooth > 0.5f)
                {
                    body.LeftHand.Reset();
                    body.RightHand.Reset();
                }
                body.IsValid = true;
            }
        }
    }
}
