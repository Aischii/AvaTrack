using System;
using System.Runtime.InteropServices;

namespace AvaTrack.Outputs
{
    /// <summary>
    /// Writes raw PNG image bytes to the Windows clipboard under the standard "PNG" format,
    /// allowing creators to paste transparent thumbnails directly into image editors or Discord.
    /// </summary>
    public static class WindowsClipboard
    {
        private const uint GmemMoveable = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterClipboardFormat(string lpszFormat);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        /// <summary>
        /// Copies PNG bytes to the Windows clipboard. Returns false without throwing if the
        /// clipboard is locked by another process or running outside Windows.
        /// </summary>
        public static bool TrySetPng(byte[] pngBytes)
        {
            if (pngBytes == null || pngBytes.Length == 0)
            {
                return false;
            }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            uint pngFormat = RegisterClipboardFormat("PNG");
            if (pngFormat == 0)
            {
                return false;
            }

            IntPtr hGlobal = IntPtr.Zero;
            bool opened = false;
            try
            {
                if (!OpenClipboard(IntPtr.Zero))
                {
                    return false;
                }
                opened = true;

                if (!EmptyClipboard())
                {
                    return false;
                }

                hGlobal = GlobalAlloc(GmemMoveable, (UIntPtr)pngBytes.Length);
                if (hGlobal == IntPtr.Zero)
                {
                    return false;
                }

                IntPtr locked = GlobalLock(hGlobal);
                if (locked == IntPtr.Zero)
                {
                    return false;
                }

                try
                {
                    Marshal.Copy(pngBytes, 0, locked, pngBytes.Length);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                if (SetClipboardData(pngFormat, hGlobal) == IntPtr.Zero)
                {
                    return false;
                }

                // Windows now owns hGlobal; do not free it.
                hGlobal = IntPtr.Zero;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (opened)
                {
                    CloseClipboard();
                }
                if (hGlobal != IntPtr.Zero)
                {
                    GlobalFree(hGlobal);
                }
            }
#else
            return false;
#endif
        }
    }
}
