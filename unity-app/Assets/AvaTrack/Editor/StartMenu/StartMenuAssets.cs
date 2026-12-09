using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvaTrack.Editor.StartMenu
{
    /// <summary>Creates the start menu's generated assets: the idle/walk animator and the mannequin material.</summary>
    public static class StartMenuAssets
    {
        public const string Folder = "Assets/AvaTrack/StartMenu/";
        public const string ControllerPath = Folder + "MenuMannequin.controller";
        public const string MaterialPath = Folder + "MenuMannequin.mat";
        public const string WalkingParam = "Walking";

        public static GameObject LoadMannequin()
        {
            AssetDatabase.ImportAsset(QuaterniusImportSettings.FbxPath, ImportAssetOptions.ForceSynchronousImport);
            return AssetDatabase.LoadAssetAtPath<GameObject>(QuaterniusImportSettings.FbxPath);
        }

        public static AnimatorController EnsureController()
        {
            AnimationClip idle = QuaterniusImportSettings.LoadClip(QuaterniusImportSettings.IdleClip);
            AnimationClip walk = QuaterniusImportSettings.LoadClip(QuaterniusImportSettings.WalkClip);

            AssetDatabase.DeleteAsset(ControllerPath);
            AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
            controller.AddParameter(WalkingParam, AnimatorControllerParameterType.Bool);

            AnimatorStateMachine sm = controller.layers[0].stateMachine;
            AnimatorState idleState = sm.AddState("Idle");
            idleState.motion = idle;
            AnimatorState walkState = sm.AddState("Walk");
            walkState.motion = walk;
            sm.defaultState = idleState;

            AnimatorStateTransition toWalk = idleState.AddTransition(walkState);
            toWalk.hasExitTime = false;
            toWalk.duration = 0.25f;
            toWalk.AddCondition(AnimatorConditionMode.If, 0f, WalkingParam);

            AnimatorStateTransition toIdle = walkState.AddTransition(idleState);
            toIdle.hasExitTime = false;
            toIdle.duration = 0.35f;
            toIdle.AddCondition(AnimatorConditionMode.IfNot, 0f, WalkingParam);

            EditorUtility.SetDirty(controller);
            return controller;
        }

        public static Material EnsureMaterial()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Standard")) { name = "MenuMannequin" };
                AssetDatabase.CreateAsset(material, MaterialPath);
            }
            material.color = new Color(0.72f, 0.74f, 0.78f);
            material.SetFloat("_Glossiness", 0.35f);
            material.SetFloat("_Metallic", 0f);
            EditorUtility.SetDirty(material);
            return material;
        }
    }
}
