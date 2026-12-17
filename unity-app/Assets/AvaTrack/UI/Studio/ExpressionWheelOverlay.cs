using System;
using System.Collections.Generic;
using AvaTrack.Core.Avatars;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Toggle-open VRChat-style 8-slice Expression Radial Wheel + bottom Hand Gesture Strip (docs/02 §2.3).
    /// Drawn with UI Toolkit <see cref="Painter2D"/> using the active theme's surface, accent, and border tokens.
    /// </summary>
    public sealed class ExpressionWheelOverlay
    {
        public const int SlicesPerPage = 8;

        private static readonly (HandGesture gesture, string label, int key)[] GestureButtons =
        {
            (HandGesture.Neutral, "Neutral", 1),
            (HandGesture.Fist, "Fist", 2),
            (HandGesture.Open, "Open", 3),
            (HandGesture.Point, "Point", 4),
            (HandGesture.Victory, "Peace", 5),
            (HandGesture.RockNRoll, "Rock", 6),
            (HandGesture.FingerGun, "Gun", 7),
            (HandGesture.ThumbsUp, "Thumb", 8),
        };

        private enum HandTarget { Both = 0, Left = 1, Right = 2 }

        private readonly VisualElement _studioRoot;
        private readonly StudioSession _session;
        private readonly VisualElement _backdrop;
        private readonly VisualElement _ringCanvas;
        private readonly VisualElement _sliceLabelsHost;
        private readonly Label[] _sliceLabels = new Label[SlicesPerPage];
        private readonly Button _centerResetBtn;
        private readonly Label _pageLabel;
        private readonly Button _prevPageBtn;
        private readonly Button _nextPageBtn;
        private readonly Dictionary<string, Button> _categoryButtons = new Dictionary<string, Button>();
        private readonly Dictionary<HandTarget, Button> _handTargetButtons = new Dictionary<HandTarget, Button>();
        private readonly List<Button> _gestureButtons = new List<Button>();
        private readonly List<AvatarExpressionItem> _filtered = new List<AvatarExpressionItem>();

        private string _category = "All";
        private int _page;
        private int _hoveredSlice = -1;
        private HandTarget _handTarget = HandTarget.Both;

        public bool IsOpen { get; private set; }
        public VisualElement Root => _backdrop;
        public string Category => _category;
        public int Page => _page;
        public int SliceCount => Mathf.Min(SlicesPerPage, Mathf.Max(0, _filtered.Count - _page * SlicesPerPage));

        public ExpressionWheelOverlay(VisualElement studioRoot, StudioSession session)
        {
            _studioRoot = studioRoot;
            _session = session;

            _backdrop = new VisualElement { name = "expression-wheel-overlay", pickingMode = PickingMode.Position };
            _backdrop.AddToClassList("wheel-overlay");
            _backdrop.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.target == _backdrop) Close();
            });

            var container = new VisualElement { name = "wheel-container", pickingMode = PickingMode.Ignore };
            container.AddToClassList("wheel-container");

            // Category pills + paging header
            var header = new VisualElement { name = "wheel-header" };
            header.AddToClassList("wheel-header");
            header.AddToClassList("surface");

            foreach (string cat in new[] { "All", "Expressions", "Costumes" })
            {
                string captured = cat;
                var catBtn = new Button(() => SelectCategory(captured)) { name = "wheel-cat-" + cat.ToLowerInvariant(), text = cat };
                catBtn.AddToClassList("wheel-pill");
                _categoryButtons[cat] = catBtn;
                header.Add(catBtn);
            }

            _prevPageBtn = new Button(PrevPage) { name = "wheel-prev-page", text = "<", tooltip = "Previous page" };
            _prevPageBtn.AddToClassList("secondary");
            _prevPageBtn.AddToClassList("wheel-page-btn");
            _pageLabel = new Label("1 / 1") { name = "wheel-page-label" };
            _pageLabel.AddToClassList("muted");
            _nextPageBtn = new Button(NextPage) { name = "wheel-next-page", text = ">", tooltip = "Next page" };
            _nextPageBtn.AddToClassList("secondary");
            _nextPageBtn.AddToClassList("wheel-page-btn");

            var closeBtn = new Button(Close) { name = "wheel-close-btn", text = "×", tooltip = "Close (Tab / Esc)" };
            closeBtn.AddToClassList("secondary");
            closeBtn.AddToClassList("wheel-page-btn");

            header.Add(_prevPageBtn);
            header.Add(_pageLabel);
            header.Add(_nextPageBtn);
            header.Add(closeBtn);
            container.Add(header);

            // 8-slice radial ring
            var ringWrap = new VisualElement { name = "wheel-ring-wrap" };
            ringWrap.AddToClassList("wheel-ring-wrap");

            _ringCanvas = new VisualElement { name = "wheel-ring-canvas" };
            _ringCanvas.AddToClassList("wheel-ring-canvas");
            _ringCanvas.generateVisualContent += DrawWheel;
            _ringCanvas.RegisterCallback<PointerMoveEvent>(OnRingPointerMove);
            _ringCanvas.RegisterCallback<PointerLeaveEvent>(_ => SetHovered(-1));
            _ringCanvas.RegisterCallback<PointerDownEvent>(OnRingPointerDown);
            ringWrap.Add(_ringCanvas);

            _sliceLabelsHost = new VisualElement { pickingMode = PickingMode.Ignore };
            _sliceLabelsHost.AddToClassList("wheel-labels-host");
            for (int i = 0; i < SlicesPerPage; i++)
            {
                var lbl = new Label(string.Empty) { name = $"wheel-slice-label-{i}", pickingMode = PickingMode.Ignore };
                lbl.AddToClassList("wheel-slice-label");
                _sliceLabels[i] = lbl;
                _sliceLabelsHost.Add(lbl);
            }
            ringWrap.Add(_sliceLabelsHost);

            _centerResetBtn = new Button(ResetAll) { name = "wheel-reset-btn", text = "Reset All", tooltip = "Clear active expressions and hand gestures" };
            _centerResetBtn.AddToClassList("wheel-center-btn");
            ringWrap.Add(_centerResetBtn);

            container.Add(ringWrap);

            // Bottom Hand Gesture Strip (1-8)
            var strip = new VisualElement { name = "gesture-strip" };
            strip.AddToClassList("gesture-strip");
            strip.AddToClassList("surface");

            var targetGroup = new VisualElement { name = "gesture-target-group" };
            targetGroup.AddToClassList("segmented");
            foreach (HandTarget ht in Enum.GetValues(typeof(HandTarget)))
            {
                HandTarget captured = ht;
                var tb = new Button(() => SetHandTarget(captured))
                {
                    name = "gesture-target-" + ht.ToString().ToLowerInvariant(),
                    text = ht.ToString()
                };
                tb.AddToClassList("seg");
                _handTargetButtons[ht] = tb;
                targetGroup.Add(tb);
            }
            strip.Add(targetGroup);

            var btnRow = new VisualElement { name = "gesture-buttons" };
            btnRow.AddToClassList("gesture-buttons");
            for (int i = 0; i < GestureButtons.Length; i++)
            {
                var (gesture, label, key) = GestureButtons[i];
                HandGesture capturedGesture = gesture;
                var gb = new Button(() => TriggerGesture(capturedGesture))
                {
                    name = $"gesture-btn-{key}",
                    text = $"{key} · {label}",
                    tooltip = $"Set hand gesture: {label} (Key {key})"
                };
                gb.AddToClassList("secondary");
                gb.AddToClassList("gesture-btn");
                _gestureButtons.Add(gb);
                btnRow.Add(gb);
            }

            var clearGestures = new Button(() => { _session?.ClearHandGestures(); Refresh(); })
            {
                name = "gesture-clear-btn",
                text = "Auto",
                tooltip = "Return hands to live tracking"
            };
            clearGestures.AddToClassList("secondary");
            clearGestures.AddToClassList("gesture-btn");
            btnRow.Add(clearGestures);

            strip.Add(btnRow);
            container.Add(strip);

            _backdrop.Add(container);
            _studioRoot.Add(_backdrop);
            Close();
        }

        public void Open()
        {
            if (IsOpen) return;
            IsOpen = true;
            _backdrop.style.display = DisplayStyle.Flex;
            _studioRoot.EnableInClassList("is-wheel-open", true);
            Refresh();
        }

        public void Close()
        {
            IsOpen = false;
            _hoveredSlice = -1;
            _backdrop.style.display = DisplayStyle.None;
            _studioRoot.EnableInClassList("is-wheel-open", false);
        }

        public void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }

        public void SelectCategory(string category)
        {
            _category = string.IsNullOrEmpty(category) ? "All" : category;
            _page = 0;
            Refresh();
        }

        public void NextPage()
        {
            int pages = TotalPages();
            if (pages <= 1) return;
            _page = (_page + 1) % pages;
            Refresh();
        }

        public void PrevPage()
        {
            int pages = TotalPages();
            if (pages <= 1) return;
            _page = (_page - 1 + pages) % pages;
            Refresh();
        }

        public bool HandleNumberKey(int digit1To8)
        {
            if (!IsOpen || digit1To8 < 1 || digit1To8 > GestureButtons.Length) return false;
            TriggerGesture(GestureButtons[digit1To8 - 1].gesture);
            return true;
        }

        public bool TriggerSlice(int sliceIndex)
        {
            if (_session == null || !_session.HasAvatar) return false;
            int itemIdx = _page * SlicesPerPage + sliceIndex;
            if (itemIdx < 0 || itemIdx >= _filtered.Count) return false;

            AvatarExpressionItem item = _filtered[itemIdx];
            bool nextActive = !_session.IsExpressionActive(item.Id);
            _session.SetExpression(item.Id, nextActive ? 1f : 0f, nextActive);
            Refresh();
            return true;
        }

        public void ResetAll()
        {
            _session?.ClearAllExpressions();
            Refresh();
        }

        public void Refresh()
        {
            RebuildFiltered();

            foreach (var kv in _categoryButtons)
            {
                kv.Value.EnableInClassList("is-selected", kv.Key == _category);
            }

            foreach (var kv in _handTargetButtons)
            {
                kv.Value.EnableInClassList("is-selected", kv.Key == _handTarget);
            }

            int pages = TotalPages();
            _page = Mathf.Clamp(_page, 0, Mathf.Max(0, pages - 1));
            _pageLabel.text = $"{_page + 1} / {Mathf.Max(1, pages)}";
            _prevPageBtn.SetEnabled(pages > 1);
            _nextPageBtn.SetEnabled(pages > 1);

            for (int i = 0; i < SlicesPerPage; i++)
            {
                int itemIdx = _page * SlicesPerPage + i;
                Label lbl = _sliceLabels[i];
                if (itemIdx < _filtered.Count)
                {
                    AvatarExpressionItem item = _filtered[itemIdx];
                    bool active = _session != null && _session.IsExpressionActive(item.Id);
                    lbl.text = string.IsNullOrEmpty(item.DisplayName) ? item.Id : item.DisplayName;
                    lbl.style.display = DisplayStyle.Flex;
                    lbl.EnableInClassList("is-active", active);

                    float midAngle = (-90f + i * 45f) * Mathf.Deg2Rad;
                    float labelRadius = 112f;
                    float cx = 180f + Mathf.Cos(midAngle) * labelRadius;
                    float cy = 180f + Mathf.Sin(midAngle) * labelRadius;
                    lbl.style.left = cx - 44f;
                    lbl.style.top = cy - 14f;
                }
                else
                {
                    lbl.style.display = DisplayStyle.None;
                }
            }

            for (int i = 0; i < _gestureButtons.Count; i++)
            {
                HandGesture g = GestureButtons[i].gesture;
                bool active = IsGestureActive(g);
                _gestureButtons[i].EnableInClassList("is-active", active);
            }

            _ringCanvas.MarkDirtyRepaint();
        }

        private void RebuildFiltered()
        {
            _filtered.Clear();
            if (_session == null || !_session.HasAvatar || _session.Host.Current == null) return;

            foreach (AvatarExpressionItem item in _session.Host.Current.Expressions)
            {
                if (_category == "All")
                {
                    _filtered.Add(item);
                }
                else if (_category == "Costumes")
                {
                    if (IsCostumeItem(item)) _filtered.Add(item);
                }
                else
                {
                    if (!IsCostumeItem(item)) _filtered.Add(item);
                }
            }
        }

        private static bool IsCostumeItem(AvatarExpressionItem item)
        {
            if (item == null) return false;
            string cat = item.Category ?? string.Empty;
            return cat.IndexOf("Costume", StringComparison.OrdinalIgnoreCase) >= 0
                || cat.IndexOf("Toggle", StringComparison.OrdinalIgnoreCase) >= 0
                || cat.IndexOf("Outfit", StringComparison.OrdinalIgnoreCase) >= 0
                || item.IsToggle;
        }

        private int TotalPages() => Mathf.Max(1, Mathf.CeilToInt(_filtered.Count / (float)SlicesPerPage));

        private void SetHandTarget(HandTarget target)
        {
            _handTarget = target;
            Refresh();
        }

        private void TriggerGesture(HandGesture gesture)
        {
            if (_session == null) return;
            switch (_handTarget)
            {
                case HandTarget.Left:
                    _session.SetHandGesture(true, _session.LeftHandGesture == gesture ? (HandGesture?)null : gesture);
                    break;
                case HandTarget.Right:
                    _session.SetHandGesture(false, _session.RightHandGesture == gesture ? (HandGesture?)null : gesture);
                    break;
                default:
                    bool alreadyBoth = _session.LeftHandGesture == gesture && _session.RightHandGesture == gesture;
                    _session.SetBothHandGestures(alreadyBoth ? (HandGesture?)null : gesture);
                    break;
            }
            Refresh();
        }

        private bool IsGestureActive(HandGesture g)
        {
            if (_session == null) return false;
            return _handTarget switch
            {
                HandTarget.Left => _session.LeftHandGesture == g,
                HandTarget.Right => _session.RightHandGesture == g,
                _ => _session.LeftHandGesture == g && _session.RightHandGesture == g,
            };
        }

        private void SetHovered(int slice)
        {
            if (_hoveredSlice == slice) return;
            _hoveredSlice = slice;
            _ringCanvas.MarkDirtyRepaint();
        }

        private void OnRingPointerMove(PointerMoveEvent e)
        {
            SetHovered(HitTestSlice(e.localPosition));
        }

        private void OnRingPointerDown(PointerDownEvent e)
        {
            if (e.button != 0) return;
            int slice = HitTestSlice(e.localPosition);
            if (slice >= 0) TriggerSlice(slice);
        }

        private int HitTestSlice(Vector2 localPos)
        {
            Vector2 center = _ringCanvas.contentRect.center;
            if (center.sqrMagnitude < 1f) center = new Vector2(180f, 180f);
            Vector2 d = localPos - center;
            float dist = d.magnitude;
            if (dist < 58f || dist > 172f) return -1;

            // Slice 0 centered at top (-90 deg)
            float deg = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            float shifted = (deg + 90f + 22.5f + 360f) % 360f;
            int index = Mathf.FloorToInt(shifted / 45f) % SlicesPerPage;
            int itemIdx = _page * SlicesPerPage + index;
            return itemIdx < _filtered.Count ? index : -1;
        }

        private void DrawWheel(MeshGenerationContext ctx)
        {
            Rect r = _ringCanvas.contentRect;
            Vector2 center = r.width > 10f ? r.center : new Vector2(180f, 180f);
            float outerR = Mathf.Min(center.x, center.y) - 6f;
            float innerR = 58f;

            bool light = _studioRoot.ClassListContains("theme-light");
            Color surfaceCol = light ? new Color(1f, 1f, 1f, 0.96f) : new Color(0.102f, 0.122f, 0.169f, 0.96f);
            Color hoverCol = light ? new Color(0.933f, 0.945f, 0.965f, 0.98f) : new Color(0.149f, 0.176f, 0.239f, 0.98f);
            Color activeCol = light ? new Color(0.145f, 0.388f, 0.922f, 0.96f) : new Color(0.231f, 0.510f, 0.965f, 0.96f);
            Color borderCol = light ? new Color(0.059f, 0.090f, 0.165f, 0.18f) : new Color(1f, 1f, 1f, 0.16f);

            Painter2D p = ctx.painter2D;
            p.lineWidth = 1.5f;
            p.strokeColor = borderCol;

            for (int i = 0; i < SlicesPerPage; i++)
            {
                int itemIdx = _page * SlicesPerPage + i;
                bool hasItem = itemIdx < _filtered.Count;
                bool active = hasItem && _session != null && _session.IsExpressionActive(_filtered[itemIdx].Id);
                bool hovered = hasItem && i == _hoveredSlice;

                p.fillColor = active ? activeCol : hovered ? hoverCol : surfaceCol;

                float startDeg = -90f + i * 45f - 22.5f + 1.2f;
                float endDeg = -90f + i * 45f + 22.5f - 1.2f;

                p.BeginPath();
                p.Arc(center, outerR, Angle.Degrees(startDeg), Angle.Degrees(endDeg), ArcDirection.Clockwise);
                p.Arc(center, innerR, Angle.Degrees(endDeg), Angle.Degrees(startDeg), ArcDirection.CounterClockwise);
                p.ClosePath();
                p.Fill();
                p.Stroke();
            }
        }
    }
}
