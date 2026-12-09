using System;
using UnityEngine;

// Test-only stand-in with the same full name and member names as the VRChat Avatars SDK 3.x type.
// Compiled only when the real SDK is absent (define constraint !VRC_SDK_VRCSDK3).
namespace VRC.SDK3.Avatars.Components
{
    public class VRCAvatarDescriptor : MonoBehaviour
    {
        public enum LipSyncStyle { Default, JawFlapBone, JawFlapBlendShape, VisemeBlendShape, VisemeParameterOnly }
        public enum AnimLayerType { Base = 0, Deprecated0 = 1, Additive = 2, Gesture = 3, Action = 4, FX = 5, Sitting = 6, TPose = 7, IKPose = 8 }

        [Serializable]
        public struct CustomAnimLayer
        {
            public bool isEnabled;
            public AnimLayerType type;
            public RuntimeAnimatorController animatorController;
            public bool isDefault;
        }

        [Serializable]
        public struct CustomEyeLookSettings
        {
            public Transform leftEye;
            public Transform rightEye;
        }

        public Vector3 ViewPosition = new Vector3(0f, 1.6f, 0.2f);
        public LipSyncStyle lipSync;
        public SkinnedMeshRenderer VisemeSkinnedMesh;
        public string[] VisemeBlendShapes;
        public bool enableEyeLook;
        public CustomEyeLookSettings customEyeLookSettings;
        public bool customizeAnimationLayers;
        public CustomAnimLayer[] baseAnimationLayers;
        public VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu expressionsMenu;
        public VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionParameters expressionParameters;
    }
}
