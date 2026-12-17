using AvaTrack.Core.Avatars;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.UI.Studio
{
    public enum PhotoPosePreset
    {
        Live = 0,
        Frozen = 1,
        NeutralStand = 2,
        Wave = 3,
        PeaceSign = 4,
        Thinking = 5,
        PortraitLean = 6,
        HandsOnHips = 7,
    }

    /// <summary>
    /// Built-in pose presets and Look-At-Camera gaze solver for Thumbnail / Photo Studio Mode (docs/05 §3).
    /// Direction aiming matches <see cref="AvaTrack.Avatars.HumanoidRigDriver"/>: avatar faces +Z, right is +X.
    /// </summary>
    public static class PhotoPosePresets
    {
        public static readonly string[] Labels =
        {
            "Live tracking",
            "Frozen frame",
            "Neutral Stand",
            "Wave",
            "Peace Sign",
            "Thinking",
            "Portrait Lean",
            "Hands on Hips",
        };

        public static void ApplyPreset(
            PhotoPosePreset preset,
            UnifiedUpperBodyFrame body,
            out HandGesture? leftGesture,
            out HandGesture? rightGesture)
        {
            leftGesture = null;
            rightGesture = null;
            if (body == null) return;

            body.SpineRotation = Quaternion.identity;
            body.ChestRotation = Quaternion.identity;
            body.NeckRotation = Quaternion.identity;
            body.HeadRotation = Quaternion.identity;
            body.RootPositionOffset = Vector3.zero;
            body.LeftShoulderRotation = Quaternion.identity;
            body.RightShoulderRotation = Quaternion.identity;
            body.LeftHand.Reset();
            body.RightHand.Reset();

            Vector3 lRest = new Vector3(-0.35f, -1.0f, 0.05f).normalized;
            Vector3 rRest = new Vector3(0.35f, -1.0f, 0.05f).normalized;

            switch (preset)
            {
                case PhotoPosePreset.Wave:
                    body.ChestRotation = Quaternion.Euler(0f, -6f, -3f);
                    body.HeadRotation = Quaternion.Euler(-4f, 8f, 6f);
                    SetArm(body, false, lRest, (lRest + new Vector3(0f, 0f, 0.2f)).normalized);
                    SetArm(body, true, new Vector3(0.92f, 0.35f, 0.15f), new Vector3(0.35f, 0.92f, 0.25f));
                    rightGesture = HandGesture.Open;
                    break;

                case PhotoPosePreset.PeaceSign:
                    body.ChestRotation = Quaternion.Euler(0f, 6f, 2f);
                    body.HeadRotation = Quaternion.Euler(-3f, -6f, -8f);
                    SetArm(body, false, lRest, (lRest + new Vector3(0.05f, 0f, 0.25f)).normalized);
                    SetArm(body, true, new Vector3(0.75f, -0.35f, 0.45f), new Vector3(-0.20f, 0.85f, 0.45f));
                    rightGesture = HandGesture.Victory;
                    break;

                case PhotoPosePreset.Thinking:
                    body.ChestRotation = Quaternion.Euler(3f, 8f, 2f);
                    body.HeadRotation = Quaternion.Euler(6f, -10f, 8f);
                    SetArm(body, false, new Vector3(-0.55f, -0.82f, 0.25f), new Vector3(0.75f, 0.15f, 0.60f));
                    SetArm(body, true, new Vector3(0.55f, -0.45f, 0.65f), new Vector3(-0.60f, 0.72f, 0.28f));
                    leftGesture = HandGesture.Open;
                    rightGesture = HandGesture.Point;
                    break;

                case PhotoPosePreset.PortraitLean:
                    body.SpineRotation = Quaternion.Euler(5f, 12f, 0f);
                    body.ChestRotation = Quaternion.Euler(4f, 8f, -3f);
                    body.HeadRotation = Quaternion.Euler(-6f, -14f, 5f);
                    SetArm(body, false, lRest, (lRest + new Vector3(0.10f, 0f, 0.25f)).normalized);
                    SetArm(body, true, rRest, (rRest + new Vector3(-0.10f, 0f, 0.25f)).normalized);
                    break;

                case PhotoPosePreset.HandsOnHips:
                    body.ChestRotation = Quaternion.Euler(-2f, 0f, 0f);
                    body.HeadRotation = Quaternion.Euler(-2f, 5f, -4f);
                    SetArm(body, false, new Vector3(-0.78f, -0.60f, -0.05f), new Vector3(0.70f, -0.58f, 0.35f));
                    SetArm(body, true, new Vector3(0.78f, -0.60f, -0.05f), new Vector3(-0.70f, -0.58f, 0.35f));
                    leftGesture = HandGesture.Fist;
                    rightGesture = HandGesture.Fist;
                    break;

                case PhotoPosePreset.NeutralStand:
                default:
                    SetArm(body, false, lRest, (lRest + new Vector3(0.05f, 0f, 0.15f)).normalized);
                    SetArm(body, true, rRest, (rRest + new Vector3(-0.05f, 0f, 0.15f)).normalized);
                    break;
            }

            body.IsValid = true;
        }

        public static void ApplyLookAtCamera(Transform headTransform, Transform cameraTransform, UnifiedFaceFrame face)
        {
            if (headTransform == null || cameraTransform == null || face == null) return;

            Vector3 toCam = (cameraTransform.position - headTransform.position).normalized;
            Vector3 localDir = headTransform.InverseTransformDirection(toCam);

            float yaw = Mathf.Clamp(Mathf.Atan2(localDir.x, localDir.z) * Mathf.Rad2Deg, -22f, 22f);
            float pitch = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(localDir.y, -0.99f, 0.99f)) * Mathf.Rad2Deg, -18f, 18f);

            Quaternion eyeRot = Quaternion.Euler(pitch, yaw, 0f);
            face.LeftEyeRotation = eyeRot;
            face.RightEyeRotation = eyeRot;

            float up = Mathf.Clamp01(-pitch / 18f);
            float down = Mathf.Clamp01(pitch / 18f);
            float leftLookOut = Mathf.Clamp01(-yaw / 22f);
            float leftLookIn = Mathf.Clamp01(yaw / 22f);
            float rightLookOut = Mathf.Clamp01(yaw / 22f);
            float rightLookIn = Mathf.Clamp01(-yaw / 22f);

            face.SetWeight(ArkitBlendshape.EyeLookUpLeft, up);
            face.SetWeight(ArkitBlendshape.EyeLookUpRight, up);
            face.SetWeight(ArkitBlendshape.EyeLookDownLeft, down);
            face.SetWeight(ArkitBlendshape.EyeLookDownRight, down);
            face.SetWeight(ArkitBlendshape.EyeLookOutLeft, leftLookOut);
            face.SetWeight(ArkitBlendshape.EyeLookInLeft, leftLookIn);
            face.SetWeight(ArkitBlendshape.EyeLookOutRight, rightLookOut);
            face.SetWeight(ArkitBlendshape.EyeLookInRight, rightLookIn);
            face.IsValid = true;
        }

        private static void SetArm(UnifiedUpperBodyFrame body, bool isRight, Vector3 upperDir, Vector3 lowerDir)
        {
            Vector3 rest = isRight ? Vector3.right : Vector3.left;
            Vector3 u = upperDir.normalized;
            Vector3 l = lowerDir.normalized;
            Quaternion uRot = Quaternion.FromToRotation(rest, u);
            Quaternion lRot = Quaternion.FromToRotation(u, l);
            if (isRight)
            {
                body.RightUpperArmRotation = uRot;
                body.RightLowerArmRotation = lRot;
            }
            else
            {
                body.LeftUpperArmRotation = uRot;
                body.LeftLowerArmRotation = lRot;
            }
        }
    }
}
