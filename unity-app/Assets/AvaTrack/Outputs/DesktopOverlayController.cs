using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace AvaTrack.Outputs
{
    /// <summary>
    /// Manages the Windows borderless, always-on-top transparent desktop overlay window and
    /// click-through toggling (<c>WS_EX_TRANSPARENT</c>). Window-mutation P/Invokes only execute in
    /// standalone Windows player builds so running automated suites in the Editor never alters the IDE.
    /// </summary>
    public sealed class DesktopOverlayController : IDisposable
    {
        public bool IsOverlayActive { get; private set; }
        public bool IsClickThrough { get; private set; }

        public event Action Changed;

        public void SetOverlay(bool active)
        {
            if (IsOverlayActive == active) return;
            IsOverlayActive = active;
            if (!active)
            {
                IsClickThrough = false;
            }

            ApplyWindowState();
            Changed?.Invoke();
        }

        public void SetClickThrough(bool clickThrough)
        {
            if (!IsOverlayActive) clickThrough = false;
            if (IsClickThrough == clickThrough) return;
            IsClickThrough = clickThrough;

            ApplyWindowState();
            Changed?.Invoke();
        }

        public void ToggleClickThrough()
        {
            if (!IsOverlayActive) return;
            SetClickThrough(!IsClickThrough);
        }

        /// <summary>
        /// Initiates a native Win32 caption drag when dragging the avatar in overlay mode.
        /// </summary>
        public void BeginWindowDrag()
        {
            if (!IsOverlayActive || IsClickThrough) return;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            IntPtr hwnd = EnsureWindowHandle();
            if (hwnd == IntPtr.Zero) return;
            ReleaseCapture();
            SendMessage(hwnd, WmNclButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
#endif
        }

        public void Dispose()
        {
            if (IsOverlayActive)
            {
                IsOverlayActive = false;
                IsClickThrough = false;
                ApplyWindowState();
            }
        }

        private void ApplyWindowState()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            IntPtr hwnd = EnsureWindowHandle();
            if (hwnd == IntPtr.Zero) return;

            if (IsOverlayActive)
            {
                if (!_hasSavedState)
                {
                    _savedStyle = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
                    _savedExStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
                    GetWindowRect(hwnd, out _savedRect);
                    _hasSavedState = true;
                }

                long style = (_savedStyle & ~WsOverlappedWindow) | WsPopup | WsVisible;
                SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style));

                long exStyle = _savedExStyle | WsExLayered | WsExTopmost;
                if (IsClickThrough) exStyle |= WsExTransparent;
                else exStyle &= ~WsExTransparent;
                SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(exStyle));

                var margins = new Margins { cxLeftWidth = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);

                SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpFrameChanged | SwpNoActivate);
            }
            else if (_hasSavedState)
            {
                var margins = new Margins { cxLeftWidth = 0, cxRightWidth = 0, cyTopHeight = 0, cyBottomHeight = 0 };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);

                SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(_savedStyle));
                SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(_savedExStyle));

                int w = Math.Max(320, _savedRect.Right - _savedRect.Left);
                int h = Math.Max(240, _savedRect.Bottom - _savedRect.Top);
                SetWindowPos(hwnd, HwndNoTopmost, _savedRect.Left, _savedRect.Top, w, h,
                    SwpFrameChanged | SwpNoActivate);
            }
#endif
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private const int GwlStyle = -16;
        private const int GwlExStyle = -20;
        private const long WsPopup = 0x80000000L;
        private const long WsVisible = 0x10000000L;
        private const long WsOverlappedWindow = 0x00CF0000L;
        private const long WsExLayered = 0x00080000L;
        private const long WsExTransparent = 0x00000020L;
        private const long WsExTopmost = 0x00000008L;

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        private const uint WmNclButtonDown = 0x00A1;
        private const int HtCaption = 2;

        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private static readonly IntPtr HwndNoTopmost = new IntPtr(-2);

        private IntPtr _hwnd;
        private bool _hasSavedState;
        private long _savedStyle;
        private long _savedExStyle;
        private Rect _savedRect;

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref Margins pMarInset);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

        private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
            IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

        private IntPtr EnsureWindowHandle()
        {
            if (_hwnd == IntPtr.Zero)
            {
                _hwnd = GetActiveWindow();
            }
            return _hwnd;
        }
#endif
    }
}
