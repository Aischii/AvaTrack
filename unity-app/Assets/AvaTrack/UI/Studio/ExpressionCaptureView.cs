using AvaTrack.Tracking.Calibration;
using AvaTrack.Tracking.MediaPipe;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvaTrack.UI.Studio
{
    /// <summary>Overlay for the guided expression capture: live camera, pose name and hint, countdown, progress.</summary>
    public sealed class ExpressionCaptureView
    {
        private readonly StudioSession _session;
        public VisualElement Root { get; }
        private readonly Label _title, _hint, _banner, _progress;
        private readonly Image _video;
        private bool _openedPreview;

        public bool IsOpen => Root.style.display == DisplayStyle.Flex;

        public ExpressionCaptureView(VisualElement parent, StudioSession session)
        {
            _session = session;
            Root = new VisualElement { name = "expression-capture" };
            Root.AddToClassList("wizard-backdrop");
            Root.style.display = DisplayStyle.None;
            var card = new VisualElement();
            card.AddToClassList("surface");
            card.AddToClassList("wizard-card");
            Root.Add(card);
            _title = new Label { name = "capture-title" };
            _title.AddToClassList("wizard-title");
            card.Add(_title);
            _hint = new Label { name = "capture-hint" };
            _hint.AddToClassList("wizard-subtitle");
            card.Add(_hint);
            var frame = new VisualElement();
            frame.AddToClassList("wizard-frame");
            _video = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            _video.style.position = Position.Absolute;
            _video.style.left = _video.style.top = _video.style.right = _video.style.bottom = 0;
            frame.Add(_video);
            _banner = new Label { name = "capture-banner", pickingMode = PickingMode.Ignore };
            _banner.AddToClassList("wizard-banner");
            frame.Add(_banner);
            card.Add(frame);
            _progress = new Label { name = "capture-progress" };
            _progress.AddToClassList("wizard-footer");
            card.Add(_progress);
            var bar = new VisualElement();
            bar.AddToClassList("wizard-bar");
            var spacer = new VisualElement();
            spacer.style.flexGrow = 1;
            bar.Add(spacer);
            var cancel = new Button(Cancel) { name = "capture-cancel", text = "Cancel" };
            cancel.AddToClassList("secondary");
            bar.Add(cancel);
            card.Add(bar);
            parent.Add(Root);
        }

        public void Open()
        {
            if (_session == null || !_session.StartExpressionCapture()) return;
            Root.style.display = DisplayStyle.Flex;
            Root.BringToFront();
            if (!_session.PreviewOpen) { _session.PreviewOpen = true; _openedPreview = true; }
        }

        public void Cancel()
        {
            _session?.CancelExpressionCapture();
            Close();
        }

        private void Close()
        {
            Root.style.display = DisplayStyle.None;
            _video.image = null;
            if (_openedPreview && _session != null) _session.PreviewOpen = false;
            _openedPreview = false;
        }

        public void Tick()
        {
            if (!IsOpen || _session == null) return;
            ExpressionCapture run = _session.ExpressionCaptureRun;
            if (run == null || !run.IsRunning) { Close(); return; }

            ExpressionCapture.Pose pose = run.CurrentPose;
            _title.text = $"{pose.Name}";
            _hint.text = pose.Hint;
            int secs = Mathf.CeilToInt(run.SecondsLeft);
            _banner.text = run.IsRecording ? $"Hold… {secs}" : secs.ToString();
            _progress.text = $"Expression {run.PoseIndex + 1} of {ExpressionCapture.Poses.Length}" + (run.IsRecording ? " · recording" : " · get ready");

            MediaPipeTrackingSource cam = _session.Webcam;
            Texture tex = cam != null ? cam.PreviewTexture : null;
            bool hasVideo = tex != null && cam.HasVideo;
            _video.image = hasVideo ? tex : null;
            _video.uv = cam != null && cam.PreviewIsTopDown ? new Rect(0f, 1f, 1f, -1f) : new Rect(0f, 0f, 1f, 1f);
            _video.style.scale = new Scale(new Vector3(_session.MirrorTracking ? -1f : 1f, 1f, 1f));
            if (hasVideo) _video.MarkDirtyRepaint();
        }
    }
}
