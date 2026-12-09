using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AvaTrack.Tracking.MediaPipe
{
    /// <summary>
    /// Windows Media Foundation capture (Plugins/x86_64/AvaTrackCamera.dll, source in native/camera). Opens the
    /// camera in its best native format for the size and fps asked, preferring compressed MJPG, which USB 2.0
    /// webcams need for 720p at 30 fps (Unity's WebCamTexture picks uncompressed formats and gets 5–15 fps).
    /// Frames come back decoded as top-down RGBA.
    /// </summary>
    public sealed class NativeCamera : IDisposable
    {
        private const string Dll = "AvaTrackCamera";

        [DllImport(Dll)] private static extern int avt_cam_count();
        [DllImport(Dll, CharSet = CharSet.Unicode)] private static extern int avt_cam_name(int index, StringBuilder buffer, int capacity);
        [DllImport(Dll, CharSet = CharSet.Unicode)]
        private static extern IntPtr avt_cam_open(string name, int w, int h, int fps, out int outW, out int outH, out int outFps, byte[] format);
        [DllImport(Dll)] private static extern int avt_cam_read(IntPtr handle, byte[] dst, int capacity, ref long lastId);
        [DllImport(Dll)] private static extern int avt_cam_running(IntPtr handle);
        [DllImport(Dll)] private static extern int avt_cam_error(IntPtr handle);
        [DllImport(Dll)] private static extern void avt_cam_close(IntPtr handle);

        private IntPtr _handle;
        private long _lastId;

        public int Width { get; private set; }
        public int Height { get; private set; }
        public int NominalFps { get; private set; }
        public string Format { get; private set; }
        public string DeviceName { get; private set; }
        public bool IsRunning => _handle != IntPtr.Zero && avt_cam_running(_handle) != 0;
        public int LastError => _handle != IntPtr.Zero ? avt_cam_error(_handle) : 0;

        /// <summary>False when the plugin can't load (not Windows x64, or missing).</summary>
        public static bool Available
        {
            get
            {
                try { avt_cam_count(); return true; }
                catch (Exception) { return false; }
            }
        }

        public static string[] DeviceNames()
        {
            try
            {
                int n = avt_cam_count();
                var names = new string[n];
                var sb = new StringBuilder(256);
                for (int i = 0; i < n; i++) { sb.Clear(); avt_cam_name(i, sb, sb.Capacity); names[i] = sb.ToString(); }
                return names;
            }
            catch (Exception) { return new string[0]; }
        }

        public static NativeCamera Open(string name, int width, int height, int fps)
        {
            try
            {
                var fmt = new byte[16];
                IntPtr h = avt_cam_open(name ?? string.Empty, width, height, fps, out int w, out int hh, out int f, fmt);
                if (h == IntPtr.Zero) return null;
                return new NativeCamera
                {
                    _handle = h, Width = w, Height = hh, NominalFps = f, DeviceName = name,
                    Format = Encoding.ASCII.GetString(fmt).TrimEnd('\0'),
                };
            }
            catch (Exception) { return null; }
        }

        /// <summary>Copies the newest frame (top-down RGBA, Width*Height*4 bytes) if there is one since the last call.</summary>
        public bool TryRead(byte[] destination)
        {
            if (_handle == IntPtr.Zero || destination == null) return false;
            return avt_cam_read(_handle, destination, destination.Length, ref _lastId) != 0;
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            avt_cam_close(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
