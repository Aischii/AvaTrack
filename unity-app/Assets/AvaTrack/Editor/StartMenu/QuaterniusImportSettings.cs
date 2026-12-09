using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvaTrack.Editor.StartMenu
{
    /// <summary>
    /// Import settings for the CC0 Quaternius animation library used by the start menu, following the
    /// pack's Unity_Setup notes: Humanoid rig, Bake Axis Conversion, looping *_Loop clips. Only the clips the
    /// menu plays are kept, so the other 40+ animations never reach a player build.
    /// </summary>
    public sealed class QuaterniusImportSettings : AssetPostprocessor
    {
        public const string Folder = "Assets/AvaTrack/StartMenu/ThirdParty/Quaternius/";
        public const string FbxPath = Folder + "UAL1_Standard.fbx";
        public const string IdleClip = "Idle_Loop";
        public const string WalkClip = "Walk_Loop";

        private static readonly string[] KeptClips = { IdleClip, WalkClip };

        // Bump when the settings change so Unity reimports the FBX.
        public override uint GetVersion() => 2;

        private bool IsOurs => assetPath.Replace('\\', '/').StartsWith(Folder);

        private void OnPreprocessModel()
        {
            if (!IsOurs) return;

            var importer = (ModelImporter)assetImporter;
            importer.bakeAxisConversion = true;
            importer.importBlendShapes = false;
            importer.importCameras = false;
            importer.importLights = false;
            importer.animationType = ModelImporterAnimationType.Human;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.importAnimation = true;
            importer.materialImportMode = ModelImporterMaterialImportMode.None;
        }

        private void OnPreprocessAnimation()
        {
            if (!IsOurs) return;

            var importer = (ModelImporter)assetImporter;
            ModelImporterClipAnimation[] clips = importer.defaultClipAnimations
                .Where(c => KeptClips.Any(k => IsTake(c.takeName, k)))
                .ToArray();

            foreach (ModelImporterClipAnimation clip in clips)
            {
                clip.name = KeptClips.First(k => IsTake(clip.takeName, k));
                clip.loopTime = true;
                clip.loopPose = true;
                // In-place: the menu script moves the figure, the clips must not drift or turn it.
                clip.lockRootRotation = true;
                clip.lockRootHeightY = true;
                clip.lockRootPositionXZ = true;
                clip.keepOriginalOrientation = true;
                clip.keepOriginalPositionY = true;
                clip.keepOriginalPositionXZ = true;
            }

            if (clips.Length == 0)
            {
                Debug.LogWarning($"[QuaterniusImportSettings] No {string.Join("/", KeptClips)} takes found in {assetPath}.");
                return;
            }

            importer.clipAnimations = clips;
        }

        /// <summary>Exact take match ("Idle_Loop" or "Rig|Idle_Loop"), so Crouch_Idle_Loop etc. stay out.</summary>
        private static bool IsTake(string takeName, string clip) =>
            takeName == clip || takeName.EndsWith("|" + clip);

        public static AnimationClip LoadClip(string name) =>
            AssetDatabase.LoadAllAssetsAtPath(FbxPath).OfType<AnimationClip>()
                .FirstOrDefault(c => c.name == name && !c.name.StartsWith("__preview__"));
    }
}
