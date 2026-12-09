using System;
using System.Collections.Generic;
using AvaTrack.Core.Tracking;
using AvaTrack.Tracking.MediaPipe;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// First-run calibration: pick the source, hold both hands beside the face at nose height (measures arm
    /// proportions, checks every part is tracked), then a relaxed neutral face (head, body and face baseline).
    /// Opens the first time the camera starts; re-run from the Tracking card. Lives in the UI panel only.
    /// </summary>
    public sealed class CalibrationWizard
    {
        public enum Step { Closed, Source, Pose, Face, Done }

        private const string AutoPref = "AvaTrack.WizardAutoStart";
        private const string CountdownPref = "AvaTrack.WizardCountdown";
        private static readonly int[] Countdowns = { 3, 5, 10 };
        private const float StaleSeconds = 0.5f;
        private const float MeasureSeconds = 1.0f;

        private readonly StudioSession _session;
        private readonly Func<int, TrackingSourceMode> _modeFromIndex;
        private readonly Action<int> _setSourceIndex;
        private readonly TrackingOverlay.Snapshot _snapshot = new TrackingOverlay.Snapshot();

        public VisualElement Root { get; }
        public Step Current { get; private set; } = Step.Closed;
        public bool IsOpen => Current != Step.Closed;
        public PoseCheck LastCheck { get; private set; }

        private readonly Label _title, _subtitle, _hint, _footer;
        private readonly VisualElement _sourcePage, _videoPage, _chips, _frame, _overlay;
        private readonly Image _video;
        private readonly Label _banner;
        private readonly Button _primary, _skip, _cancel;
        private readonly Toggle _auto;
        private readonly DropdownField _countdown;
        private readonly Dictionary<string, Label> _chipLabels = new Dictionary<string, Label>();

        private bool _openedPreview;
        private float _readyFor;      // seconds the pose has been held while counting down
        private bool _counting;
        private float _measureTime;
        private readonly List<Vector3> _armSamples = new List<Vector3>();
        private bool _faceStarted;
        private bool _armsMeasured;

        public struct PoseCheck
        {
            public bool Head, LeftHand, RightHand, Pose;
            public string Hint;
            public bool AllOk => Head && LeftHand && RightHand && Pose;
        }

        public CalibrationWizard(VisualElement parent, StudioSession session, Action<int> setSourceIndex)
        {
            _session = session;
            _setSourceIndex = setSourceIndex;

            Root = new VisualElement { name = "calibration-wizard" };
            Root.AddToClassList("wizard-backdrop");
            Root.style.display = DisplayStyle.None;

            var card = new VisualElement { name = "calibration-wizard-card" };
            card.AddToClassList("surface");
            card.AddToClassList("wizard-card");
            Root.Add(card);

            _title = new Label("Calibration") { name = "wizard-title" };
            _title.AddToClassList("wizard-title");
            card.Add(_title);
            _subtitle = new Label { name = "wizard-subtitle" };
            _subtitle.AddToClassList("muted");
            _subtitle.AddToClassList("wizard-subtitle");
            card.Add(_subtitle);

            // Step 1: source.
            _sourcePage = new VisualElement { name = "wizard-source" };
            _sourcePage.AddToClassList("wizard-source");
            AddSourceOption("wizard-source-auto", "Auto (recommended)",
                "Uses everything available: webcam for body and hands, and your iPhone face whenever iFacialMocap is connected, switching smoothly.", 0);
            AddSourceOption("wizard-source-webcam", "Webcam only", "Face, body and hands from your webcam; ignores the iPhone.", 1);
            AddSourceOption("wizard-source-iphone", "iPhone only (iFacialMocap)",
                "Face from your iPhone. The body follows your head with gentle breathing; the webcam stays off.", 2);
            card.Add(_sourcePage);

            // Steps 2-3: live camera.
            _videoPage = new VisualElement { name = "wizard-video-page" };
            _frame = new VisualElement { name = "wizard-frame" };
            _frame.AddToClassList("wizard-frame");
            _video = new Image { name = "wizard-video", scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            _video.style.position = Position.Absolute;
            _video.style.left = _video.style.top = _video.style.right = _video.style.bottom = 0;
            _frame.Add(_video);
            _overlay = new VisualElement { name = "wizard-overlay", pickingMode = PickingMode.Ignore };
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
            _overlay.generateVisualContent += DrawOverlay;
            _frame.Add(_overlay);
            _banner = new Label { name = "wizard-banner", pickingMode = PickingMode.Ignore };
            _banner.AddToClassList("wizard-banner");
            _frame.Add(_banner);
            _videoPage.Add(_frame);

            _chips = new VisualElement { name = "wizard-chips" };
            _chips.AddToClassList("wizard-chips");
            foreach (string chip in new[] { "Head", "Left hand", "Right hand", "Pose" })
            {
                var l = new Label(chip) { name = "wizard-chip-" + chip.Replace(' ', '-').ToLowerInvariant() };
                l.AddToClassList("wizard-chip");
                _chipLabels[chip] = l;
                _chips.Add(l);
            }
            _videoPage.Add(_chips);
            _hint = new Label { name = "wizard-hint" };
            _hint.AddToClassList("wizard-hint");
            _videoPage.Add(_hint);
            card.Add(_videoPage);

            _footer = new Label { name = "wizard-footer" };
            _footer.AddToClassList("muted");
            _footer.AddToClassList("wizard-footer");
            card.Add(_footer);

            var bar = new VisualElement();
            bar.AddToClassList("wizard-bar");
            _auto = new Toggle("Start automatically") { name = "wizard-auto" };
            _auto.SetValueWithoutNotify(PlayerPrefs.GetInt(AutoPref, 1) == 1);
            _auto.RegisterValueChangedCallback(e => { PlayerPrefs.SetInt(AutoPref, e.newValue ? 1 : 0); _readyFor = 0f; });
            bar.Add(_auto);
            _countdown = new DropdownField("Countdown") { name = "wizard-countdown" };
            _countdown.choices = new List<string> { "3 sec", "5 sec", "10 sec" };
            _countdown.index = Mathf.Clamp(PlayerPrefs.GetInt(CountdownPref, 0), 0, 2);
            _countdown.RegisterValueChangedCallback(_ => PlayerPrefs.SetInt(CountdownPref, _countdown.index));
            bar.Add(_countdown);
            var spacer = new VisualElement();
            spacer.style.flexGrow = 1;
            bar.Add(spacer);
            _skip = new Button(SkipStep) { name = "wizard-skip", text = "Skip step" };
            _skip.AddToClassList("secondary");
            bar.Add(_skip);
            _cancel = new Button(Cancel) { name = "wizard-cancel", text = "Cancel" };
            _cancel.AddToClassList("secondary");
            bar.Add(_cancel);
            _primary = new Button(PrimaryClicked) { name = "wizard-primary", text = "Start now" };
            _primary.AddToClassList("primary");
            bar.Add(_primary);
            card.Add(bar);

            parent.Add(Root);

            void AddSourceOption(string name, string label, string description, int index)
            {
                var b = new Button(() => ChooseSource(index)) { name = name };
                b.AddToClassList("wizard-source-option");
                var t = new Label(label);
                t.AddToClassList("wizard-source-label");
                t.pickingMode = PickingMode.Ignore;
                var d = new Label(description);
                d.AddToClassList("muted");
                d.pickingMode = PickingMode.Ignore;
                b.Add(t);
                b.Add(d);
                _sourcePage.Add(b);
            }
        }

        private int CountdownSeconds => Countdowns[Mathf.Clamp(_countdown.index, 0, Countdowns.Length - 1)];

        /// <summary>Opens at source choice, or straight at the pose when tracking is already running.</summary>
        public void Open()
        {
            Root.style.display = DisplayStyle.Flex;
            Root.BringToFront();
            _armsMeasured = false;
            if (_session != null && _session.IsTracking)
            {
                _session.SuppressAutoCalibrate();
                GoTo(_session.TrackingMode == TrackingSourceMode.IPhoneOnly ? Step.Face : Step.Pose);
            }
            else GoTo(Step.Source);
        }

        public void Close()
        {
            if (!IsOpen) return;
            Current = Step.Closed;
            Root.style.display = DisplayStyle.None;
            _video.image = null;
            if (_openedPreview && _session != null) _session.PreviewOpen = false;
            _openedPreview = false;
        }

        private void Cancel()
        {
            bool tracking = _session != null && _session.IsTracking;
            Close();
            // Leaving without finishing: still give a quick neutral calibration so tracking isn't uncalibrated.
            if (tracking) _session.Calibrate();
        }

        public void ChooseSource(int index)
        {
            _setSourceIndex?.Invoke(index);
            var mode = StudioUIController.ModeFromSourceIndex(index);
            _session.StartTracking(mode);
            _session.SuppressAutoCalibrate();
            GoTo(mode == TrackingSourceMode.IPhoneOnly ? Step.Face : Step.Pose);
        }

        private void GoTo(Step step)
        {
            Current = step;
            _readyFor = 0f;
            _counting = false;
            _measureTime = -1f;
            _armSamples.Clear();
            _faceStarted = false;

            bool video = step == Step.Pose || step == Step.Face;
            _sourcePage.style.display = step == Step.Source ? DisplayStyle.Flex : DisplayStyle.None;
            _videoPage.style.display = video ? DisplayStyle.Flex : DisplayStyle.None;
            _chips.style.display = step == Step.Pose ? DisplayStyle.Flex : DisplayStyle.None;
            _auto.style.display = _countdown.style.display = step == Step.Pose || step == Step.Face ? DisplayStyle.Flex : DisplayStyle.None;
            _skip.style.display = video ? DisplayStyle.Flex : DisplayStyle.None;
            _primary.style.display = step == Step.Source ? DisplayStyle.None : DisplayStyle.Flex;
            _cancel.text = step == Step.Done ? "Close" : "Cancel";
            _cancel.style.display = step == Step.Done ? DisplayStyle.None : DisplayStyle.Flex;

            if (video && _session != null && !_session.PreviewOpen)
            {
                _session.PreviewOpen = true;
                _openedPreview = true;
            }
            if (_session?.Webcam != null) _session.Webcam.Overlay.Enabled = video || _session.Webcam.Overlay.Enabled;

            switch (step)
            {
                case Step.Source:
                    _title.text = "Calibration · 1 of 3";
                    _subtitle.text = "Where should tracking come from?";
                    _footer.text = "You can change this later in the Tracking card.";
                    break;
                case Step.Pose:
                    _title.text = "Calibration · 2 of 3";
                    _subtitle.text = "Raise both hands beside your face and match the figure. Keep your hands at about the height of your nose.";
                    _footer.text = "Sit so your upper body and both hands fit in the frame. Hold still until measuring finishes.";
                    _primary.text = "Start now";
                    break;
                case Step.Face:
                    _title.text = "Calibration · 3 of 3";
                    _subtitle.text = "Lower your hands, relax your face and look at the camera.";
                    _footer.text = "This becomes your neutral: resting eyes, closed mouth and straight head read as zero.";
                    _primary.text = "Start now";
                    break;
                case Step.Done:
                    _title.text = "Calibrated";
                    _subtitle.text = _armsMeasured
                        ? "All set. Your arm proportions and neutral face are saved for every avatar."
                        : "All set. Your neutral face is saved; arm proportions use defaults (elbows weren't clearly visible).";
                    _footer.text = "Re-run any time from the Tracking card. Later starts calibrate automatically for 3 seconds.";
                    _primary.text = "Done";
                    _session.WizardDone = true;
                    break;
            }
        }

        private void PrimaryClicked()
        {
            switch (Current)
            {
                case Step.Pose:
                    if (!_counting) { _counting = true; _readyFor = 0f; }
                    break;
                case Step.Face:
                    StartFace();
                    break;
                case Step.Done:
                    Close();
                    break;
            }
        }

        private void SkipStep()
        {
            if (Current == Step.Pose) GoTo(Step.Face);
            else if (Current == Step.Face) GoTo(Step.Done);
        }

        private void StartFace()
        {
            if (_faceStarted) return;
            _faceStarted = true;
            _session.Calibrate();
        }

        /// <summary>Called every frame by the UI controller.</summary>
        public void Tick(float dt)
        {
            if (!IsOpen || _session == null) return;
            MediaPipeTrackingSource cam = _session.Webcam;

            if (Current == Step.Pose || Current == Step.Face)
            {
                Texture tex = cam != null ? cam.PreviewTexture : null;
                bool hasVideo = tex != null && cam.HasVideo;
                _video.image = hasVideo ? tex : null;
                _video.uv = cam != null && cam.PreviewIsTopDown ? new Rect(0f, 1f, 1f, -1f) : new Rect(0f, 0f, 1f, 1f);
                _video.style.scale = new Scale(new Vector3(_session.MirrorTracking ? -1f : 1f, 1f, 1f));
                if (hasVideo) { _video.MarkDirtyRepaint(); _overlay.MarkDirtyRepaint(); }
            }

            if (Current == Step.Pose) TickPose(dt, cam);
            else if (Current == Step.Face) TickFace(dt);
        }

        private void TickPose(float dt, MediaPipeTrackingSource cam)
        {
            if (cam == null || !cam.IsRunning)
            {
                _hint.text = "Waiting for the camera…";
                _banner.text = string.Empty;
                return;
            }
            cam.Overlay.CopyTo(_snapshot);
            PoseCheck check = Evaluate(_snapshot, Time.realtimeSinceStartupAsDouble, StaleSeconds);
            LastCheck = check;
            SetChip("Head", check.Head);
            SetChip("Left hand", check.LeftHand);
            SetChip("Right hand", check.RightHand);
            SetChip("Pose", check.Pose);
            _hint.text = check.AllOk ? "Great, hold still" : check.Hint;

            if (_measureTime >= 0f)
            {
                _measureTime += dt;
                if (cam.Assembler.TryGetArmMeasure(out float sw, out float up, out float lo) && sw > 0.1f)
                {
                    _armSamples.Add(new Vector3(sw, up, lo));
                }
                _banner.text = "Measuring…";
                if (_measureTime >= MeasureSeconds) FinishPose();
                return;
            }

            if (check.AllOk && (_auto.value || _counting))
            {
                _counting = true;
                _readyFor += dt;
                int left = Mathf.CeilToInt(CountdownSeconds - _readyFor);
                _banner.text = left > 0 ? left.ToString() : string.Empty;
                if (_readyFor >= CountdownSeconds) _measureTime = 0f;
            }
            else
            {
                if (_readyFor > 0f) _readyFor = 0f;
                _banner.text = check.AllOk ? "Press Start now" : string.Empty;
            }
        }

        private void FinishPose()
        {
            _measureTime = -1f;
            if (_armSamples.Count >= 5)
            {
                float upper = 0f, lower = 0f;
                foreach (Vector3 s in _armSamples) { upper += s.y / s.x; lower += s.z / s.x; }
                _session.SetArmRatios(upper / _armSamples.Count, lower / _armSamples.Count);
                _armsMeasured = true;
            }
            GoTo(Step.Face);
        }

        private void TickFace(float dt)
        {
            if (!_faceStarted)
            {
                if (_auto.value && _session.IsReceivingTracking)
                {
                    _readyFor += dt;
                    int left = Mathf.CeilToInt(CountdownSeconds - _readyFor);
                    _banner.text = left > 0 ? left.ToString() : string.Empty;
                    if (_readyFor >= CountdownSeconds) StartFace();
                }
                else _banner.text = _session.IsReceivingTracking ? "Press Start now" : "Waiting for tracking…";
                return;
            }

            if (_session.IsCalibrating)
            {
                _banner.text = $"Hold still… {Mathf.RoundToInt(_session.CalibrationProgress * 100f)}%";
                return;
            }
            GoTo(Step.Done);
        }

        private void SetChip(string name, bool ok)
        {
            Label l = _chipLabels[name];
            l.text = $"{name} {(ok ? "✓" : "✗")}";
            l.EnableInClassList("is-ok", ok);
        }

        /// <summary>
        /// Checks the calibration pose from the detected image points (MediaPipe image space, upright, not mirrored):
        /// face found, both shoulders in view, and a hand on each side of the face with its middle knuckle near nose height.
        /// "Left hand" is the person's own left (on the right of the unmirrored image).
        /// </summary>
        public static PoseCheck Evaluate(TrackingOverlay.Snapshot s, double now, float stale)
        {
            var c = new PoseCheck();
            c.Head = now - s.FaceTime < stale && s.FaceCount > 0;
            bool poseFresh = now - s.PoseTime < stale && s.PoseCount >= 25;
            c.Pose = poseFresh && s.PoseVisibility[11] >= 0.5f && s.PoseVisibility[12] >= 0.5f;

            Vector2 nose = poseFresh ? s.Pose[0] : (s.FaceCount > 1 ? s.Face[1] : new Vector2(0.5f, 0.4f));
            float shoulderSpan = poseFresh ? Mathf.Abs(s.Pose[11].x - s.Pose[12].x) : 0.25f;
            float band = Mathf.Max(0.08f, shoulderSpan * 0.6f);
            bool handsFresh = now - s.HandTime < stale;
            bool leftSeen = false, rightSeen = false;
            for (int h = 0; handsFresh && h < s.HandCount; h++)
            {
                Vector2 knuckle = s.Hands[h][9];
                bool personLeft = knuckle.x > nose.x;
                bool atNose = Mathf.Abs(knuckle.y - nose.y) < band && Mathf.Abs(knuckle.x - nose.x) > shoulderSpan * 0.2f;
                if (personLeft) { leftSeen = true; c.LeftHand |= atNose; }
                else { rightSeen = true; c.RightHand |= atNose; }
            }

            if (!c.Head) c.Hint = "Face the camera so your face is detected";
            else if (!c.Pose) c.Hint = "Move back a little so both shoulders are in view";
            else if (!leftSeen) c.Hint = "Left hand is not detected";
            else if (!rightSeen) c.Hint = "Right hand is not detected";
            else if (!c.LeftHand || !c.RightHand) c.Hint = "Bring both hands to about nose height, beside your face";
            else c.Hint = string.Empty;
            return c;
        }

        // ---- Drawing -------------------------------------------------------------------------------

        private void DrawOverlay(MeshGenerationContext ctx)
        {
            if (Current != Step.Pose) return;
            Rect box = _overlay.contentRect;
            MediaPipeTrackingSource cam = _session?.Webcam;
            Texture tex = cam?.PreviewTexture;
            Rect r = tex != null && tex.height > 0 ? CameraPreviewWindow.FitRect(box, tex.width / (float)tex.height) : box;
            Painter2D p = ctx.painter2D;
            Vector2 P(float x, float y) => new Vector2(r.x + x * r.width, r.y + y * r.height);

            // Target figure (display space, already as the user sees it).
            var ghost = new Color(1f, 1f, 1f, 0.35f);
            p.fillColor = ghost;
            p.strokeColor = ghost;
            p.lineWidth = Mathf.Max(6f, r.width * 0.03f);
            p.BeginPath(); p.Arc(P(0.5f, 0.36f), r.height * 0.13f, 0f, 360f); p.Fill();
            p.BeginPath(); p.MoveTo(P(0.33f, 0.72f)); p.LineTo(P(0.67f, 0.72f)); p.Stroke();
            p.BeginPath(); p.MoveTo(P(0.33f, 0.72f)); p.LineTo(P(0.28f, 0.95f)); p.LineTo(P(0.27f, 0.42f)); p.Stroke();
            p.BeginPath(); p.MoveTo(P(0.67f, 0.72f)); p.LineTo(P(0.72f, 0.95f)); p.LineTo(P(0.73f, 0.42f)); p.Stroke();
            p.BeginPath(); p.Arc(P(0.27f, 0.36f), r.height * 0.07f, 0f, 360f); p.Fill();
            p.BeginPath(); p.Arc(P(0.73f, 0.36f), r.height * 0.07f, 0f, 360f); p.Fill();

            // Detected hands.
            if (cam != null && cam.IsRunning)
            {
                bool mirror = _session.MirrorTracking;
                p.fillColor = new Color(1f, 0.75f, 0.2f, 0.95f);
                for (int h = 0; h < _snapshot.HandCount; h++)
                {
                    for (int i = 0; i < TrackingOverlay.HandPoints; i += 4)
                    {
                        Vector2 q = CameraPreviewWindow.ToPanel(_snapshot.Hands[h][i], r, mirror);
                        p.BeginPath(); p.Arc(q, 3f, 0f, 360f); p.Fill();
                    }
                }
            }
        }
    }
}
