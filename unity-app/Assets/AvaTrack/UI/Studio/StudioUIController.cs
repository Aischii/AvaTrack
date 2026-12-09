using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AvaTrack.Core.Outputs;
using AvaTrack.Core.Tracking;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Binds <c>MainStudio.uxml</c> to a <see cref="StudioSession"/>: the 3-step checklist, Simple/Advanced
    /// disclosure, Dark/Light theme, collapsible panels, quick dock and the docs/02 §5 shortcuts.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class StudioUIController : MonoBehaviour
    {
        private const string ThemePref = "AvaTrack.Theme";
        private const string ModePref = "AvaTrack.Mode";

        public static readonly Color DarkViewport = new Color32(0x12, 0x15, 0x1C, 0xFF);
        public static readonly Color LightViewport = new Color32(0xE7, 0xEB, 0xF2, 0xFF);

        private static readonly string[] TrackingChoices = { "Webcam", "iPhone (iFacialMocap)", "Hybrid (iPhone + webcam)" };
        private static readonly string[] ResolutionChoices = { "720p", "1080p", "1440p", "4K" };
        private static readonly string[] BackgroundChoices = { "Transparent", "Solid", "Green screen", "Blue screen", "Studio gray" };

        [SerializeField] private StudioSession _session;

        private VisualElement _root;
        private float _refreshTimer;

        public StudioSession Session
        {
            get => _session;
            set => _session = value;
        }

        public VisualElement Root => _root;
        public bool IsAdvanced => _root != null && _root.ClassListContains("mode-advanced");
        public bool IsLightTheme => _root != null && _root.ClassListContains("theme-light");
        public bool IsZen => _root != null && _root.ClassListContains("is-zen");

        private void OnEnable()
        {
            Bind(GetComponent<UIDocument>().rootVisualElement);
        }

        private void OnDisable()
        {
            if (_session != null) _session.Changed -= Refresh;
        }

        /// <summary>Wires every control. Public so tests can bind a cloned tree without a running panel.</summary>
        public void Bind(VisualElement documentRoot)
        {
            _root = documentRoot.Q("studio-root") ?? documentRoot;

            Click("mode-simple-btn", () => SetAdvanced(false));
            Click("mode-advanced-btn", () => SetAdvanced(true));
            Click("theme-btn", () => SetLightTheme(!IsLightTheme));
            Click("sidebar-collapse-btn", () => TogglePanel("setup-sidebar", "sidebar-collapse-btn", "«", "»"));
            Click("inspector-collapse-btn", () => TogglePanel("inspector-drawer", "inspector-collapse-btn", "»", "«"));

            Click("avatar-open-btn", OpenAvatarDialog);
            Click("empty-open-btn", OpenAvatarDialog);

            Click("tracking-start-btn", ToggleTracking);
            Click("calibrate-btn", () => _session.Calibrate());
            Click("dock-calibrate-btn", () => _session.Calibrate());
            Click("away-btn", () => _session.AwayMode = !_session.AwayMode);
            Click("dock-away-btn", () => _session.AwayMode = !_session.AwayMode);

            Click("spout-btn", () => _session.SetSpout(!_session.IsSpoutActive));
            Click("dock-obs-btn", () => _session.SetSpout(!_session.IsSpoutActive));
            Click("png-btn", CapturePng);
            Click("dock-png-btn", CapturePng);
            Click("dock-zen-btn", () => SetZen(true));
            Click("reframe-btn", () => _session.FrameAvatar());

            Dropdown("tracking-source", TrackingChoices, 0, null);
            Dropdown("output-resolution", ResolutionChoices, (int)OutputResolution.Fhd1080,
                i => _session.OutputResolution = (OutputResolution)i);
            Dropdown("output-background", BackgroundChoices, (int)BackgroundMode.Transparent,
                i => _session.OutputBackground = (BackgroundMode)i);
            Dropdown("motion-style", Enum.GetNames(typeof(MotionStylePreset)).Take(3).ToArray(),
                (int)MotionStylePreset.Normal, i => _session.MotionStyle = (MotionStylePreset)i);
            Dropdown("responsiveness", Enum.GetNames(typeof(ResponsivenessPreset)),
                (int)ResponsivenessPreset.Snappy, i => _session.Responsiveness = (ResponsivenessPreset)i);

            var mirror = _root.Q<Toggle>("mirror-toggle");
            if (mirror != null)
            {
                mirror.SetValueWithoutNotify(_session == null || _session.MirrorTracking);
                mirror.RegisterValueChangedCallback(e => _session.MirrorTracking = e.newValue);
            }

            SetLightTheme(PlayerPrefs.GetInt(ThemePref, 0) == 1);
            SetAdvanced(PlayerPrefs.GetInt(ModePref, 0) == 1);

            if (_session != null)
            {
                _session.Changed -= Refresh;
                _session.Changed += Refresh;
            }

            Refresh();
        }

        private void Update()
        {
            HandleShortcuts();

            // Cheap periodic refresh for live values (receiving data, calibration progress).
            _refreshTimer -= Time.unscaledDeltaTime;
            if (_refreshTimer <= 0f)
            {
                _refreshTimer = 0.25f;
                Refresh();
            }
        }

        // ---- Commands ----------------------------------------------------------------------------

        public void SetAdvanced(bool advanced)
        {
            if (_root == null) return;
            _root.EnableInClassList("mode-advanced", advanced);
            _root.EnableInClassList("mode-simple", !advanced);
            _root.Q("mode-simple-btn")?.EnableInClassList("is-selected", !advanced);
            _root.Q("mode-advanced-btn")?.EnableInClassList("is-selected", advanced);
            PlayerPrefs.SetInt(ModePref, advanced ? 1 : 0);
        }

        public void SetLightTheme(bool light)
        {
            if (_root == null) return;
            _root.EnableInClassList("theme-light", light);
            _root.EnableInClassList("theme-dark", !light);
            var button = _root.Q<Button>("theme-btn");
            if (button != null) button.text = light ? "Dark" : "Light";
            if (_session != null && _session.ViewportCamera != null)
            {
                _session.ViewportCamera.clearFlags = CameraClearFlags.SolidColor;
                _session.ViewportCamera.backgroundColor = light ? LightViewport : DarkViewport;
            }
            PlayerPrefs.SetInt(ThemePref, light ? 1 : 0);
        }

        public void SetZen(bool zen)
        {
            _root?.EnableInClassList("is-zen", zen);
        }

        private void TogglePanel(string panel, string button, string openGlyph, string closedGlyph)
        {
            VisualElement p = _root.Q(panel);
            if (p == null) return;
            bool collapse = !p.ClassListContains("is-collapsed");
            p.EnableInClassList("is-collapsed", collapse);
            var b = _root.Q<Button>(button);
            if (b != null) b.text = collapse ? closedGlyph : openGlyph;
        }

        private void OpenAvatarDialog()
        {
            string path = NativeFileDialog.OpenFile("Open avatar");
            if (!string.IsNullOrEmpty(path))
            {
                _ = _session.LoadAvatarAsync(path);
            }
        }

        private void ToggleTracking()
        {
            if (_session.IsTracking)
            {
                _session.StopTracking();
                return;
            }

            int index = _root.Q<DropdownField>("tracking-source")?.index ?? 0;
            var mode = index == 1 ? TrackingSourceMode.IPhoneOnly
                : index == 2 ? TrackingSourceMode.Hybrid
                : TrackingSourceMode.WebcamOnly;
            _session.StartTracking(mode);
        }

        private void CapturePng()
        {
            _session.CapturePng(_session.OutputResolution);
        }

        private void HandleShortcuts()
        {
            if (_session == null) return;
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

            if (Input.GetKeyDown(KeyCode.F9)) SetZen(!IsZen);
            if (ctrl && Input.GetKeyDown(KeyCode.K)) _session.Calibrate();
            if (ctrl && Input.GetKeyDown(KeyCode.P)) CapturePng();
            if (ctrl && Input.GetKeyDown(KeyCode.O)) OpenAvatarDialog();

            // Space toggles Away only when no text field has focus.
            if (Input.GetKeyDown(KeyCode.Space) && !(_root?.panel?.focusController?.focusedElement is TextField))
            {
                _session.AwayMode = !_session.AwayMode;
            }
        }

        // ---- View --------------------------------------------------------------------------------

        public void Refresh()
        {
            if (_root == null || _session == null) return;

            bool hasAvatar = _session.HasAvatar;
            SetText("top-avatar", hasAvatar ? _session.AvatarName : "No avatar");
            SetText("status-line", _session.StatusMessage);
            _root.Q("status-line")?.EnableInClassList("is-error", _session.StatusIsError);

            // Step 1
            SetText("avatar-detail", _session.IsLoading ? "Loading…"
                : hasAvatar ? Path.GetFileName(_session.AvatarPath) : "No avatar loaded");
            SetText("avatar-tier", _session.FaceTierLabel);
            Show("avatar-tier", hasAvatar);
            SetText("avatar-open-btn", hasAvatar ? "Change" : "Select Avatar");
            _root.Q("step-avatar")?.EnableInClassList("is-done", hasAvatar);
            Show("empty-state", !hasAvatar);
            RefreshRecent(hasAvatar);

            // Step 2
            bool tracking = _session.IsTracking;
            string trackingText = !tracking ? "Waiting…"
                : _session.IsCalibrating ? $"Calibrating {Mathf.RoundToInt(_session.CalibrationProgress * 100f)}%"
                : _session.IsReceivingTracking ? "Tracking live"
                : "Starting — waiting for frames";
            if (tracking && _session.AwayMode) trackingText += " · Away";
            SetText("tracking-detail", trackingText);
            SetText("tracking-start-btn", tracking ? "Stop" : "Start Camera");
            _root.Q("tracking-start-btn")?.EnableInClassList("is-live", tracking);
            _root.Q("step-tracking")?.EnableInClassList("is-done", tracking && _session.IsReceivingTracking);
            _root.Q("tracking-source")?.SetEnabled(!tracking);
            SetText("iphone-endpoint", $"iFacialMocap: {_session.IPhoneEndpoint}");
            SetText("away-btn", _session.AwayMode ? "Back" : "Away");
            SetText("dock-away-btn", _session.AwayMode ? "Back" : "Away");

            // Step 3
            bool live = _session.IsSpoutActive;
            SetText("output-detail", live ? $"Spout2: Live · {ResolutionChoices[(int)_session.OutputResolution]}" : "Spout2: Off");
            SetText("spout-btn", live ? "Stop OBS Output" : "Send to OBS");
            _root.Q("spout-btn")?.EnableInClassList("is-live", live);
            _root.Q("step-output")?.EnableInClassList("is-done", live);
        }

        private void RefreshRecent(bool hasAvatar)
        {
            VisualElement list = _root.Q("recent-list");
            if (list == null || hasAvatar) return;

            IReadOnlyList<string> recent = _session.RecentAvatars;
            if (list.childCount == recent.Count) return;

            list.Clear();
            foreach (string path in recent)
            {
                string captured = path;
                var item = new Button(() => _ = _session.LoadAvatarAsync(captured)) { text = Path.GetFileName(path) };
                item.AddToClassList("secondary");
                item.AddToClassList("recent-item");
                item.tooltip = path;
                list.Add(item);
            }
        }

        // ---- Helpers -------------------------------------------------------------------------------

        private void Click(string name, Action action)
        {
            var button = _root.Q<Button>(name);
            if (button != null)
            {
                button.clicked += () =>
                {
                    if (_session != null) action();
                };
            }
        }

        private void Dropdown(string name, string[] choices, int initial, Action<int> onChange)
        {
            var dropdown = _root.Q<DropdownField>(name);
            if (dropdown == null) return;
            dropdown.choices = new List<string>(choices);
            dropdown.index = Mathf.Clamp(initial, 0, choices.Length - 1);
            if (onChange != null)
            {
                dropdown.RegisterValueChangedCallback(_ =>
                {
                    if (_session != null) onChange(dropdown.index);
                });
            }
        }

        private void SetText(string name, string text)
        {
            VisualElement element = _root.Q(name);
            if (element is TextElement te && te.text != text) te.text = text;
        }

        private void Show(string name, bool visible)
        {
            VisualElement element = _root.Q(name);
            if (element != null) element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
