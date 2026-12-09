using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using AvaTrack.Core.Tracking;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AvaTrack.Tracking.OpenSeeFace
{
    /// <summary>
    /// Light face tracker (docs/09, phase 5): runs the bundled OpenSeeFace facetracker.exe (BSD-2, emilianavt) on the
    /// webcam and reads its UDP packets. Low CPU; gives head rotation, blinks, gaze, brows and mouth. No body or hands.
    /// The packet layout follows OpenSeeFace's published format (one 1785-byte frame per face).
    /// </summary>
    public sealed class OpenSeeFaceSource : IFaceTrackingSource
    {
        public const int DefaultPort = 11573;
        public const int PacketSize = 8 + 4 + 2 * 4 + 2 * 4 + 1 + 4 + 3 * 4 + 3 * 4 + 4 * 4 + 4 * 68 + 4 * 2 * 68 + 4 * 3 * 70 + 4 * 14;

        private readonly object _lock = new object();
        private readonly UnifiedFaceFrame _face = new UnifiedFaceFrame();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly int _port;
        private Process _process;
        private UdpClient _udp;
        private Thread _thread;
        private volatile bool _running;
        private double _lastPacket = -999;
        private bool _haveNeutral;
        private Quaternion _neutral = Quaternion.identity;

        public OpenSeeFaceSource(int port = DefaultPort) { _port = port; }

        public string SourceId => "OpenSeeFace";
        public bool IsRunning => _running;
        public bool IsReceivingData => _running && _clock.Elapsed.TotalSeconds - _lastPacket < 0.5;
        public string Error { get; private set; }
        /// <summary>Mirror motion like a mirror (matches the app's Mirror setting).</summary>
        public bool Mirror { get; set; } = true;
        /// <summary>OpenSeeFace model (-3..4): 3 is its default best quality, -2/0 are faster.</summary>
        public int Model { get; set; } = 3;
        public string CameraName { get; set; }
        public int Width { get; set; } = 640;
        public int Height { get; set; } = 480;
        public int Fps { get; set; } = 30;
        public float PacketsPerSecond { get; private set; }
        private int _packets; private double _rateAt;

        /// <summary>Folder holding Binary/facetracker.exe and models/ (StreamingAssets in builds, ThirdParty in the editor).</summary>
        public static string Root
        {
            get
            {
                string bundled = Path.Combine(Application.streamingAssetsPath, "OpenSeeFace");
                if (File.Exists(Path.Combine(bundled, "Binary", "facetracker.exe"))) return bundled;
                return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "ThirdParty", "OpenSeeFace"));
            }
        }

        public static bool Available => File.Exists(Path.Combine(Root, "Binary", "facetracker.exe"));

        public void StartSource()
        {
            if (_running) return;
            Error = null;
            if (!Available) { Error = "OpenSeeFace is missing from this build"; return; }
            try
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, _port));
                _udp.Client.ReceiveTimeout = 250;
            }
            catch (Exception ex) { Error = $"Port {_port} is in use ({ex.Message})"; return; }
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "AvaTrack-OpenSeeFace" };
            _thread.Start();
            new Thread(Launch) { IsBackground = true, Name = "AvaTrack-OpenSeeFace-Launch" }.Start();
        }

        private void Launch()
        {
            try
            {
                string exe = Path.Combine(Root, "Binary", "facetracker.exe");
                int index = FindCameraIndex(exe, CameraName);
                string args = $"-c {index} -W {Width} -H {Height} -F {Fps} --model {Model} --model-dir \"{Path.Combine(Root, "models")}\" " +
                              $"-i 127.0.0.1 -p {_port} -s 1 --gaze-tracking 1 --max-threads 2";
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.Combine(Root, "Binary"),
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                Process p = Process.Start(psi);
                p.OutputDataReceived += (_, __) => { };
                p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) Debug.Log("[OpenSeeFace] " + e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                lock (_lock)
                {
                    if (!_running) { Kill(p); return; }
                    _process = p;
                }
            }
            catch (Exception ex)
            {
                Error = "Could not start OpenSeeFace: " + ex.Message;
            }
        }

        /// <summary>OpenSeeFace numbers cameras in DirectShow order; match by name ("-l 2" lists names only).</summary>
        private static int FindCameraIndex(string exe, string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            try
            {
                var psi = new ProcessStartInfo(exe, "-l 2") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(exe) };
                using Process p = Process.Start(psi);
                string[] lines = p.StandardOutput.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                p.WaitForExit(10000);
                for (int i = 0; i < lines.Length; i++) if (string.Equals(lines[i].Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) return i;
            }
            catch (Exception) { }
            return 0;
        }

        private static void Kill(Process p)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
            try { p.Dispose(); } catch { }
        }

        public void StopSource()
        {
            _running = false;
            lock (_lock)
            {
                if (_process != null) { Kill(_process); _process = null; }
            }
            try { _udp?.Close(); } catch { }
            _udp = null;
            if (_thread != null && _thread.IsAlive) _thread.Join(300);
            _thread = null;
            _haveNeutral = false;
        }

        public void Dispose() => StopSource();

        /// <summary>Re-zeroes the head on the next packet.</summary>
        public void ResetNeutral() { lock (_lock) _haveNeutral = false; }

        private void Loop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                try
                {
                    byte[] b = _udp?.Receive(ref ep);
                    if (b == null || b.Length < PacketSize) continue;
                    lock (_lock) Parse(b, 0, _face, Mirror, ref _haveNeutral, ref _neutral, _clock.Elapsed.TotalSeconds);
                    double now = _clock.Elapsed.TotalSeconds;
                    _lastPacket = now;
                    _packets++;
                    if (now - _rateAt >= 1.0) { PacketsPerSecond = (float)(_packets / (now - _rateAt)); _packets = 0; _rateAt = now; }
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut) { }
                catch (ObjectDisposedException) { break; }
                catch (Exception) { if (!_running) break; }
            }
        }

        public bool TryReadLatestFaceFrame(UnifiedFaceFrame d)
        {
            if (d == null || !IsReceivingData) return false;
            lock (_lock)
            {
                Array.Copy(_face.Blendshapes, d.Blendshapes, d.Blendshapes.Length);
                d.HeadRotation = _face.HeadRotation;
                d.HeadPosition = _face.HeadPosition;
                d.LeftEyeRotation = _face.LeftEyeRotation;
                d.RightEyeRotation = _face.RightEyeRotation;
                d.TimestampSeconds = _face.TimestampSeconds;
                d.Confidence = _face.Confidence;
                d.IsValid = _face.IsValid;
                return d.IsValid;
            }
        }

        // ---- packet → ARKit ------------------------------------------------------------------

        [ThreadStatic] private static int _settle;
        private static float F(byte[] b, ref int o) { float v = BitConverter.ToSingle(b, o); o += 4; return v; }
        private static float Pos(float v, float gain = 1f) => Mathf.Clamp01(v * gain);
        private static float Neg(float v, float gain = 1f) => Mathf.Clamp01(-v * gain);

        /// <summary>
        /// Decodes one OpenSeeFace frame into <paramref name="face"/>. The first frame (or after a reset) becomes the
        /// straight-ahead head; later frames are relative to it, as in OpenSeeFace's own Unity sample.
        /// </summary>
        public static void Parse(byte[] b, int o, UnifiedFaceFrame face, bool mirror, ref bool haveNeutral, ref Quaternion neutral, double now)
        {
            o += 8 + 4 + 8; // time, id, camera resolution
            float openR = F(b, ref o), openL = F(b, ref o);
            bool success = b[o] != 0; o += 1;
            float fitError = F(b, ref o);
            float qx = F(b, ref o), qy = F(b, ref o), qz = F(b, ref o), qw = F(b, ref o);
            o += 12; // euler
            float tx = F(b, ref o), ty = F(b, ref o), tz = F(b, ref o);
            o += 4 * 68; // confidences
            var pts = new Vector2[68];
            for (int i = 0; i < 68; i++) { float x = F(b, ref o), y = F(b, ref o); pts[i] = new Vector2(x, y); }
            o += 4 * 3 * 70; // 3D points
            float[] f = new float[14];
            for (int i = 0; i < 14; i++) f[i] = F(b, ref o);
            // f: 0 EyeL, 1 EyeR, 2 BrowSteepL, 3 BrowUpDownL, 4 BrowQuirkL, 5 BrowSteepR, 6 BrowUpDownR, 7 BrowQuirkR,
            //    8 CornerUpDownL, 9 CornerInOutL, 10 CornerUpDownR, 11 CornerInOutR, 12 MouthOpen, 13 MouthWide

            if (!success) { face.IsValid = false; return; }

            var head = new Quaternion(-qy, -qx, qz, qw);
            // The straight-ahead pose settles over the first frames (the first ones are often off): keep
            // easing toward the current pose for the first half second, then hold it.
            if (!haveNeutral) { neutral = Quaternion.Inverse(head); haveNeutral = true; _settle = 15; }
            else if (_settle > 0) { _settle--; neutral = Quaternion.Slerp(neutral, Quaternion.Inverse(head), 0.3f); }
            Quaternion rel = head * neutral;
            if (mirror) rel = new Quaternion(-rel.x, rel.y, rel.z, -rel.w);
            face.HeadRotation = rel;
            face.HeadPosition = new Vector3(mirror ? ty : -ty, tx, -tz) * 0.01f;

            float[] s = face.Blendshapes;
            Array.Clear(s, 0, s.Length);
            float blinkR = 1f - Mathf.Clamp01((openR - 0.2f) / 0.6f);
            float blinkL = 1f - Mathf.Clamp01((openL - 0.2f) / 0.6f);
            float browL = f[3], browR = f[6], cornerL = f[8], cornerR = f[10], open = f[12], wide = f[13];
            if (mirror) { (blinkL, blinkR) = (blinkR, blinkL); (browL, browR) = (browR, browL); (cornerL, cornerR) = (cornerR, cornerL); }

            s[(int)ArkitBlendshape.EyeBlinkLeft] = blinkL;
            s[(int)ArkitBlendshape.EyeBlinkRight] = blinkR;
            s[(int)ArkitBlendshape.BrowOuterUpLeft] = Pos(browL, 1.2f);
            s[(int)ArkitBlendshape.BrowOuterUpRight] = Pos(browR, 1.2f);
            s[(int)ArkitBlendshape.BrowInnerUp] = Pos((browL + browR) * 0.5f, 1.0f);
            s[(int)ArkitBlendshape.BrowDownLeft] = Neg(browL, 1.2f);
            s[(int)ArkitBlendshape.BrowDownRight] = Neg(browR, 1.2f);
            s[(int)ArkitBlendshape.JawOpen] = Pos(open, 1.4f);
            s[(int)ArkitBlendshape.MouthSmileLeft] = Pos(cornerL, 1.2f);
            s[(int)ArkitBlendshape.MouthSmileRight] = Pos(cornerR, 1.2f);
            s[(int)ArkitBlendshape.MouthFrownLeft] = Neg(cornerL, 1.0f);
            s[(int)ArkitBlendshape.MouthFrownRight] = Neg(cornerR, 1.0f);
            s[(int)ArkitBlendshape.MouthStretchLeft] = Pos(wide, 0.6f);
            s[(int)ArkitBlendshape.MouthStretchRight] = Pos(wide, 0.6f);
            s[(int)ArkitBlendshape.MouthPucker] = Neg(wide, 0.8f);
            s[(int)ArkitBlendshape.MouthFunnel] = Neg(wide, 0.8f) * Pos(open, 2f);

            // Gaze from the 2D pupils (points 66 right eye, 67 left eye in the image) against the eye corners.
            Vector2 Gaze(int pupil, int c0, int c1, int t0, int t1, int b0, int b1)
            {
                Vector2 a = pts[c0], c = pts[c1];
                float w = Vector2.Distance(a, c);
                if (w < 1e-3f) return Vector2.zero;
                Vector2 mid = (a + c) * 0.5f;
                float lidMid = ((pts[t0].y + pts[t1].y) * 0.5f + (pts[b0].y + pts[b1].y) * 0.5f) * 0.5f;
                return new Vector2(Mathf.Clamp((pts[pupil].x - mid.x) / (w * 0.5f), -1f, 1f), Mathf.Clamp((pts[pupil].y - lidMid) / (w * 0.25f), -1f, 1f));
            }
            Vector2 gR = Gaze(66, 36, 39, 37, 38, 40, 41), gL = Gaze(67, 42, 45, 43, 44, 46, 47);
            Vector2 g = (gR + gL) * 0.5f; // image x right, y down
            float lookRight = mirror ? g.x : -g.x; // in the avatar's own left/right
            s[(int)ArkitBlendshape.EyeLookOutRight] = s[(int)ArkitBlendshape.EyeLookInLeft] = Mathf.Clamp01(lookRight * 1.5f);
            s[(int)ArkitBlendshape.EyeLookInRight] = s[(int)ArkitBlendshape.EyeLookOutLeft] = Mathf.Clamp01(-lookRight * 1.5f);
            s[(int)ArkitBlendshape.EyeLookDownLeft] = s[(int)ArkitBlendshape.EyeLookDownRight] = Mathf.Clamp01(g.y * 1.5f);
            s[(int)ArkitBlendshape.EyeLookUpLeft] = s[(int)ArkitBlendshape.EyeLookUpRight] = Mathf.Clamp01(-g.y * 1.5f);
            Quaternion eye = Quaternion.Euler(g.y * 25f, lookRight * 30f, 0f);
            face.LeftEyeRotation = face.RightEyeRotation = eye;

            face.Confidence = Mathf.Clamp01(1f - fitError / 300f);
            face.TimestampSeconds = now;
            face.IsValid = true;
        }
    }
}
