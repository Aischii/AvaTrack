using System;
using System.Collections.Generic;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Outputs;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Thumbnail / Photo Studio Mode overlay (docs/05 §3): Rule-of-Thirds guide, pose freeze/timer,
    /// pose presets, expression &amp; look-at-camera overrides, FOV/view framing, lighting, and 1080p/4K PNG export.
    /// </summary>
    public sealed class PhotoStudioOverlay
    {
        private readonly VisualElement _studioRoot;
        private readonly StudioSession _session;

        private readonly VisualElement _host;
        private readonly VisualElement _thirdsGrid;
        private readonly Label _timerBanner;
        private readonly VisualElement _panel;
        private readonly VisualElement _bar;

        private readonly DropdownField _poseDropdown;
        private readonly DropdownField _exprDropdown;
        private readonly Slider _exprWeightSlider;
        private readonly Toggle _lookAtCameraToggle;
        private readonly Slider _fovSlider;
        private readonly Toggle _thirdsToggle;
        private readonly DropdownField _lookPresetDropdown;
        private readonly Slider _lookRimSlider;

        private readonly List<string> _expressionIds = new List<string>();
        private string _builtForAvatar;

        public bool IsOpen => _session != null && _session.IsPhotoStudioOpen;
        public bool ShowThirdsGrid { get; private set; } = true;
        public VisualElement Root => _host;

        public PhotoStudioOverlay(VisualElement studioRoot, StudioSession session)
        {
            _studioRoot = studioRoot;
            _session = session;

            _host = new VisualElement { name = "photo-studio-overlay", pickingMode = PickingMode.Ignore };
            _host.AddToClassList("photo-studio-overlay");

            // Rule of thirds guide overlay (UI layer only — culled from CaptureRig)
            _thirdsGrid = new VisualElement { name = "photo-thirds-grid", pickingMode = PickingMode.Ignore };
            _thirdsGrid.AddToClassList("photo-thirds-grid");
            AddGridLine(_thirdsGrid, "thirds-v1", true, 33.333f);
            AddGridLine(_thirdsGrid, "thirds-v2", true, 66.666f);
            AddGridLine(_thirdsGrid, "thirds-h1", false, 33.333f);
            AddGridLine(_thirdsGrid, "thirds-h2", false, 66.666f);
            _host.Add(_thirdsGrid);

            _timerBanner = new Label(string.Empty) { name = "photo-timer-banner", pickingMode = PickingMode.Ignore };
            _timerBanner.AddToClassList("wizard-banner");
            _timerBanner.AddToClassList("photo-timer-banner");
            _host.Add(_timerBanner);

            // Compact right Photo Studio panel
            _panel = new VisualElement { name = "photo-panel" };
            _panel.AddToClassList("photo-panel");
            _panel.AddToClassList("surface");

            var titleRow = new VisualElement();
            titleRow.AddToClassList("card-title-row");
            titleRow.Add(new Label("Photo Studio") { name = "photo-panel-title" });
            titleRow[0].AddToClassList("card-title");
            var closeBtn = new Button(Close) { name = "photo-close-btn", text = "×", tooltip = "Exit Photo Studio (Esc)" };
            closeBtn.AddToClassList("close-btn");
            titleRow.Add(closeBtn);
            _panel.Add(titleRow);

            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.AddToClassList("panel-scroll");

            // Pose section
            var poseCard = NewCard("Pose");
            var freezeRow = new VisualElement();
            freezeRow.AddToClassList("button-row");
            var freezeNow = new Button(() => _session?.FreezeCurrentPose()) { name = "photo-freeze-btn", text = "Freeze live", tooltip = "Capture current tracked pose" };
            freezeNow.AddToClassList("primary");
            var freeze3 = new Button(() => _session?.StartPhotoFreezeTimer(3f)) { name = "photo-freeze-3s-btn", text = "3s", tooltip = "Freeze pose after 3 seconds" };
            freeze3.AddToClassList("secondary");
            var freeze5 = new Button(() => _session?.StartPhotoFreezeTimer(5f)) { name = "photo-freeze-5s-btn", text = "5s", tooltip = "Freeze pose after 5 seconds" };
            freeze5.AddToClassList("secondary");
            freezeRow.Add(freezeNow);
            freezeRow.Add(freeze3);
            freezeRow.Add(freeze5);
            poseCard.Add(freezeRow);

            var presetLabel = new Label("Preset");
            presetLabel.AddToClassList("option-subtitle");
            poseCard.Add(presetLabel);
            _poseDropdown = new DropdownField(new List<string>(PhotoPosePresets.Labels), 0) { name = "photo-pose-dropdown" };
            _poseDropdown.RegisterValueChangedCallback(_ => _session?.SetPhotoPose((PhotoPosePreset)_poseDropdown.index));
            poseCard.Add(_poseDropdown);
            scroll.Add(poseCard);

            // Expression & Gaze section
            var exprCard = NewCard("Expression & gaze");
            var exprLabel = new Label("Expression");
            exprLabel.AddToClassList("option-subtitle");
            exprCard.Add(exprLabel);
            _exprDropdown = new DropdownField(new List<string> { "None" }, 0) { name = "photo-expr-dropdown" };
            _exprDropdown.RegisterValueChangedCallback(_ =>
            {
                string id = _exprDropdown.index > 0 && _exprDropdown.index <= _expressionIds.Count
                    ? _expressionIds[_exprDropdown.index - 1]
                    : string.Empty;
                _session?.SetPhotoExpression(id, _exprWeightSlider.value / 100f);
            });
            exprCard.Add(_exprDropdown);

            _exprWeightSlider = new Slider("Strength", 0f, 100f) { name = "photo-expr-weight", value = 100f };
            _exprWeightSlider.RegisterValueChangedCallback(e =>
            {
                if (_session != null && !string.IsNullOrEmpty(_session.PhotoExpressionId))
                {
                    _session.SetPhotoExpression(_session.PhotoExpressionId, e.newValue / 100f);
                }
            });
            exprCard.Add(_exprWeightSlider);

            _lookAtCameraToggle = new Toggle("Look at camera") { name = "photo-look-camera" };
            _lookAtCameraToggle.RegisterValueChangedCallback(e => _session?.SetPhotoLookAtCamera(e.newValue));
            exprCard.Add(_lookAtCameraToggle);
            scroll.Add(exprCard);

            // Camera Framing section
            var camCard = NewCard("Camera framing");
            _fovSlider = new Slider("Field of view", 10f, 60f) { name = "photo-fov", value = 28f };
            _fovSlider.AddToClassList("slider-deg");
            _fovSlider.RegisterValueChangedCallback(e => _session?.SetFieldOfView(e.newValue));
            camCard.Add(_fovSlider);

            _thirdsToggle = new Toggle("Rule of thirds grid") { name = "photo-thirds-toggle", value = true };
            _thirdsToggle.RegisterValueChangedCallback(e => SetThirdsGrid(e.newValue));
            camCard.Add(_thirdsToggle);

            var viewRow = new VisualElement();
            viewRow.AddToClassList("button-row");
            var saveViewBtn = new Button(() => _session?.SaveView()) { name = "photo-save-view", text = "Save view", tooltip = "Save this view for this avatar" };
            saveViewBtn.AddToClassList("secondary");
            var resetViewBtn = new Button(() => _session?.ResetView()) { name = "photo-reset-view", text = "Reset view", tooltip = "Reset camera framing" };
            resetViewBtn.AddToClassList("secondary");
            viewRow.Add(saveViewBtn);
            viewRow.Add(resetViewBtn);
            camCard.Add(viewRow);
            scroll.Add(camCard);

            // Lighting section (mirrors StudioLook)
            var lightCard = NewCard("Studio lighting");
            var lookLabel = new Label("Look");
            lookLabel.AddToClassList("option-subtitle");
            lightCard.Add(lookLabel);
            _lookPresetDropdown = new DropdownField(new List<string>(StudioLook.PresetLabels), 0) { name = "photo-look-preset" };
            _lookPresetDropdown.RegisterValueChangedCallback(_ =>
            {
                if (_session != null) _session.Look.CurrentPreset = (StudioLook.Preset)_lookPresetDropdown.index;
            });
            lightCard.Add(_lookPresetDropdown);

            _lookRimSlider = new Slider("Rim light", 0f, 200f) { name = "photo-look-rim", value = 100f };
            _lookRimSlider.RegisterValueChangedCallback(e =>
            {
                if (_session != null) _session.Look.RimStrength = e.newValue / 100f;
            });
            lightCard.Add(_lookRimSlider);
            scroll.Add(lightCard);

            _panel.Add(scroll);
            _host.Add(_panel);

            // Bottom Photo Studio export bar
            _bar = new VisualElement { name = "photo-bar" };
            _bar.AddToClassList("photo-bar");
            _bar.AddToClassList("surface");

            var save1080 = new Button(() => _session?.CapturePhotoStudioPng(OutputResolution.Fhd1080, false))
            {
                name = "photo-save-1080",
                text = "Save 1080p PNG",
                tooltip = "Save transparent 1920x1080 PNG"
            };
            save1080.AddToClassList("primary");

            var save4k = new Button(() => _session?.CapturePhotoStudioPng(OutputResolution.Uhd4K, false))
            {
                name = "photo-save-4k",
                text = "Save 4K PNG",
                tooltip = "Save transparent 3840x2160 PNG"
            };
            save4k.AddToClassList("secondary");

            var copyBtn = new Button(() => _session?.CapturePhotoStudioPng(OutputResolution.Fhd1080, true))
            {
                name = "photo-copy-png",
                text = "Copy PNG",
                tooltip = "Copy transparent 1080p PNG to clipboard"
            };
            copyBtn.AddToClassList("secondary");

            var exitBtn = new Button(Close)
            {
                name = "photo-exit-btn",
                text = "Done",
                tooltip = "Exit Photo Studio (Esc)"
            };
            exitBtn.AddToClassList("secondary");

            _bar.Add(save1080);
            _bar.Add(save4k);
            _bar.Add(copyBtn);
            _bar.Add(exitBtn);
            _host.Add(_bar);

            _studioRoot.Add(_host);
            _host.style.display = DisplayStyle.None;
        }

        public void Open()
        {
            _session?.EnterPhotoStudio();
            Refresh();
        }

        public void Close()
        {
            _session?.ExitPhotoStudio();
            Refresh();
        }

        public void SetThirdsGrid(bool visible)
        {
            ShowThirdsGrid = visible;
            _thirdsToggle?.SetValueWithoutNotify(visible);
            if (_thirdsGrid != null) _thirdsGrid.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        public void Refresh()
        {
            bool open = IsOpen;
            _host.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
            _studioRoot.EnableInClassList("is-photo-studio", open);
            if (!open) return;

            _thirdsGrid.style.display = ShowThirdsGrid ? DisplayStyle.Flex : DisplayStyle.None;
            _thirdsToggle.SetValueWithoutNotify(ShowThirdsGrid);

            float cd = _session.PhotoFreezeCountdown;
            if (cd > 0f)
            {
                _timerBanner.text = Mathf.CeilToInt(cd).ToString();
                _timerBanner.style.display = DisplayStyle.Flex;
            }
            else
            {
                _timerBanner.style.display = DisplayStyle.None;
            }

            _poseDropdown.SetValueWithoutNotify(PhotoPosePresets.Labels[(int)_session.PhotoPose]);
            _lookAtCameraToggle.SetValueWithoutNotify(_session.PhotoLookAtCamera);
            if (_session.CameraController != null)
            {
                _fovSlider.SetValueWithoutNotify(_session.CameraController.FieldOfView);
            }
            _lookPresetDropdown.SetValueWithoutNotify(StudioLook.PresetLabels[(int)_session.Look.CurrentPreset]);
            _lookRimSlider.SetValueWithoutNotify(_session.Look.RimStrength * 100f);

            string avatarKey = _session.HasAvatar ? _session.AvatarPath : string.Empty;
            if (avatarKey != _builtForAvatar)
            {
                _builtForAvatar = avatarKey;
                _expressionIds.Clear();
                var choices = new List<string> { "None" };
                if (_session.HasAvatar && _session.Host.Current != null)
                {
                    foreach (AvatarExpressionItem item in _session.Host.Current.Expressions)
                    {
                        _expressionIds.Add(item.Id);
                        choices.Add(string.IsNullOrEmpty(item.DisplayName) ? item.Id : item.DisplayName);
                    }
                }
                _exprDropdown.choices = choices;
                _exprDropdown.index = 0;
            }
        }

        private static VisualElement NewCard(string title)
        {
            var card = new VisualElement();
            card.AddToClassList("option-card");
            var label = new Label(title);
            label.AddToClassList("option-title");
            card.Add(label);
            return card;
        }

        private static void AddGridLine(VisualElement parent, string name, bool vertical, float percent)
        {
            var line = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
            line.AddToClassList(vertical ? "thirds-line-v" : "thirds-line-h");
            if (vertical) line.style.left = Length.Percent(percent);
            else line.style.top = Length.Percent(percent);
            parent.Add(line);
        }
    }
}
