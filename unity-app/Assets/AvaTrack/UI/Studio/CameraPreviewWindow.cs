using System;
using System.Collections.Generic;
using AvaTrack.Tracking.MediaPipe;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Floating, draggable and resizable camera preview with an optional overlay of what MediaPipe detects.
    /// Lives in the UI panel only, so it never reaches OBS or PNG output. Draws only while open.
    /// </summary>
    public sealed class CameraPreviewWindow
    {
        private const string RectPref = "AvaTrack.PreviewRect";
        private const string OverlayPref = "AvaTrack.PreviewOverlay";
        private const float MinWidth = 360f;
        private const float MinHeight = 330f;
        private static readonly Rect DefaultRect = new Rect(24f, 24f, 560f, 500f);
        private const float StaleSeconds = 0.5f;

        // Upper-body skeleton (MediaPipe pose indices).
        private static readonly int[,] PoseBones =
        {
            { 11, 12 }, { 11, 13 }, { 13, 15 }, { 12, 14 }, { 14, 16 }, { 11, 23 }, { 12, 24 }, { 23, 24 },
            { 15, 17 }, { 15, 19 }, { 15, 21 }, { 16, 18 }, { 16, 20 }, { 16, 22 }, { 0, 2 }, { 0, 5 }, { 9, 10 },
        };

        private static readonly int[,] HandBones =
        {
            { 0, 1 }, { 1, 2 }, { 2, 3 }, { 3, 4 }, { 0, 5 }, { 5, 6 }, { 6, 7 }, { 7, 8 }, { 5, 9 }, { 9, 10 },
            { 10, 11 }, { 11, 12 }, { 9, 13 }, { 13, 14 }, { 14, 15 }, { 15, 16 }, { 13, 17 }, { 0, 17 },
            { 17, 18 }, { 18, 19 }, { 19, 20 },
        };

        private static readonly Color FaceColor = new Color(0.35f, 0.85f, 1f, 0.8f);
        private static readonly Color PoseColor = new Color(0.3f, 1f, 0.45f, 0.95f);
        private static readonly Color HandColor = new Color(1f, 0.75f, 0.2f, 0.95f);

        private readonly StudioSession _session;
        private readonly VisualElement _parent;
        private readonly TrackingOverlay.Snapshot _snapshot = new TrackingOverlay.Snapshot();

        public VisualElement Root { get; }
        public DropdownField DeviceDropdown { get; }
        public Toggle OverlayToggle { get; }
        public Label StatusLabel { get; }

        private readonly VisualElement _frame;
        private readonly Image _video;
        private readonly VisualElement _overlay;
        private readonly Label _placeholder;

        private bool _dragging, _resizing;
        private Vector2 _pointerStart;
        private Rect _rectStart;
        private float _rateClock;
        private Vector3Int _rates;
        private int _frames;
        private float _cameraFps;

        public bool IsOpen { get; private set; }

        /// <summary>Raised when the user picks a camera in the window header.</summary>
        public event Action<string> DevicePicked;

        public CameraPreviewWindow(VisualElement parent, StudioSession session)
        {
            _parent = parent;
            _session = session;

            Root = new VisualElement { name = "camera-preview" };
            Root.AddToClassList("surface");
            Root.AddToClassList("preview-window");
            Root.style.position = Position.Absolute;
            Root.style.display = DisplayStyle.None;

            var header = new VisualElement { name = "camera-preview-header" };
            header.AddToClassList("preview-header");
            var title = new Label("Camera preview");
            title.AddToClassList("card-title");
            title.pickingMode = PickingMode.Ignore;
            header.Add(title);

            var close = new Button(Close) { name = "camera-preview-close", tooltip = "Close preview" };
            close.AddToClassList("close-btn");
            var closeIcon = new VisualElement { pickingMode = PickingMode.Ignore };
            closeIcon.AddToClassList("icon");
            closeIcon.AddToClassList("icon-close");
            close.Add(closeIcon);
            header.Add(close);
            Root.Add(header);

            var controls = new VisualElement();
            controls.AddToClassList("preview-controls");
            DeviceDropdown = new DropdownField { name = "camera-preview-device" };
            DeviceDropdown.AddToClassList("preview-device");
            DeviceDropdown.RegisterValueChangedCallback(e =>
            {
                if (DeviceDropdown.index >= 0) DevicePicked?.Invoke(e.newValue);
            });
            controls.Add(DeviceDropdown);
            OverlayToggle = new Toggle("Overlay") { name = "camera-preview-overlay" };
            OverlayToggle.SetValueWithoutNotify(PlayerPrefs.GetInt(OverlayPref, 1) == 1);
            OverlayToggle.RegisterValueChangedCallback(e =>
            {
                PlayerPrefs.SetInt(OverlayPref, e.newValue ? 1 : 0);
                if (_session != null) _session.OverlayEnabled = e.newValue;
                _overlay.MarkDirtyRepaint();
            });
            controls.Add(OverlayToggle);
            Root.Add(controls);

            _frame = new VisualElement { name = "camera-preview-frame" };
            _frame.AddToClassList("preview-frame");
            _video = new Image { name = "camera-preview-video", scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            _video.style.position = Position.Absolute;
            _video.style.left = _video.style.top = _video.style.right = _video.style.bottom = 0;
            _frame.Add(_video);
            _overlay = new VisualElement { name = "camera-preview-overlay-layer", pickingMode = PickingMode.Ignore };
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = _overlay.style.top = _overlay.style.right = _overlay.style.bottom = 0;
            _overlay.generateVisualContent += DrawOverlay;
            _frame.Add(_overlay);
            _placeholder = new Label("Camera is off") { name = "camera-preview-placeholder", pickingMode = PickingMode.Ignore };
            _placeholder.AddToClassList("preview-placeholder");
            _frame.Add(_placeholder);
            Root.Add(_frame);

            StatusLabel = new Label { name = "camera-preview-status" };
            StatusLabel.AddToClassList("muted");
            StatusLabel.AddToClassList("preview-status");
            Root.Add(StatusLabel);

            var grip = new VisualElement { name = "camera-preview-resize", tooltip = "Drag to resize" };
            grip.AddToClassList("preview-resize");
            Root.Add(grip);

            header.RegisterCallback<PointerDownEvent>(e => BeginPointer(e, header, resize: false));
            header.RegisterCallback<PointerMoveEvent>(e => MovePointer(e));
            header.RegisterCallback<PointerUpEvent>(e => EndPointer(e, header));
            grip.RegisterCallback<PointerDownEvent>(e => BeginPointer(e, grip, resize: true));
            grip.RegisterCallback<PointerMoveEvent>(e => MovePointer(e));
            grip.RegisterCallback<PointerUpEvent>(e => EndPointer(e, grip));

            ApplyRect(LoadRect());
            parent.Add(Root);
        }

        public bool OverlayOn => OverlayToggle.value;

        /// <summary>True when the preview sits inside the side panel instead of floating.</summary>
        public bool IsDocked { get; private set; }

        /// <summary>Puts the preview inside <paramref name="host"/> (the side panel): no dragging or resizing.</summary>
        public void Dock(VisualElement host)
        {
            IsDocked = true;
            Root.RemoveFromHierarchy();
            host.Add(Root);
            Root.AddToClassList("is-docked");
            Root.style.position = Position.Relative;
            Root.style.left = Root.style.top = StyleKeyword.Auto;
            Root.style.width = StyleKeyword.Auto;
            Root.style.height = StyleKeyword.Auto;
            Root.Q("camera-preview-resize").style.display = DisplayStyle.None;
            // The panel's "Show camera preview" switch opens and closes it; no title or close button needed.
            Root.Q("camera-preview-header").style.display = DisplayStyle.None;
        }

        public void Open()
        {
            if (IsOpen) return;
            IsOpen = true;
            Root.style.display = DisplayStyle.Flex;
            if (!IsDocked)
            {
                Root.BringToFront();
                ApplyRect(ClampRect(CurrentRect));
            }
            if (_session != null)
            {
                _session.OverlayEnabled = OverlayOn;
                _session.PreviewOpen = true;
            }
            _rateClock = 0f;
            _session?.Webcam?.Overlay.TakeResultCounts();
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            Root.style.display = DisplayStyle.None;
            _video.image = null;
            if (_session != null) _session.PreviewOpen = false;
        }

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        /// <summary>Hides the window without closing it (start menu, zen mode).</summary>
        public void SetSuppressed(bool suppressed)
        {
            Root.style.display = IsOpen && !suppressed ? DisplayStyle.Flex : DisplayStyle.None;
        }

        public void SetDevices(IList<string> names, string active)
        {
            var list = new List<string>(names);
            if (list.Count == 0) list.Add("No camera found");
            if (!ListEquals(DeviceDropdown.choices, list)) DeviceDropdown.choices = list;
            int index = Mathf.Max(0, list.IndexOf(active));
            if (DeviceDropdown.index != index) DeviceDropdown.SetValueWithoutNotify(list[index]);
            DeviceDropdown.SetEnabled(names.Count > 0);
        }

        /// <summary>Called every frame by the UI controller while the studio is up.</summary>
        public void Tick(float dt)
        {
            if (!IsOpen || _session == null) return;
            MediaPipeTrackingSource cam = _session.Webcam;
            Texture tex = cam != null ? cam.PreviewTexture : null;
            bool hasVideo = tex != null && cam.HasVideo;

            if (_video.image != tex) _video.image = hasVideo ? tex : null;
            // Native frames are uploaded top-down; flip them back with the UVs.
            _video.uv = cam != null && cam.PreviewIsTopDown ? new Rect(0f, 1f, 1f, -1f) : new Rect(0f, 0f, 1f, 1f);
            bool mirror = _session.MirrorTracking;
            _video.style.scale = new Scale(new Vector3(mirror ? -1f : 1f, 1f, 1f));
            _placeholder.text = cam == null ? "No webcam source" : tex == null ? "No camera found" : "Starting camera…";
            _placeholder.style.display = hasVideo ? DisplayStyle.None : DisplayStyle.Flex;
            if (hasVideo)
            {
                if (tex is WebCamTexture wct && wct.didUpdateThisFrame) _frames++;
                _video.MarkDirtyRepaint();
                _overlay.MarkDirtyRepaint();
            }

            _rateClock += dt;
            if (_rateClock >= 1f)
            {
                _cameraFps = _frames / _rateClock;
                _rates = cam != null ? cam.Overlay.TakeResultCounts() : Vector3Int.zero;
                _rates = new Vector3Int(Mathf.RoundToInt(_rates.x / _rateClock), Mathf.RoundToInt(_rates.y / _rateClock),
                    Mathf.RoundToInt(_rates.z / _rateClock));
                _frames = 0;
                _rateClock = 0f;
            }

            StatusLabel.text = BuildStatus(cam, tex, hasVideo);
        }

        private string BuildStatus(MediaPipeTrackingSource cam, Texture tex, bool hasVideo)
        {
            if (!hasVideo) return string.Empty;
            float camFps = cam.IsRunning || cam.PreviewIsTopDown ? cam.CameraFps : _cameraFps;
            string backend = cam.CaptureBackend.Replace("Media Foundation ", string.Empty).Replace("Unity ", string.Empty);
            string video = $"{backend} · camera {camFps:F0} fps";
            if (!cam.IsRunning) return video + " · tracking off";
            double now = Time.realtimeSinceStartupAsDouble;
            string Mark(bool ok) => ok ? "✓" : "–";
            bool face = now - cam.LastFaceSampleTime < StaleSeconds;
            bool body = now - cam.LastBodySampleTime < StaleSeconds;
            return $"Face {Mark(face)}   Body {Mark(body)}   Left hand {Mark(cam.LeftHandTracked)}   Right hand {Mark(cam.RightHandTracked)}\n"
                   + $"{video} · tracking {_rates.x}/s";
        }

        // ---- Overlay -----------------------------------------------------------------------------

        /// <summary>Where a texture of the given aspect lands inside a box when scaled to fit.</summary>
        public static Rect FitRect(Rect box, float aspect)
        {
            if (aspect <= 0f || box.width <= 0f || box.height <= 0f) return box;
            float w = box.width, h = w / aspect;
            if (h > box.height)
            {
                h = box.height;
                w = h * aspect;
            }
            return new Rect(box.x + (box.width - w) * 0.5f, box.y + (box.height - h) * 0.5f, w, h);
        }

        /// <summary>
        /// Maps a MediaPipe image point onto the preview. Frames reach MediaPipe upright (top row first),
        /// so y runs down the picture; mirroring flips x like the video.
        /// </summary>
        public static Vector2 ToPanel(Vector2 point, Rect content, bool mirror)
        {
            float x = mirror ? 1f - point.x : point.x;
            float y = point.y;
            return new Vector2(content.x + x * content.width, content.y + y * content.height);
        }

        private void DrawOverlay(MeshGenerationContext ctx)
        {
            if (!IsOpen || !OverlayOn || _session == null) return;
            MediaPipeTrackingSource cam = _session.Webcam;
            Texture tex = cam != null ? cam.PreviewTexture : null;
            if (tex == null || !cam.HasVideo || !cam.IsRunning) return;

            cam.Overlay.CopyTo(_snapshot);
            Rect content = FitRect(_overlay.contentRect, tex.width / (float)tex.height);
            bool mirror = _session.MirrorTracking;
            double now = Time.realtimeSinceStartupAsDouble;
            Painter2D p = ctx.painter2D;

            if (now - _snapshot.FaceTime < StaleSeconds && _snapshot.FaceCount > 0)
            {
                p.fillColor = FaceColor;
                for (int i = 0; i < _snapshot.FaceCount; i += 3) Dot(p, ToPanel(_snapshot.Face[i], content, mirror), 1.2f);
            }

            if (now - _snapshot.PoseTime < StaleSeconds && _snapshot.PoseCount >= 25)
            {
                p.strokeColor = PoseColor;
                p.lineWidth = 3f;
                for (int b = 0; b < PoseBones.GetLength(0); b++)
                {
                    int a = PoseBones[b, 0], c = PoseBones[b, 1];
                    if (_snapshot.PoseVisibility[a] < 0.5f || _snapshot.PoseVisibility[c] < 0.5f) continue;
                    Line(p, ToPanel(_snapshot.Pose[a], content, mirror), ToPanel(_snapshot.Pose[c], content, mirror));
                }
                p.fillColor = PoseColor;
                for (int i = 0; i < 25; i++)
                {
                    if (_snapshot.PoseVisibility[i] >= 0.5f) Dot(p, ToPanel(_snapshot.Pose[i], content, mirror), 3.5f);
                }
            }

            if (now - _snapshot.HandTime < StaleSeconds)
            {
                p.strokeColor = HandColor;
                p.fillColor = HandColor;
                p.lineWidth = 2f;
                for (int h = 0; h < _snapshot.HandCount; h++)
                {
                    Vector2[] hand = _snapshot.Hands[h];
                    for (int b = 0; b < HandBones.GetLength(0); b++)
                    {
                        Line(p, ToPanel(hand[HandBones[b, 0]], content, mirror), ToPanel(hand[HandBones[b, 1]], content, mirror));
                    }
                    for (int i = 0; i < TrackingOverlay.HandPoints; i++) Dot(p, ToPanel(hand[i], content, mirror), 2.5f);
                }
            }
        }

        private static void Line(Painter2D p, Vector2 a, Vector2 b)
        {
            p.BeginPath();
            p.MoveTo(a);
            p.LineTo(b);
            p.Stroke();
        }

        private static void Dot(Painter2D p, Vector2 c, float r)
        {
            p.BeginPath();
            p.Arc(c, r, 0f, 360f);
            p.Fill();
        }

        // ---- Move / resize ------------------------------------------------------------------------

        // Kept here rather than read back from layout: a hidden window has no resolved size.
        private Rect _rect;
        private Rect CurrentRect => _rect;

        private void BeginPointer(PointerDownEvent e, VisualElement target, bool resize)
        {
            if (e.button != 0 || e.target is Button || (e.target as VisualElement)?.GetFirstAncestorOfType<Button>() != null) return;
            _dragging = !resize;
            _resizing = resize;
            _pointerStart = e.position;
            _rectStart = CurrentRect;
            target.CapturePointer(e.pointerId);
            Root.BringToFront();
            e.StopPropagation();
        }

        private void MovePointer(PointerMoveEvent e)
        {
            if ((!_dragging && !_resizing) || IsDocked) return;
            Vector2 delta = (Vector2)e.position - _pointerStart;
            Rect r = _rectStart;
            if (_dragging) r.position += delta;
            else r.size += delta;
            ApplyRect(ClampRect(r));
            e.StopPropagation();
        }

        private void EndPointer(PointerUpEvent e, VisualElement target)
        {
            if (!_dragging && !_resizing) return;
            _dragging = _resizing = false;
            target.ReleasePointer(e.pointerId);
            SaveRect(CurrentRect);
            e.StopPropagation();
        }

        private Rect ClampRect(Rect r)
        {
            r.width = Mathf.Max(MinWidth, r.width);
            r.height = Mathf.Max(MinHeight, r.height);
            Rect bounds = _parent.contentRect;
            if (bounds.width > 0f && bounds.height > 0f)
            {
                r.width = Mathf.Min(r.width, bounds.width);
                r.height = Mathf.Min(r.height, bounds.height);
                r.x = Mathf.Clamp(r.x, 0f, bounds.width - r.width);
                r.y = Mathf.Clamp(r.y, 0f, bounds.height - r.height);
            }
            return r;
        }

        private void ApplyRect(Rect r)
        {
            _rect = r;
            Root.style.left = r.x;
            Root.style.top = r.y;
            Root.style.width = r.width;
            Root.style.height = r.height;
        }

        private static Rect LoadRect()
        {
            string[] parts = PlayerPrefs.GetString(RectPref, string.Empty).Split(',');
            if (parts.Length == 4
                && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)
                && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y)
                && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float w)
                && float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float h))
            {
                return new Rect(x, y, Mathf.Max(w, MinWidth), Mathf.Max(h, MinHeight));
            }
            return DefaultRect;
        }

        public static void SaveRect(Rect r)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            PlayerPrefs.SetString(RectPref, $"{r.x.ToString(c)},{r.y.ToString(c)},{r.width.ToString(c)},{r.height.ToString(c)}");
            PlayerPrefs.Save();
        }

        public static void ClearSavedRect() => PlayerPrefs.DeleteKey(RectPref);

        private static bool ListEquals(List<string> a, List<string> b)
        {
            if (a == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
