using System;
using System.IO;
using AvaTrack.Exporter.Editor.Export;
using AvaTrack.Exporter.Editor.Sdk;
using UnityEditor;
using UnityEngine;

namespace AvaTrack.Exporter.Editor
{
    /// <summary>The 1-click "Export for AvaTrack" window (docs/04 §1).</summary>
    public sealed class AvaTrackExporterWindow : EditorWindow
    {
        private GameObject _avatar;
        private string _displayName = string.Empty;
        private string _author = string.Empty;
        private string _lastReport = string.Empty;
        private Vector2 _scroll;

        [MenuItem("AvaTrack/Export Avatar for AvaTrack...", priority = 0)]
        public static void Open()
        {
            var window = GetWindow<AvaTrackExporterWindow>("AvaTrack Export");
            window.minSize = new Vector2(380, 300);
            window.PickFromSelection();
        }

        [MenuItem("AvaTrack/Export Selected Avatar (.avatrack)", priority = 1)]
        public static void ExportSelected()
        {
            GameObject selected = Selection.activeGameObject;
            if (selected == null)
            {
                EditorUtility.DisplayDialog("AvaTrack", "Select your avatar in the scene first.", "OK");
                return;
            }

            RunExport(FindAvatarRoot(selected), selected.name, string.Empty, out _);
        }

        [MenuItem("AvaTrack/Export Selected Avatar (.avatrack)", true)]
        private static bool ExportSelectedValidate() => Selection.activeGameObject != null;

        private void OnSelectionChange()
        {
            if (_avatar == null)
            {
                PickFromSelection();
                Repaint();
            }
        }

        private void PickFromSelection()
        {
            GameObject selected = Selection.activeGameObject;
            if (selected != null && !EditorUtility.IsPersistent(selected))
            {
                _avatar = FindAvatarRoot(selected);
                _displayName = _avatar.name;
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Export for AvaTrack", EditorStyles.boldLabel);

            if (!VrcSdkBridge.IsSdkPresent)
            {
                EditorGUILayout.HelpBox(
                    "VRChat Avatars SDK not found. The avatar will export without FX, menus and visemes.",
                    MessageType.Warning);
            }

            EditorGUI.BeginChangeCheck();
            _avatar = (GameObject)EditorGUILayout.ObjectField("Avatar", _avatar, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck() && _avatar != null)
            {
                _displayName = _avatar.name;
            }

            _displayName = EditorGUILayout.TextField("Display name", _displayName);
            _author = EditorGUILayout.TextField("Author", _author);

            bool valid = _avatar != null && !EditorUtility.IsPersistent(_avatar);
            if (_avatar != null && !valid)
            {
                EditorGUILayout.HelpBox("Drag the avatar from the scene, not from the Project window.", MessageType.Error);
            }
            else if (_avatar != null && VrcSdkBridge.FindDescriptor(_avatar) == null && VrcSdkBridge.IsSdkPresent)
            {
                EditorGUILayout.HelpBox("This object has no VRC Avatar Descriptor.", MessageType.Warning);
            }

            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(!valid))
            {
                if (GUILayout.Button("Export .avatrack", GUILayout.Height(32)))
                {
                    RunExport(_avatar, _displayName, _author, out _lastReport);
                }
            }

            if (!string.IsNullOrEmpty(_lastReport))
            {
                EditorGUILayout.Space();
                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                EditorGUILayout.HelpBox(_lastReport, MessageType.Info);
                EditorGUILayout.EndScrollView();
            }
        }

        private static GameObject FindAvatarRoot(GameObject selected)
        {
            for (Transform t = selected.transform; t != null; t = t.parent)
            {
                if (VrcSdkBridge.FindDescriptor(t.gameObject) != null)
                {
                    return t.gameObject;
                }
            }
            return selected;
        }

        private static void RunExport(GameObject avatar, string displayName, string author, out string report)
        {
            report = string.Empty;
            string defaultName = AvaTrackAvatarExporter.SanitizeFileName(string.IsNullOrWhiteSpace(displayName) ? avatar.name : displayName);
            string path = EditorUtility.SaveFilePanel("Export .avatrack", string.Empty, defaultName, "avatrack");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                EditorUtility.DisplayProgressBar("AvaTrack", "Exporting avatar...", 0.5f);
                ExportResult result = AvaTrackAvatarExporter.Export(avatar, new ExportOptions
                {
                    OutputPath = path,
                    DisplayName = displayName,
                    Author = author,
                });

                report =
                    $"Exported {Path.GetFileName(result.ArchivePath)} ({result.BundleBytes / 1024} KB bundle)\n" +
                    $"Face tier: {result.Manifest.DetectedTier}  ·  Spring chains: {result.Manifest.Chains.Count}  ·  " +
                    $"Colliders: {result.Manifest.Colliders.Count}  ·  Menu items: {result.Manifest.MenuItems.Count}\n" +
                    $"Removed {result.StrippedComponents.Count} script type(s)." +
                    (result.Warnings.Count > 0 ? "\n\nNotes:\n• " + string.Join("\n• ", result.Warnings) : string.Empty);
                Debug.Log("[AvaTrack Exporter] " + report);
                EditorUtility.RevealInFinder(result.ArchivePath);
            }
            catch (Exception ex)
            {
                report = "Export failed: " + ex.Message;
                Debug.LogException(ex);
                EditorUtility.DisplayDialog("AvaTrack export failed", ex.Message, "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }
    }
}
