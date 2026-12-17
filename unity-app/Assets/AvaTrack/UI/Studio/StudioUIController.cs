using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AvaTrack.Core.Outputs;
using AvaTrack.Core.Profiles;
using AvaTrack.Core.Tracking;
using AvaTrack.Tracking.MediaPipe;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Binds <c>MainStudio.uxml</c> to a <see cref="StudioSession"/>. Layout (docs/02 §2): the avatar fills the
    /// window; a bottom bar holds setup icons (open one card at a time) and live actions; a checklist sits
    /// top-left and collapses to a pill once live; status appears as toasts top-right; chrome fades when idle.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class StudioUIController : MonoBehaviour
    {
        private const string ThemePref = "AvaTrack.Theme";
        private const string ModePref = "AvaTrack.Mode";
        private const string AutoHidePref = "AvaTrack.AutoHide";

        public const float IdleSeconds = 4f;
        public const float ToastSeconds = 3.5f;
        public const int MaxToasts = 3;

        public static readonly Color DarkViewport = new Color32(0x12, 0x15, 0x1C, 0xFF);
        public static readonly Color LightViewport = new Color32(0xE7, 0xEB, 0xF2, 0xFF);

        /// <summary>Side-panel tabs.</summary>
        public static readonly string[] TabIds = { "setup", "body", "face", "output", "status" };
        private const string TabPref = "AvaTrack.PanelTab";
        private const string PanelPref = "AvaTrack.PanelCollapsed";

        /// <summary>Source dropdown order: Auto first (the Tracking Kit), then forced sources.</summary>
        private static readonly string[] TrackingChoices = { "Auto (best available)", "Webcam only", "iPhone only (iFacialMocap)" };

        public static TrackingSourceMode ModeFromSourceIndex(int index) =>
            index == 1 ? TrackingSourceMode.WebcamOnly : index == 2 ? TrackingSourceMode.IPhoneOnly : TrackingSourceMode.Hybrid;
        private static readonly string[] ResolutionChoices = { "720p", "1080p", "1440p", "4K" };
        private static readonly string[] BackgroundChoices = { "Transparent", "Solid", "Green screen", "Blue screen", "Studio gray" };

        private static readonly (string keys, string action)[] Shortcuts =
        {
            ("Space", "Away mode"),
            ("Tab", "Expressions & gestures"),
            ("Ctrl + K", "Calibrate"),
            ("Ctrl + P", "Save PNG"),
            ("Ctrl + O", "Open avatar"),
            ("Alt + O", "Overlay click-through"),
            ("F9", "Hide / show UI"),
            ("Esc", "Close overlay / Zen"),
            ("Double-click", "Reset view"),
        };

        [SerializeField] private StudioSession _session;

        private VisualElement _root;
        private float _refreshTimer;
        private float _lastActivity;
        private Vector3 _lastMouse;
        private int _dragButton = -1;

        public StudioSession Session
        {
            get => _session;
            set => _session = value;
        }

        public VisualElement Root => _root;
        public bool IsAdvanced => _root != null && _root.ClassListContains("mode-advanced");
        public bool IsLightTheme => _root != null && _root.ClassListContains("theme-light");
        /// <summary>Floating camera preview (Tracking card → Preview).</summary>
        public CameraPreviewWindow Preview { get; private set; }

        /// <summary>Calibration wizard (first camera start, or Tracking card → Calibration wizard).</summary>
        public CalibrationWizard Wizard { get; private set; }

        /// <summary>VRChat-style Expression Radial Wheel &amp; Hand Gesture Strip (Tab).</summary>
        public ExpressionWheelOverlay Wheel { get; private set; }

        /// <summary>Thumbnail / Photo Studio Mode overlay (Photo icon).</summary>
        public PhotoStudioOverlay PhotoStudio { get; private set; }

        public StudioPerformanceMonitor Performance { get; } = new StudioPerformanceMonitor();

        public bool IsZen => _root != null && _root.ClassListContains("is-zen");
        public bool IsIdle => _root != null && _root.ClassListContains("is-idle");
        public bool AutoHide { get; private set; } = true;

        /// <summary>Set by the start menu while it covers the studio: viewport input and shortcuts pause.</summary>
        public bool IsMenuOpen { get; set; }
        /// <summary>The selected side-panel tab.</summary>
        public string SelectedTab { get; private set; } = "setup";
        public bool IsPanelCollapsed => _root != null && _root.ClassListContains("panel-collapsed");
        public int ToastCount => _root?.Q("toast-stack")?.childCount ?? 0;

        private void OnEnable()
        {
            Bind(GetComponent<UIDocument>().rootVisualElement);
        }

        private void OnDisable()
        {
            Unsubscribe();
            Preview?.Close();
            Performance.Dispose();
        }

        /// <summary>Wires every control. Public so tests can bind a cloned tree without a running panel.</summary>
        public void Bind(VisualElement documentRoot)
        {
            Unsubscribe();
            _root = documentRoot.Q("studio-root") ?? documentRoot;

            // Cards and the setup half of the bar.
            foreach (string id in TabIds)
            {
                string captured = id;
                Click("tab-" + id, () => SelectTab(captured));
            }
            Click("panel-collapse-btn", () => SetPanelCollapsed(true));
            Click("panel-expand-btn", () => SetPanelCollapsed(false));
            Click("panel-away-btn", () => _session.AwayMode = !_session.AwayMode);
            Click("step-calibration-btn", () => Wizard?.Open());
            _root.Q<Toggle>("show-preview-toggle")?.RegisterValueChangedCallback(e =>
            {
                if (Preview == null) return;
                if (e.newValue) Preview.Open(); else Preview.Close();
            });

            // Live half of the bar.
            Click("live-calibrate", () => _session.Calibrate());
            Click("live-away", () => _session.AwayMode = !_session.AwayMode);
            Click("live-expressions", ToggleWheel);
            Click("live-photo", TogglePhotoStudio);
            Click("live-record", () => _session.ToggleMotionRecording());
            Click("motion-btn", () => _session.ToggleMotionRecording());
            Click("motion-folder-btn", () => _session.OpenMotionFolder());
            Click("live-golive", () => _session.SetSpout(!_session.IsSpoutActive));
            Click("live-hide", () => SetZen(true));

            // Desktop Overlay controls.
            Click("overlay-btn", () => _session.SetDesktopOverlay(!_session.IsDesktopOverlayActive));
            _root.Q<Toggle>("overlay-clickthrough-toggle")?.RegisterValueChangedCallback(e =>
                _session?.SetOverlayClickThrough(e.newValue));
            Click("overlay-pill-clickthrough", () => _session.ToggleOverlayClickThrough());
            Click("overlay-pill-exit", () => _session.SetDesktopOverlay(false));

            // Checklist.
            Click("step-avatar-btn", OpenAvatarDialog);
            Click("step-tracking-btn", ToggleTracking);
            Click("step-output-btn", () => _session.SetSpout(!_session.IsSpoutActive));

            // Avatar card / empty state.
            Click("avatar-open-btn", OpenAvatarDialog);
            Click("empty-open-btn", OpenAvatarDialog);
            Click("reset-view-btn", () => _session.ResetView());

            // Tracking card.
            Click("tracking-start-btn", ToggleTracking);
            Click("calibrate-btn", () => _session.Calibrate());
            Click("record-still-btn", () => ToggleRecording("still"));
            Click("record-moving-btn", () => ToggleRecording("moving"));
            _root.Q<Toggle>("debug-log-toggle")?.RegisterValueChangedCallback(e =>
            {
                if (_session != null) _session.SetDebugLog(e.newValue);
            });
            Dropdown("tracking-source", TrackingChoices, 0, null);
            _root.Q<DropdownField>("tracking-source")?.RegisterValueChangedCallback(_ => Refresh());
            Dropdown("camera-resolution", StudioSession.CameraResolutionLabels,
                _session != null ? _session.CameraResolutionIndex : 1, i => _session.CameraResolutionIndex = i);
            var cameraDevice = _root.Q<DropdownField>("camera-device");
            cameraDevice?.RegisterValueChangedCallback(e =>
            {
                if (_session != null && cameraDevice.index >= 0 && _session.CameraDevices.Length > 0) _session.CameraDevice = e.newValue;
            });
            if (Preview != null)
            {
                Preview.Close();
                Preview.Root.RemoveFromHierarchy();
            }
            Preview = new CameraPreviewWindow(_root, _session);
            VisualElement dock = _root.Q("panel-preview");
            if (dock != null) Preview.Dock(dock);
            if (Wizard != null)
            {
                Wizard.Close();
                Wizard.Root.RemoveFromHierarchy();
            }
            Wizard = new CalibrationWizard(_root, _session, i =>
            {
                var source = _root.Q<DropdownField>("tracking-source");
                if (source != null) source.index = i;
            });
            if (Wheel != null)
            {
                Wheel.Close();
                Wheel.Root.RemoveFromHierarchy();
            }
            Wheel = new ExpressionWheelOverlay(_root, _session);

            if (PhotoStudio != null)
            {
                PhotoStudio.Close();
                PhotoStudio.Root.RemoveFromHierarchy();
            }
            PhotoStudio = new PhotoStudioOverlay(_root, _session);

            Click("wizard-btn", () => Wizard?.Open());
            StyleControls(); // again for the preview, wizard, wheel and photo studio controls built in code
            Preview.DevicePicked += name =>
            {
                if (_session != null && _session.CameraDevices.Length > 0) _session.CameraDevice = name;
            };
            Dropdown("motion-style", Enum.GetNames(typeof(MotionStylePreset)).Take(3).ToArray(),
                (int)MotionStylePreset.Normal, i => _session.MotionStyle = (MotionStylePreset)i);
            Dropdown("responsiveness", Enum.GetNames(typeof(ResponsivenessPreset)),
                (int)ResponsivenessPreset.Snappy, i => _session.Responsiveness = (ResponsivenessPreset)i);
            BindLook();
            BindFaceExtras();
            StyleControls();
            var faceMode = _root.Q<DropdownField>("face-mode");
            if (faceMode != null)
            {
                faceMode.choices = new List<string>(StudioSession.FaceModeLabels);
                faceMode.index = 0;
                faceMode.RegisterValueChangedCallback(_ => _session?.SetFaceMode(faceMode.index));
            }
            foreach (string group in LimitGroups)
            {
                string g = group;
                _root.Q<Slider>("limit-" + g)?.RegisterValueChangedCallback(e => SetLimit(g, e.newValue / 100f));
            }
            var trackerMode = _root.Q<DropdownField>("tracker-mode");
            if (trackerMode != null)
            {
                trackerMode.choices = new List<string> { "Fluid", "Smooth", "Eco", "Light (OpenSeeFace)" };
                trackerMode.index = _session != null ? (int)_session.TrackerMode : 1;
                trackerMode.RegisterValueChangedCallback(_ => { if (_session != null) _session.TrackerMode = (TrackerMode)trackerMode.index; });
            }
            var headRange = _root.Q<Slider>("head-range");
            if (headRange != null)
            {
                headRange.SetValueWithoutNotify(_session != null ? _session.HeadRange * 100f : 120f);
                headRange.RegisterValueChangedCallback(e => { if (_session != null) _session.HeadRange = e.newValue / 100f; });
            }
            var faceStrength = _root.Q<Slider>("face-strength");
            if (faceStrength != null)
            {
                faceStrength.SetValueWithoutNotify(_session != null ? _session.FaceStrength * 100f : 100f);
                faceStrength.RegisterValueChangedCallback(e =>
                {
                    if (_session != null) _session.FaceStrength = e.newValue / 100f;
                });
            }
            var mirror = _root.Q<Toggle>("mirror-toggle");
            if (mirror != null)
            {
                mirror.SetValueWithoutNotify(_session == null || _session.MirrorTracking);
                mirror.RegisterValueChangedCallback(e => _session.MirrorTracking = e.newValue);
            }

            // Output card.
            Click("spout-btn", () => _session.SetSpout(!_session.IsSpoutActive));
            Click("png-btn", CapturePng);
            Dropdown("motion-rate", StudioSession.MotionRates.Select(r => $"{r} frames per second").ToArray(),
                _session != null ? Array.IndexOf(StudioSession.MotionRates, _session.MotionRate) : 0,
                i => _session.MotionRate = StudioSession.MotionRates[i]);
            Dropdown("output-resolution", ResolutionChoices, (int)OutputResolution.Fhd1080,
                i => _session.OutputResolution = (OutputResolution)i);
            Dropdown("output-background", BackgroundChoices, (int)BackgroundMode.Transparent,
                i => _session.OutputBackground = (BackgroundMode)i);

            // Settings card.
            Click("mode-simple-btn", () => SetAdvanced(false));
            Click("mode-advanced-btn", () => SetAdvanced(true));
            Click("theme-dark-btn", () => SetLightTheme(false));
            Click("theme-light-btn", () => SetLightTheme(true));
            var autoHide = _root.Q<Toggle>("autohide-toggle");
            autoHide?.RegisterValueChangedCallback(e => SetAutoHide(e.newValue));
            BuildShortcutList();

            BindViewport(_root.Q("viewport-input"));

            SetLightTheme(PlayerPrefs.GetInt(ThemePref, 0) == 1);
            SetAdvanced(PlayerPrefs.GetInt(ModePref, 0) == 1);
            SetAutoHide(PlayerPrefs.GetInt(AutoHidePref, 1) == 1);
            SelectTab(TabIds[Mathf.Clamp(PlayerPrefs.GetInt(TabPref, 0), 0, TabIds.Length - 1)]);
            SetPanelCollapsed(PlayerPrefs.GetInt(PanelPref, 0) == 1);

            if (_session != null)
            {
                _session.Changed += Refresh;
                _session.StatusRaised += ShowToast;
            }

            _lastActivity = Time.realtimeSinceStartup;
            Refresh();
        }

        private void Unsubscribe()
        {
            if (_session == null) return;
            _session.Changed -= Refresh;
            _session.StatusRaised -= ShowToast;
        }

        private void Update()
        {
            if (!IsMenuOpen && (Wizard == null || !Wizard.IsOpen)) HandleShortcuts();
            if (Preview != null)
            {
                Preview.SetSuppressed(IsMenuOpen || IsZen);
                Preview.Tick(Time.unscaledDeltaTime);
            }
            Wizard?.Tick(Time.unscaledDeltaTime);
            CaptureView?.Tick();
            Performance.Sample(Time.unscaledDeltaTime);
            UpdateIdle(Time.realtimeSinceStartup, Input.mousePosition != _lastMouse || Input.anyKey);
            _lastMouse = Input.mousePosition;

            _refreshTimer -= Time.unscaledDeltaTime;
            if (_refreshTimer <= 0f)
            {
                _refreshTimer = 0.25f;
                Refresh();
            }
        }

        // ---- Side panel ------------------------------------------------------------------------

        public void SelectTab(string id)
        {
            if (Array.IndexOf(TabIds, id) < 0) id = "setup";
            SelectedTab = id;
            foreach (string t in TabIds)
            {
                _root?.Q("tab-" + t)?.EnableInClassList("is-selected", t == id);
                Show("page-" + t, t == id);
            }
            PlayerPrefs.SetInt(TabPref, Array.IndexOf(TabIds, id));
            MarkActivity();
        }

        /// <summary>Old card names (launch args, shortcuts) open the matching tab and show the panel.</summary>
        public void OpenCard(string id)
        {
            string tab = id == "tracking" || id == "avatar" || id == "settings" ? "setup" : id == "motion" ? "output" : id;
            SetPanelCollapsed(false);
            SelectTab(tab);
            Refresh();
            if (id == "motion")
            {
                VisualElement card = _root.Q("motion-hotkey-list")?.parent;
                card?.schedule.Execute(() => card.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(card)).StartingIn(200);
            }
        }

        public void SetPanelCollapsed(bool collapsed)
        {
            if (_root == null) return;
            _root.EnableInClassList("panel-collapsed", collapsed);
            PlayerPrefs.SetInt(PanelPref, collapsed ? 1 : 0);
            MarkActivity();
        }

        private readonly List<KeyValuePair<Slider, Label>> _sliderValues = new List<KeyValuePair<Slider, Label>>();

        /// <summary>
        /// DESIGN.md controls: sliders get a "Label ··· 85%" row above a full-width track (no square number box);
        /// toggles become switches (a knob inside the checkmark, moved by the :checked state in USS).
        /// </summary>
        private void StyleControls()
        {
            _sliderValues.Clear();
            foreach (Slider s in _root.Query<Slider>().ToList())
            {
                if (s.ClassListContains("styled-slider") || s.GetFirstAncestorOfType<Scroller>() != null) continue;
                s.AddToClassList("styled-slider");
                var head = new VisualElement();
                head.AddToClassList("slider-head");
                var name = new Label(s.label ?? string.Empty);
                name.AddToClassList("slider-name");
                var value = new Label();
                value.AddToClassList("slider-value");
                head.Add(name);
                head.Add(value);
                s.label = string.Empty;
                s.showInputField = false;
                s.parent.Insert(s.parent.IndexOf(s), head);
                string unit = s.ClassListContains("slider-deg") ? "°" : "%";
                s.RegisterValueChangedCallback(e => value.text = $"{Mathf.RoundToInt(e.newValue)}{unit}");
                value.text = $"{Mathf.RoundToInt(s.value)}{unit}";
                _sliderValues.Add(new KeyValuePair<Slider, Label>(s, value));
            }
            foreach (Toggle t in _root.Query<Toggle>().ToList())
            {
                VisualElement check = t.Q(className: "unity-toggle__checkmark");
                if (check == null || check.Q(className: "switch-knob") != null) continue;
                t.AddToClassList("switch");
                var knob = new VisualElement { pickingMode = PickingMode.Ignore };
                knob.AddToClassList("switch-knob");
                check.Add(knob);
            }
        }

        private void RefreshSliderValues()
        {
            foreach (KeyValuePair<Slider, Label> p in _sliderValues)
            {
                string unit = p.Key.ClassListContains("slider-deg") ? "°" : "%";
                p.Value.text = $"{Mathf.RoundToInt(p.Key.value)}{unit}";
            }
        }

        public ExpressionCaptureView CaptureView { get; private set; }
        private string _hotkeysFor;
        private int _hotkeysVersion = -1, _hotkeysBuilt;

        private void BindFaceExtras()
        {
            if (_session == null) return;
            if (CaptureView != null) CaptureView.Root.RemoveFromHierarchy();
            CaptureView = new ExpressionCaptureView(_root, _session);
            Click("capture-btn", () => CaptureView.Open());
            Click("capture-reset-btn", () => _session.ResetExpressionRange());

            var mic = _root.Q<Toggle>("mic-toggle");
            mic?.SetValueWithoutNotify(_session.MicLipSync);
            mic?.RegisterValueChangedCallback(e => _session.MicLipSync = e.newValue);
            var device = _root.Q<DropdownField>("mic-device");
            if (device != null)
            {
                string[] names = _session.MicDevices;
                device.choices = names.Length > 0 ? new List<string>(names) : new List<string> { "No microphone found" };
                device.index = names.Length > 0 ? _session.MicDeviceIndex : 0;
                device.SetEnabled(names.Length > 0);
                device.RegisterValueChangedCallback(_ => _session.MicDeviceIndex = device.index);
            }
            var gain = _root.Q<Slider>("mic-gain");
            gain?.SetValueWithoutNotify(_session.MicGain * 100f);
            gain?.RegisterValueChangedCallback(e => _session.MicGain = e.newValue / 100f);
            var gate = _root.Q<Slider>("mic-gate");
            gate?.SetValueWithoutNotify(_session.MicGate * 100f);
            gate?.RegisterValueChangedCallback(e => _session.MicGate = e.newValue / 100f);
            _session.Hotkeys.Changed += () => _hotkeysBuilt++;

            Click("recenter-btn", () => _session.Recenter());
            Click("vcam-btn", () => _session.SetVirtualCamera(!_session.VirtualCameraOn));
            Click("vcam-install-btn", () => _session.InstallVirtualCamera(!_session.VirtualCameraInstalled || _session.VirtualCameraNeedsUpdate));
            var rezero = _root.Q<Toggle>("auto-rezero");
            rezero?.SetValueWithoutNotify(_session.AutoRezero);
            rezero?.RegisterValueChangedCallback(e => _session.AutoRezero = e.newValue);
            var vmc = _root.Q<Toggle>("vmc-toggle");
            vmc?.SetValueWithoutNotify(_session.VmcEnabled);
            vmc?.RegisterValueChangedCallback(e => _session.VmcEnabled = e.newValue);
            var port = _root.Q<IntegerField>("vmc-port");
            if (port != null)
            {
                port.SetValueWithoutNotify(_session.VmcPort);
                port.isDelayed = true;
                port.RegisterValueChangedCallback(e => { _session.VmcPort = e.newValue; port.SetValueWithoutNotify(_session.VmcPort); });
            }
        }

        private void RefreshFaceExtras()
        {
            SetText("capture-status", _session.HasExpressionRange ? "Captured: your expression range is in use." : "Not captured yet: using the default range.");
            _root.Q("capture-btn")?.SetEnabled(_session.IsTracking);
            _root.Q("capture-reset-btn")?.SetEnabled(_session.HasExpressionRange);
            VisualElement fill = _root.Q("mic-meter-fill");
            if (fill != null) fill.style.width = Length.Percent(Mathf.Clamp01(_session.MicLevel) * 100f);

            SetText("vmc-status", _session.VmcStatus);
            SetText("vcam-status", _session.VirtualCameraStatus);
            var vcamBtn = _root.Q<Button>("vcam-btn");
            if (vcamBtn != null)
            {
                vcamBtn.text = _session.VirtualCameraOn ? "Turn off" : "Turn on";
                vcamBtn.SetEnabled(_session.VirtualCameraInstalled && !_session.VirtualCameraNeedsUpdate && !_session.VirtualCameraBusy);
            }
            var vcamInstall = _root.Q<Button>("vcam-install-btn");
            if (vcamInstall != null)
            {
                vcamInstall.text = !_session.VirtualCameraInstalled ? "Install AvaTrack Camera" : _session.VirtualCameraNeedsUpdate ? "Update AvaTrack Camera" : "Uninstall";
                vcamInstall.SetEnabled(_session.VirtualCameraSupported && !_session.VirtualCameraBusy);
            }
            var warnings = _session.CameraWarnings;
            var warnLabel = _root.Q<Label>("camera-warnings");
            if (warnLabel != null)
            {
                warnLabel.text = string.Join("\n", warnings.ConvertAll(w => "⚠ " + w));
                warnLabel.style.display = warnings.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            }
            RefreshGlobalHotkeys();
            VisualElement list = _root.Q("hotkey-list");
            if (list == null) return;
            string key = _session.HasAvatar ? _session.AvatarPath : null;
            if (key == _hotkeysFor && _hotkeysBuilt == _hotkeysVersion) return;
            _hotkeysFor = key;
            _hotkeysVersion = _hotkeysBuilt;
            list.Clear();
            if (key == null || _session.Host.Current.Expressions.Count == 0)
            {
                list.Add(new Label(key == null ? "Load an avatar first." : "This avatar has no expressions.") { name = "hotkey-empty" });
                return;
            }
            ExpressionHotkeys hk = _session.Hotkeys;
            foreach (var item in _session.Host.Current.Expressions)
            {
                string id = item.Id;
                var row = new VisualElement();
                row.AddToClassList("hotkey-row");
                row.Add(new Label(string.IsNullOrEmpty(item.DisplayName) ? id : item.DisplayName));
                string bound = ExpressionHotkeys.BindingFor(_session.Host.Profile, id);
                var btn = new Button(() =>
                {
                    if (hk.Listening == id) hk.StopListening(); else hk.Listen(id);
                }) { text = hk.Listening == id ? "Press a key…" : bound ?? "Set key" };
                btn.AddToClassList("secondary");
                btn.AddToClassList("hotkey-key");
                btn.EnableInClassList("is-listening", hk.Listening == id);
                btn.EnableInClassList("is-on", hk.IsActive(id));
                row.Add(btn);
                if (bound != null)
                {
                    var clear = new Button(() =>
                    {
                        ExpressionHotkeys.SetBinding(_session.Host.Profile, id, null);
                        _session.Host.SaveProfile();
                        _hotkeysBuilt++;
                    }) { text = "×", tooltip = "Remove hotkey" };
                    clear.AddToClassList("secondary");
                    row.Add(clear);
                }
                list.Add(row);
            }
        }

        private int _globalBuilt = -1;

        private void RefreshGlobalHotkeys()
        {
            if (_globalBuilt == _hotkeysBuilt) return;
            _globalBuilt = _hotkeysBuilt;
            _root.Q("global-hotkey-list")?.Clear();
            _root.Q("motion-hotkey-list")?.Clear();
            _root.Q("overlay-hotkey-list")?.Clear();
            ExpressionHotkeys hk = _session.Hotkeys;
            foreach (string id in ExpressionHotkeys.ActionIds)
            {
                string action = id;
                string listName = id == ExpressionHotkeys.RecordMotion ? "motion-hotkey-list"
                    : id == ExpressionHotkeys.ToggleOverlayClickThrough ? "overlay-hotkey-list"
                    : "global-hotkey-list";
                VisualElement list = _root.Q(listName);
                if (list == null) continue;
                var row = new VisualElement();
                row.AddToClassList("hotkey-row");
                row.Add(new Label(ExpressionHotkeys.ActionLabel(action)));
                string bound = hk.Global.TryGetValue(action, out string c) && !string.IsNullOrEmpty(c) ? c : null;
                var btn = new Button(() => { if (hk.Listening == action) hk.StopListening(); else hk.Listen(action); })
                    { name = "hotkey" + action.Substring(1), text = hk.Listening == action ? "Press a key…" : bound ?? "Set key" };
                btn.AddToClassList("secondary");
                btn.AddToClassList("hotkey-key");
                btn.EnableInClassList("is-listening", hk.Listening == action);
                row.Add(btn);
                list.Add(row);
            }
        }

        private void BindLook()
        {
            if (_session == null) return;
            StudioLook look = _session.Look;
            var preset = _root.Q<DropdownField>("look-preset");
            if (preset != null)
            {
                preset.choices = new List<string>(StudioLook.PresetLabels);
                preset.index = (int)look.CurrentPreset;
                preset.RegisterValueChangedCallback(_ => look.CurrentPreset = (StudioLook.Preset)preset.index);
            }
            void Bind(string name, float value, Action<float> set)
            {
                var s = _root.Q<Slider>(name);
                if (s == null) return;
                s.SetValueWithoutNotify(value * 100f);
                s.RegisterValueChangedCallback(e => set(e.newValue / 100f));
            }
            Bind("look-rim", look.RimStrength, v => look.RimStrength = v);
            Bind("look-floor", look.LightFloor, v => look.LightFloor = v);
            Bind("look-ceiling", look.LightCeiling, v => look.LightCeiling = v);
            Bind("look-outline", look.OutlineScale, v => look.OutlineScale = v);
        }

        public static readonly string[] LimitGroups = { "eyelids", "gaze", "brows", "mouthOpen", "mouthLateral" };
        private string _limitsFor;
        private float _limitsSaveAt = -1f;

        private static RangePair LimitPair(FaceRangeSettings r, string group) => group switch
        {
            "eyelids" => r.eyelids,
            "gaze" => r.gaze,
            "brows" => r.brows,
            "mouthOpen" => r.mouthOpen,
            _ => r.mouthLateral,
        };

        /// <summary>Sets one face-limit group's maximum for the loaded avatar (saved shortly after).</summary>
        public void SetLimit(string group, float max)
        {
            if (_session == null || !_session.HasAvatar || _session.Host.Profile == null) return;
            RangePair pair = LimitPair(_session.Host.RangeSettings, group);
            pair.max = Mathf.Clamp(max, 0.2f, 1f);
            _limitsSaveAt = Time.realtimeSinceStartup + 1f;
        }

        private void RefreshLimits()
        {
            string key = _session.HasAvatar ? _session.AvatarPath : null;
            if (_limitsSaveAt > 0f && Time.realtimeSinceStartup >= _limitsSaveAt)
            {
                _limitsSaveAt = -1f;
                _session.Host.SaveProfile();
            }
            foreach (string g in LimitGroups) _root.Q("limit-" + g)?.SetEnabled(key != null);
            _root.Q("face-mode")?.SetEnabled(key != null);
            SetText("face-mode-detail", key != null ? $"Using {_session.FaceTierLabel}. This avatar supports {_session.SupportedFaceModes}." : "Load an avatar first.");
            _root.Q<DropdownField>("face-mode")?.SetValueWithoutNotify(StudioSession.FaceModeLabels[_session.FaceModeIndex]);
            if (key == _limitsFor) return;
            _limitsFor = key;
            if (key == null) return;
            FaceRangeSettings r = _session.Host.RangeSettings;
            foreach (string g in LimitGroups) _root.Q<Slider>("limit-" + g)?.SetValueWithoutNotify(LimitPair(r, g).max * 100f);
        }

        private string BuildStatusText(bool tracking)
        {
            if (!tracking) return "Tracking is off.";
            string mode = _session.TrackingMode == TrackingSourceMode.Hybrid ? "Auto" : _session.TrackingMode.ToString();
            var lines = new List<string> { $"Source: {mode} · face from {_session.ActiveFaceSource}" };
            MediaPipeTrackingSource cam = _session.Webcam;
            if (cam != null && cam.IsRunning)
            {
                lines.Add($"Camera: {cam.ActiveDeviceName} · {cam.CaptureBackend}");
                lines.Add($"Camera {cam.CameraFps:F0} fps · app {1f / Mathf.Max(1e-4f, Time.smoothDeltaTime):F0} fps");
                lines.Add($"Face {(_session.IsReceivingTracking ? "tracked" : "lost")} · left hand {(cam.LeftHandTracked ? "tracked" : "lost")} · right hand {(cam.RightHandTracked ? "tracked" : "lost")}");
            }
            lines.Add(_session.IsCalibrating ? "Calibrating…" : _session.WizardDone ? "Calibrated" : "Calibration wizard not run yet");
            if (_session.AwayMode) lines.Add("Away mode is on");
            return string.Join("\n", lines);
        }

        public int CompletedSteps =>
            _session == null ? 0
                : (_session.HasAvatar ? 1 : 0)
                  + (_session.IsTracking ? 1 : 0)
                  + (_session.WizardDone ? 1 : 0)
                  + (_session.IsSpoutActive ? 1 : 0);

        // ---- Toasts ----------------------------------------------------------------------------

        public void ShowToast(string message, bool isError)
        {
            VisualElement stack = _root?.Q("toast-stack");
            if (stack == null || string.IsNullOrWhiteSpace(message)) return;

            // Info toasts replace each other ("Loading…" → "Loaded"); errors stay until dismissed.
            foreach (VisualElement existing in stack.Children().ToList())
            {
                if (!existing.ClassListContains("is-error") || existing.Q<Label>()?.text == message)
                {
                    stack.Remove(existing);
                }
            }

            var toast = new VisualElement();
            toast.AddToClassList("surface");
            toast.AddToClassList("toast");
            toast.EnableInClassList("is-error", isError);
            var text = new Label(message);
            text.AddToClassList("toast-text");
            toast.Add(text);

            if (isError)
            {
                var close = new Button(() => toast.RemoveFromHierarchy());
                close.AddToClassList("close-btn");
                close.tooltip = "Dismiss";
                var icon = new VisualElement();
                icon.AddToClassList("icon");
                icon.AddToClassList("icon-close");
                icon.pickingMode = PickingMode.Ignore;
                close.Add(icon);
                toast.Add(close);
            }
            else
            {
                toast.schedule.Execute(() => toast.RemoveFromHierarchy()).StartingIn((long)(ToastSeconds * 1000));
            }

            stack.Add(toast);
            while (stack.childCount > MaxToasts) stack.RemoveAt(0);
        }

        // ---- Mode, theme, zen, auto-hide -----------------------------------------------------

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
            _root.Q("theme-dark-btn")?.EnableInClassList("is-selected", !light);
            _root.Q("theme-light-btn")?.EnableInClassList("is-selected", light);
            if (_session != null && _session.ViewportCamera != null && !_session.IsDesktopOverlayActive)
            {
                _session.ViewportCamera.clearFlags = CameraClearFlags.SolidColor;
                _session.ViewportCamera.backgroundColor = light ? LightViewport : DarkViewport;
            }
            PlayerPrefs.SetInt(ThemePref, light ? 1 : 0);
        }

        public void SetZen(bool zen)
        {
            if (_root == null) return;
            _root.EnableInClassList("is-zen", zen);
            if (zen) Preview?.SetSuppressed(true);
        }

        public void SetAutoHide(bool enabled)
        {
            AutoHide = enabled;
            _root?.Q<Toggle>("autohide-toggle")?.SetValueWithoutNotify(enabled);
            PlayerPrefs.SetInt(AutoHidePref, enabled ? 1 : 0);
            if (!enabled) _root?.RemoveFromClassList("is-idle");
        }

        public void MarkActivity()
        {
            _lastActivity = Time.realtimeSinceStartup;
            _root?.RemoveFromClassList("is-idle");
        }

        /// <summary>Fades chrome after <see cref="IdleSeconds"/> without input, unless a card is open.</summary>
        public void UpdateIdle(float now, bool hadActivity)
        {
            if (_root == null) return;
            if (hadActivity) _lastActivity = now;

            bool idle = AutoHide
                        && _session != null && _session.HasAvatar
                        && now - _lastActivity >= IdleSeconds;
            _root.EnableInClassList("is-idle", idle);
        }

        // ---- Viewport mouse ------------------------------------------------------------------

        private void BindViewport(VisualElement surface)
        {
            if (surface == null) return;

            surface.RegisterCallback<PointerDownEvent>(e =>
            {
                MarkActivity();
                if (IsMenuOpen) return;

                if (_session == null || !_session.HasAvatar) return;

                if (e.button == 0 && e.clickCount == 2)
                {
                    _session.ResetView();
                    return;
                }

                if (_session.IsDesktopOverlayActive && !_session.IsOverlayClickThrough && e.button == 0)
                {
                    _session.BeginOverlayWindowDrag();
                    return;
                }

                _dragButton = e.button;
                surface.CapturePointer(e.pointerId);
            });

            surface.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (_dragButton < 0 || !surface.HasPointerCapture(e.pointerId)) return;
                StudioCameraController cam = _session.CameraController;
                if (cam == null) return;

                Vector2 d = e.deltaPosition;
                if (_dragButton == 1) cam.Orbit(d.x, d.y);
                else cam.Pan(d.x, -d.y, surface.layout.height);
            });

            surface.RegisterCallback<PointerUpEvent>(e =>
            {
                if (surface.HasPointerCapture(e.pointerId)) surface.ReleasePointer(e.pointerId);
                _dragButton = -1;
            });

            surface.RegisterCallback<WheelEvent>(e =>
            {
                MarkActivity();
                if (IsMenuOpen || _session == null || !_session.HasAvatar || _session.CameraController == null) return;
                if (Mathf.Abs(e.delta.y) > 0.001f) _session.CameraController.Zoom(-Mathf.Sign(e.delta.y));
                e.StopPropagation();
            });
        }

        // ---- Commands ----------------------------------------------------------------------------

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

            // First start on this PC: the calibration wizard picks the source and starts tracking itself.
            if (!_session.WizardDone && Wizard != null)
            {
                Wizard.Open();
                return;
            }

            int index = _root.Q<DropdownField>("tracking-source")?.index ?? 0;
            var mode = ModeFromSourceIndex(index);
            _session.StartTracking(mode);
        }

        private string[] _deviceCache;
        private float _deviceScanAt;

        private void RefreshCameraChoices()
        {
            // Device lookups are cheap but not free; rescan every few seconds so plugged-in cameras appear.
            if (_deviceCache == null || Time.realtimeSinceStartup >= _deviceScanAt)
            {
                _deviceCache = _session.CameraDevices;
                _deviceScanAt = Time.realtimeSinceStartup + 3f;
            }
            string chosen = _session.CameraDevice;
            string active = System.Array.IndexOf(_deviceCache, chosen) >= 0 ? chosen
                : _deviceCache.Length > 0 ? _deviceCache[0] : string.Empty;

            var dropdown = _root.Q<DropdownField>("camera-device");
            if (dropdown != null)
            {
                var list = _deviceCache.Length > 0 ? new List<string>(_deviceCache) : new List<string> { "No camera found" };
                if (dropdown.choices == null || !dropdown.choices.SequenceEqual(list)) dropdown.choices = list;
                int index = Mathf.Max(0, list.IndexOf(active));
                if (dropdown.index != index) dropdown.SetValueWithoutNotify(list[index]);
                dropdown.SetEnabled(_deviceCache.Length > 0);
            }
            _root.Q<DropdownField>("camera-resolution")?.SetValueWithoutNotify(
                StudioSession.CameraResolutionLabels[_session.CameraResolutionIndex]);
            Preview?.SetDevices(_deviceCache, active);
        }

        private void ToggleRecording(string label)
        {
            if (_session.IsRecordingLandmarks) _session.StopLandmarkRecording();
            else _session.StartLandmarkRecording(label);
        }

        public void ToggleWheel()
        {
            if (Wheel == null) return;
            Wheel.Toggle();
            Refresh();
        }

        public void TogglePhotoStudio()
        {
            if (PhotoStudio == null) return;
            if (PhotoStudio.IsOpen) PhotoStudio.Close();
            else
            {
                if (Wheel != null && Wheel.IsOpen) Wheel.Close();
                PhotoStudio.Open();
            }
            Refresh();
        }

        private void CapturePng()
        {
            _session.CapturePng(_session.OutputResolution);
        }

        private void HandleShortcuts()
        {
            if (_session == null) return;
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool textFocused = _root?.panel?.focusController?.focusedElement is TextField;

            if (Input.GetKeyDown(KeyCode.F9)) SetZen(!IsZen);
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (Wheel != null && Wheel.IsOpen) { Wheel.Close(); Refresh(); }
                else if (PhotoStudio != null && PhotoStudio.IsOpen) { PhotoStudio.Close(); Refresh(); }
                else if (IsZen) SetZen(false);
            }
            if (!textFocused && Input.GetKeyDown(KeyCode.Tab) && !IsZen) ToggleWheel();
            if (!textFocused && Wheel != null && Wheel.IsOpen)
            {
                for (int d = 1; d <= 8; d++)
                {
                    if (Input.GetKeyDown(KeyCode.Alpha0 + d) || Input.GetKeyDown(KeyCode.Keypad0 + d))
                    {
                        Wheel.HandleNumberKey(d);
                    }
                }
            }
            if (ctrl && Input.GetKeyDown(KeyCode.K)) _session.Calibrate();
            if (ctrl && Input.GetKeyDown(KeyCode.P)) CapturePng();
            if (ctrl && Input.GetKeyDown(KeyCode.O)) OpenAvatarDialog();

            if (Input.GetKeyDown(KeyCode.Space) && !textFocused)
            {
                _session.AwayMode = !_session.AwayMode;
            }
        }

        // ---- View --------------------------------------------------------------------------------

        public void Refresh()
        {
            if (_root == null || _session == null) return;

            bool hasAvatar = _session.HasAvatar;
            bool tracking = _session.IsTracking;
            bool live = _session.IsSpoutActive;

            Show("empty-state", !hasAvatar && !_session.IsLoading && !IsMenuOpen);
            RefreshRecent(hasAvatar);

            // Steps.

            Step("avatar", hasAvatar,
                _session.IsLoading ? "Loading…" : hasAvatar ? _session.AvatarName : "No avatar loaded",
                hasAvatar ? "Change" : "Open file");
            string trackingText = !tracking ? "Camera is off"
                : _session.IsCalibrating ? $"Calibrating {Mathf.RoundToInt(_session.CalibrationProgress * 100f)}%"
                : _session.IsReceivingTracking ? "Tracking live"
                : "Waiting for frames…";
            if (tracking && _session.AwayMode) trackingText += " · Away";
            Step("tracking", tracking, trackingText, tracking ? "Stop" : "Start");
            bool calibrated = _session.WizardDone;
            Step("calibration", calibrated,
                _session.IsCalibrating ? $"Calibrating {Mathf.RoundToInt(_session.CalibrationProgress * 100f)}%"
                : calibrated ? "Done · re-run any time" : "Required",
                calibrated ? "Re-run" : "Run");
            Step("output", live,
                live ? $"Live · {ResolutionChoices[(int)_session.OutputResolution]}" : "Not streaming",
                live ? "Stop" : "Go live");

            // Avatar card.
            SetText("avatar-name", hasAvatar ? _session.AvatarName : "No avatar loaded");
            SetText("avatar-file", hasAvatar ? Path.GetFileName(_session.AvatarPath) : string.Empty);
            SetText("avatar-tier", _session.FaceTierLabel);
            Show("avatar-tier", hasAvatar);
            SetText("avatar-open-btn", hasAvatar ? "Change avatar" : "Open avatar file");
            _root.Q("reset-view-btn")?.SetEnabled(hasAvatar);

            // Tracking card.
            SetText("tracking-detail", _session.LightTrackerStatus ?? trackingText);
            SetText("tracking-start-btn", tracking ? "Stop" : "Start camera");
            _root.Q("tracking-start-btn")?.EnableInClassList("is-live", tracking);
            _root.Q("tracking-source")?.SetEnabled(!tracking);
            int sourceIndex = _root.Q<DropdownField>("tracking-source")?.index ?? 0;
            Show("camera-settings", sourceIndex != 2);
            RefreshCameraChoices();
            _root.Q<Toggle>("show-preview-toggle")?.SetValueWithoutNotify(Preview != null && Preview.IsOpen);
            SetText("panel-away-btn", _session.AwayMode ? "Back from away" : "Away mode");
            _root.Q("panel-away-btn")?.EnableInClassList("is-live", _session.AwayMode);
            SetText("status-detail", BuildStatusText(tracking));
            SetText("perf-status", Performance.FormatSummary());
            RefreshLimits();
            RefreshSliderValues();
            RefreshFaceExtras();
            SetText("iphone-endpoint", $"iFacialMocap: {_session.IPhoneEndpoint}");
            bool recording = _session.IsRecordingLandmarks;
            SetText("record-status", recording ? $"Recording… {Mathf.RoundToInt(_session.RecordingProgress * 100f)}% (click again to stop)"
                : !string.IsNullOrEmpty(_session.LastRecordingPath) ? $"Saved {Path.GetFileName(_session.LastRecordingPath)}" : string.Empty);
            _root.Q<Toggle>("debug-log-toggle")?.SetValueWithoutNotify(_session.IsDebugLogging);
            SetText("debug-log-status", _session.IsDebugLogging ? $"Logging to {Path.GetFileName(_session.DebugLogPath)}"
                : !string.IsNullOrEmpty(_session.LastDebugLogPath) ? $"Saved {Path.GetFileName(_session.LastDebugLogPath)}" : string.Empty);
            _root.Q("record-still-btn")?.SetEnabled(tracking);
            _root.Q("record-moving-btn")?.SetEnabled(tracking);

            // Output card.
            SetText("output-detail", live ? $"Live to OBS · {ResolutionChoices[(int)_session.OutputResolution]}" : "Not streaming");
            SetText("spout-btn", live ? "Stop OBS output" : "Send to OBS");
            _root.Q("spout-btn")?.EnableInClassList("is-live", live);

            // Motion capture card.
            bool motion = _session.IsRecordingMotion;
            TimeSpan length = TimeSpan.FromSeconds(_session.MotionSeconds);
            SetText("motion-status", motion ? $"Recording  {(int)length.TotalMinutes}:{length.Seconds:00}"
                : _session.IsSavingMotion ? "Saving…"
                : !hasAvatar ? "Load an avatar first."
                : !tracking ? "Start tracking first."
                : !string.IsNullOrEmpty(_session.LastMotionPath) ? $"Saved {Path.GetFileNameWithoutExtension(_session.LastMotionPath)}"
                : "Ready");
            SetText("motion-btn", motion ? "Stop and save" : "Record");
            bool canRecord = motion || (hasAvatar && tracking && !_session.IsSavingMotion);
            foreach (string button in new[] { "motion-btn", "live-record" })
            {
                _root.Q(button)?.SetEnabled(canRecord);
                _root.Q(button)?.EnableInClassList("is-recording", motion);
            }
            _root.Q("motion-rate")?.SetEnabled(!motion);

            // Bar states.
            _root.Q("live-golive")?.EnableInClassList("is-live", live);
            _root.Q("live-away")?.EnableInClassList("is-active", _session.AwayMode);
            _root.Q("live-expressions")?.EnableInClassList("is-active", Wheel != null && Wheel.IsOpen);
            _root.Q("live-photo")?.EnableInClassList("is-active", _session.IsPhotoStudioOpen);

            // Desktop Overlay state & viewport transparency.
            bool overlay = _session.IsDesktopOverlayActive;
            bool clickThrough = _session.IsOverlayClickThrough;
            _root.EnableInClassList("is-overlay", overlay);
            _root.EnableInClassList("is-overlay-clickthrough", clickThrough);
            SetText("overlay-status", !overlay ? "Windowed studio" : clickThrough ? "Overlay active · click-through" : "Overlay active · draggable");
            SetText("overlay-btn", overlay ? "Exit desktop overlay" : "Enter desktop overlay");
            _root.Q("overlay-btn")?.EnableInClassList("is-live", overlay);
            var ctToggle = _root.Q<Toggle>("overlay-clickthrough-toggle");
            if (ctToggle != null)
            {
                ctToggle.SetEnabled(overlay);
                ctToggle.SetValueWithoutNotify(clickThrough);
            }
            if (_session.ViewportCamera != null)
            {
                _session.ViewportCamera.clearFlags = CameraClearFlags.SolidColor;
                _session.ViewportCamera.backgroundColor = overlay
                    ? new Color(0f, 0f, 0f, 0f)
                    : (IsLightTheme ? LightViewport : DarkViewport);
            }

            if (Wheel != null && Wheel.IsOpen) Wheel.Refresh();
            PhotoStudio?.Refresh();
        }

        private void Step(string id, bool isDone, string detail, string buttonText)
        {
            _root.Q("step-" + id)?.EnableInClassList("is-done", isDone);
            SetText($"step-{id}-badge", isDone ? string.Empty : (Array.IndexOf(new[] { "avatar", "tracking", "calibration", "output" }, id) + 1).ToString());
            SetText($"step-{id}-detail", detail);
            SetText($"step-{id}-btn", buttonText);
            _root.Q($"step-{id}-btn")?.EnableInClassList("is-live", isDone);
        }

        private void RefreshRecent(bool hasAvatar)
        {
            VisualElement list = _root.Q("recent-list");
            if (list == null || hasAvatar) return;

            IReadOnlyList<string> recent = _session.RecentAvatars;
            if (list.childCount == recent.Count + (recent.Count > 0 ? 1 : 0)) return;

            list.Clear();
            if (recent.Count == 0) return;

            var heading = new Label("RECENT");
            heading.AddToClassList("section-label");
            list.Add(heading);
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

        private void BuildShortcutList()
        {
            VisualElement list = _root.Q("shortcut-list");
            if (list == null) return;
            list.Clear();
            foreach ((string keys, string action) in Shortcuts)
            {
                var row = new VisualElement();
                row.AddToClassList("shortcut-row");
                var label = new Label(action);
                label.AddToClassList("muted");
                var kbd = new Label(keys);
                kbd.AddToClassList("kbd");
                row.Add(label);
                row.Add(kbd);
                list.Add(row);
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
                    MarkActivity();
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
