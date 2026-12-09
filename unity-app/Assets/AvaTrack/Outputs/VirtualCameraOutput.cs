using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace AvaTrack.Outputs
{
    /// <summary>
    /// "AvaTrack Camera", a Windows 11 virtual webcam (Media Foundation) showing the capture view at 1280×720 / 30 fps
    /// for Discord, Zoom, Meet, Teams or a browser. Installing registers the camera DLL once (one admin prompt); while
    /// the camera is on, AvaTrack copies each captured frame into shared memory that the camera reads.
    /// </summary>
    public sealed class VirtualCameraOutput : MonoBehaviour
    {
        public const int Width = 1280, Height = 720, Fps = 30;
        private const string Dll = "AvaTrackVirtualCamera";

        [DllImport(Dll)] private static extern int avcam_installed();
        [DllImport(Dll)] private static extern int avcam_supported();
        [DllImport(Dll)] private static extern int avcam_last_error();
        [DllImport(Dll)] private static extern int avcam_start();
        [DllImport(Dll)] private static extern void avcam_stop();
        [DllImport(Dll)] private static extern int avcam_write(byte[] rgba, int width, int height, int flipY);

        private RenderTexture _source, _scaled;
        private byte[] _frame;
        private bool _pending;
        private float _nextAt;
        private static bool _dllOk = true;

        public bool IsActive { get; private set; }
        /// <summary>True once a frame reached the camera's shared memory (an app has the camera open).</summary>
        public bool IsDelivering { get; private set; }
        public bool Busy { get; private set; }
        public string LastError { get; private set; }

        public static bool Supported => Call(() => avcam_supported() == 1);
        public static bool Installed => Call(() => avcam_installed() == 1);

        private static bool Call(Func<bool> f)
        {
            if (!_dllOk) return false;
            try { return f(); }
            catch (Exception) { _dllOk = false; return false; }
        }

        /// <summary>Path of the bundled camera DLL (copied to ProgramData on install, where the camera service can read it).</summary>
        public static string BundledDllPath =>
            Application.isEditor ? Path.GetFullPath(Path.Combine(Application.dataPath, "Plugins", "x86_64", Dll + ".dll"))
                                 : Path.Combine(Application.dataPath, "Plugins", "x86_64", Dll + ".dll");

        public static string InstalledDllPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AvaTrack", Dll + ".dll");

        /// <summary>True when the installed camera DLL differs from the one in this build (install again to update).</summary>
        public static bool NeedsUpdate
        {
            get
            {
                if (Time.unscaledTime < _updateCheckedAt) return _needsUpdate;
                _updateCheckedAt = Time.unscaledTime + 2f;
                _needsUpdate = CompareInstalled();
                return _needsUpdate;
            }
        }
        private static float _updateCheckedAt = -1f;
        private static bool _needsUpdate;

        private static bool CompareInstalled()
        {
            {
                try
                {
                    var a = new FileInfo(BundledDllPath);
                    var b = new FileInfo(InstalledDllPath);
                    if (!a.Exists || !b.Exists) return false;
                    if (a.Length != b.Length) return true;
                    byte[] x = File.ReadAllBytes(a.FullName), y = File.ReadAllBytes(b.FullName);
                    for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return true;
                    return false;
                }
                catch (Exception) { return false; }
            }
        }

        /// <summary>
        /// Copies the DLL to ProgramData and registers it, after one Windows admin prompt. The camera services are
        /// stopped first so an older copy they hold can be replaced (Windows restarts them on demand).
        /// </summary>
        public Task<bool> Install()
        {
            StopOutput();
            return RunElevated(
                "/c net stop FrameServerMonitor >nul 2>&1 & net stop FrameServer >nul 2>&1 & " +
                $"mkdir \"{Path.GetDirectoryName(InstalledDllPath)}\" 2>nul & copy /y \"{BundledDllPath}\" \"{InstalledDllPath}\" && regsvr32 /s \"{InstalledDllPath}\"");
        }

        public Task<bool> Uninstall()
        {
            StopOutput();
            return RunElevated($"/c regsvr32 /u /s \"{InstalledDllPath}\" & net stop FrameServerMonitor >nul 2>&1 & net stop FrameServer >nul 2>&1 & del /f /q \"{InstalledDllPath}\" 2>nul");
        }

        private async Task<bool> RunElevated(string args)
        {
            Busy = true;
            LastError = null;
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", args) { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                using Process p = Process.Start(psi);
                if (p == null) { LastError = "Could not start the installer"; return false; }
                await Task.Run(() => p.WaitForExit(30000));
                return p.HasExited && p.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                LastError = "The admin prompt was cancelled";
                return false;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
            finally { Busy = false; }
        }

        public bool StartOutput(RenderTexture source)
        {
            if (IsActive) { _source = source; return true; }
            if (!Supported) { LastError = "Needs Windows 11"; return false; }
            if (!Installed) { LastError = "Install the camera first"; return false; }
            if (NeedsUpdate) { LastError = "This version of AvaTrack has a newer camera: click Update AvaTrack Camera"; return false; }
            if (!Call(() => avcam_start() == 1))
            {
                int hr = _dllOk ? avcam_last_error() : 0;
                LastError = $"Windows refused to start the camera (0x{hr:X8})";
                return false;
            }
            _source = source;
            _scaled = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32) { name = "AvaTrack.VirtualCamera" };
            _frame = new byte[Width * Height * 4];
            IsActive = true;
            IsDelivering = false;
            LastError = null;
            return true;
        }

        public void StopOutput()
        {
            if (!IsActive) return;
            IsActive = false;
            IsDelivering = false;
            Call(() => { avcam_stop(); return true; });
            if (_scaled != null) { _scaled.Release(); Destroy(_scaled); _scaled = null; }
        }

        public void SetSource(RenderTexture source) => _source = source;

        private void Update()
        {
            if (!IsActive || _source == null || _pending || Time.unscaledTime < _nextAt) return;
            _nextAt = Time.unscaledTime + 1f / Fps;
            Graphics.Blit(_source, _scaled);
            _pending = true;
            AsyncGPUReadback.Request(_scaled, 0, TextureFormat.RGBA32, OnReadback);
        }

        private void OnReadback(AsyncGPUReadbackRequest req)
        {
            _pending = false;
            if (!IsActive || req.hasError) return;
            NativeArray<byte> data = req.GetData<byte>();
            if (data.Length != _frame.Length) return;
            data.CopyTo(_frame);
            IsDelivering = Call(() => avcam_write(_frame, Width, Height, 1) == 1);
        }

        private void OnDestroy() => StopOutput();
    }
}
