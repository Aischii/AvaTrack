using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Command-line hooks for the player, used for scripted checks and for opening an avatar from a shortcut:
    /// <c>-avatrack-avatar &lt;path&gt;</c>, <c>-avatrack-theme light|dark</c>, <c>-avatrack-mode simple|advanced</c>,
    /// <c>-avatrack-card avatar|tracking|output|motion|settings</c>, <c>-avatrack-library &lt;folder&gt;</c> (start menu
    /// avatar folder), <c>-avatrack-menu-walk</c> (start the mannequin's walk now),
    /// <c>-avatrack-wheel</c> / <c>-avatrack-photo</c> (open Radial Wheel or Photo Studio),
    /// <c>-avatrack-screenshot &lt;png&gt;</c> (captures the window, UI included, then quits).
    /// </summary>
    public sealed class StudioLaunchArgs : MonoBehaviour
    {
        [SerializeField] private StudioSession _session;
        [SerializeField] private StudioUIController _ui;

        public void Configure(StudioSession session, StudioUIController ui)
        {
            _session = session;
            _ui = ui;
        }

        private IEnumerator Start()
        {
            string[] args = Environment.GetCommandLineArgs();
            string avatar = Value(args, "-avatrack-avatar");
            string theme = Value(args, "-avatrack-theme");
            string screenshot = Value(args, "-avatrack-screenshot");
            bool advanced = Array.IndexOf(args, "-avatrack-advanced") >= 0;
            string mode = Value(args, "-avatrack-mode");
            string card = Value(args, "-avatrack-card");
            string library = Value(args, "-avatrack-library");
            bool walk = Array.IndexOf(args, "-avatrack-menu-walk") >= 0;
            bool wizard = Array.IndexOf(args, "-avatrack-wizard") >= 0;
            bool wheel = Array.IndexOf(args, "-avatrack-wheel") >= 0;
            bool photo = Array.IndexOf(args, "-avatrack-photo") >= 0;

            yield return null; // let the UI bind

            if (_ui != null)
            {
                if (theme != null) _ui.SetLightTheme(string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase));
                if (advanced) _ui.SetAdvanced(true);
                if (mode != null) _ui.SetAdvanced(string.Equals(mode, "advanced", StringComparison.OrdinalIgnoreCase));
            }

            var menu = GetComponent<AvaTrack.UI.StartMenu.StartMenuController>();
            if (menu != null && !string.IsNullOrEmpty(library))
            {
                menu.SetLibraryFolder(library);
                while (!menu.LastScan.IsCompleted) yield return null;
            }
            if (menu != null && walk && menu.Stage != null)
            {
                menu.Stage.StartWalk();
                float walkUntil = Time.realtimeSinceStartup + 1.2f;
                while (Time.realtimeSinceStartup < walkUntil) yield return null;
            }

            if (!string.IsNullOrEmpty(avatar) && _session != null)
            {
                var load = _session.LoadAvatarAsync(avatar);
                while (!load.IsCompleted) yield return null;
            }

            if (!string.IsNullOrEmpty(card) && _ui != null)
            {
                yield return null; // card positioning needs a laid-out bar
                _ui.OpenCard(card);
            }

            if (wizard && _ui != null && _ui.Wizard != null) _ui.Wizard.Open();
            if (wheel && _ui != null && _ui.Wheel != null)
            {
                _ui.Wheel.Open();
                _ui.Refresh();
            }
            if (photo && _ui != null && _ui.PhotoStudio != null)
            {
                _ui.PhotoStudio.Open();
                _session?.SetPhotoPose(PhotoPosePreset.PeaceSign);
                _ui.Refresh();
            }

            if (string.IsNullOrEmpty(screenshot)) yield break;

            // Let layout, spring bones and the status line settle before capturing.
            float until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            _ui?.Refresh();
            yield return new WaitForEndOfFrame();

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(screenshot)));
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(screenshot, shot.EncodeToPNG());
            Destroy(shot);
            Debug.Log($"[StudioLaunchArgs] Screenshot written to {screenshot}");
            Application.Quit();
        }

        private static string Value(string[] args, string key)
        {
            int i = Array.IndexOf(args, key);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
