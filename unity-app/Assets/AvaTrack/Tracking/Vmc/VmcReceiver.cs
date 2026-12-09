using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Tracking.Vmc
{
    /// <summary>
    /// VMC protocol receiver (OSC over UDP, default port 39539): Waidayo, VirtualMotionCapture, XR Animator and other
    /// VMC senders. Reads blendshapes (ARKit names or VRM presets), the head and upper-body bone rotations, and
    /// offers them as a face and body source for the fused tracker. Bone rotations are the sender's local
    /// rotations from its T-pose, the same encoding AvaTrack's body frame uses.
    /// </summary>
    public sealed class VmcReceiver : IFaceTrackingSource, IBodyTrackingSource
    {
        public const int DefaultPort = 39539;

        private readonly int _port;
        private readonly object _lock = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly float[] _pending = new float[(int)ArkitBlendshape.Count];
        private readonly bool[] _pendingSet = new bool[(int)ArkitBlendshape.Count];
        private readonly UnifiedFaceFrame _face = new UnifiedFaceFrame();
        private readonly Dictionary<string, Quaternion> _bones = new Dictionary<string, Quaternion>(StringComparer.OrdinalIgnoreCase);
        private UdpClient _udp;
        private Thread _thread;
        private volatile bool _running;
        private double _lastFace = -999, _lastBody = -999;

        public VmcReceiver(int port = DefaultPort) { _port = port; }

        public string SourceId => "VMC";
        public int Port => _port;
        public bool IsRunning => _running;
        public bool IsReceivingData => HasFreshFace || HasFreshBody;
        public bool HasFreshFace => _running && Now - _lastFace < 0.5;
        public bool HasFreshBody => _running && Now - _lastBody < 0.5;
        public string Error { get; private set; }
        private double Now => _clock.Elapsed.TotalSeconds;

        public void StartSource()
        {
            if (_running) return;
            try
            {
                _udp = new UdpClient(_port);
                _udp.Client.ReceiveTimeout = 250;
            }
            catch (Exception ex)
            {
                Error = $"Port {_port} is in use ({ex.Message})";
                return;
            }
            Error = null;
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "AvaTrack-VMC-" + _port };
            _thread.Start();
        }

        public void StopSource()
        {
            _running = false;
            try { _udp?.Close(); } catch { }
            _udp = null;
            if (_thread != null && _thread.IsAlive) _thread.Join(300);
            _thread = null;
        }

        public void Dispose() => StopSource();

        private void Loop()
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                try
                {
                    UdpClient c = _udp;
                    if (c == null) break;
                    byte[] data = c.Receive(ref ep);
                    if (data != null && data.Length > 0) Feed(data, data.Length);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut) { }
                catch (ObjectDisposedException) { break; }
                catch { if (!_running) break; }
            }
        }

        /// <summary>Feeds one UDP packet (an OSC message or bundle). Public for tests.</summary>
        public void Feed(byte[] data, int length)
        {
            lock (_lock) Osc.Parse(data, 0, length, OnMessage);
        }

        private void OnMessage(string address, List<object> args)
        {
            switch (address)
            {
                case "/VMC/Ext/Blend/Val":
                    if (args.Count >= 2 && args[0] is string name && args[1] is float v) SetBlend(name, v);
                    break;
                case "/VMC/Ext/Blend/Apply":
                    for (int i = 0; i < _pending.Length; i++)
                    {
                        if (_pendingSet[i]) _face.Blendshapes[i] = Mathf.Clamp01(_pending[i]);
                        _pendingSet[i] = false;
                    }
                    _face.IsValid = true;
                    _face.Confidence = 1f;
                    _face.TimestampSeconds = Now;
                    _lastFace = Now;
                    break;
                case "/VMC/Ext/Bone/Pos":
                    if (args.Count >= 8 && args[0] is string bone && args[4] is float qx && args[5] is float qy && args[6] is float qz && args[7] is float qw)
                    {
                        var q = new Quaternion(qx, qy, qz, qw);
                        _bones[bone] = q;
                        if (string.Equals(bone, "Head", StringComparison.OrdinalIgnoreCase))
                        {
                            _face.IsValid = true;
                            _face.TimestampSeconds = Now;
                            _lastFace = Now;
                        }
                        if (bone.EndsWith("UpperArm", StringComparison.OrdinalIgnoreCase) || bone.Equals("Spine", StringComparison.OrdinalIgnoreCase))
                            _lastBody = Now;
                    }
                    break;
            }
        }

        private static readonly Dictionary<string, (ArkitBlendshape shape, float scale)[]> Presets =
            new Dictionary<string, (ArkitBlendshape, float)[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "A", new[] { (ArkitBlendshape.JawOpen, 0.9f) } },
            { "Aa", new[] { (ArkitBlendshape.JawOpen, 0.9f) } },
            { "I", new[] { (ArkitBlendshape.MouthStretchLeft, 0.6f), (ArkitBlendshape.MouthStretchRight, 0.6f) } },
            { "Ih", new[] { (ArkitBlendshape.MouthStretchLeft, 0.6f), (ArkitBlendshape.MouthStretchRight, 0.6f) } },
            { "U", new[] { (ArkitBlendshape.MouthPucker, 0.85f) } },
            { "Ou", new[] { (ArkitBlendshape.MouthPucker, 0.85f) } },
            { "E", new[] { (ArkitBlendshape.JawOpen, 0.4f), (ArkitBlendshape.MouthStretchLeft, 0.35f), (ArkitBlendshape.MouthStretchRight, 0.35f) } },
            { "Ee", new[] { (ArkitBlendshape.JawOpen, 0.4f), (ArkitBlendshape.MouthStretchLeft, 0.35f), (ArkitBlendshape.MouthStretchRight, 0.35f) } },
            { "O", new[] { (ArkitBlendshape.JawOpen, 0.5f), (ArkitBlendshape.MouthFunnel, 0.8f) } },
            { "Oh", new[] { (ArkitBlendshape.JawOpen, 0.5f), (ArkitBlendshape.MouthFunnel, 0.8f) } },
            { "Blink", new[] { (ArkitBlendshape.EyeBlinkLeft, 1f), (ArkitBlendshape.EyeBlinkRight, 1f) } },
            { "Blink_L", new[] { (ArkitBlendshape.EyeBlinkLeft, 1f) } },
            { "BlinkLeft", new[] { (ArkitBlendshape.EyeBlinkLeft, 1f) } },
            { "Blink_R", new[] { (ArkitBlendshape.EyeBlinkRight, 1f) } },
            { "BlinkRight", new[] { (ArkitBlendshape.EyeBlinkRight, 1f) } },
            { "Joy", new[] { (ArkitBlendshape.MouthSmileLeft, 1f), (ArkitBlendshape.MouthSmileRight, 1f), (ArkitBlendshape.CheekSquintLeft, 0.5f), (ArkitBlendshape.CheekSquintRight, 0.5f) } },
            { "Happy", new[] { (ArkitBlendshape.MouthSmileLeft, 1f), (ArkitBlendshape.MouthSmileRight, 1f), (ArkitBlendshape.CheekSquintLeft, 0.5f), (ArkitBlendshape.CheekSquintRight, 0.5f) } },
            { "Sorrow", new[] { (ArkitBlendshape.MouthFrownLeft, 1f), (ArkitBlendshape.MouthFrownRight, 1f), (ArkitBlendshape.BrowInnerUp, 1f) } },
            { "Sad", new[] { (ArkitBlendshape.MouthFrownLeft, 1f), (ArkitBlendshape.MouthFrownRight, 1f), (ArkitBlendshape.BrowInnerUp, 1f) } },
            { "Angry", new[] { (ArkitBlendshape.BrowDownLeft, 1f), (ArkitBlendshape.BrowDownRight, 1f) } },
            { "Surprised", new[] { (ArkitBlendshape.BrowOuterUpLeft, 1f), (ArkitBlendshape.BrowOuterUpRight, 1f), (ArkitBlendshape.EyeWideLeft, 1f), (ArkitBlendshape.EyeWideRight, 1f) } },
        };

        /// <summary>ARKit names (any case) map 1:1; VRM presets spread onto the matching ARKit shapes.</summary>
        private void SetBlend(string name, float v)
        {
            if (Enum.TryParse(name, true, out ArkitBlendshape s) && s != ArkitBlendshape.Count)
            {
                _pending[(int)s] = v; _pendingSet[(int)s] = true;
                return;
            }
            if (!Presets.TryGetValue(name, out var targets)) return;
            foreach (var (shape, scale) in targets)
            {
                int i = (int)shape;
                float w = v * scale;
                _pending[i] = _pendingSet[i] ? Mathf.Max(_pending[i], w) : w;
                _pendingSet[i] = true;
            }
        }

        public bool TryReadLatestFaceFrame(UnifiedFaceFrame d)
        {
            if (d == null || !HasFreshFace) return false;
            lock (_lock)
            {
                Array.Copy(_face.Blendshapes, d.Blendshapes, d.Blendshapes.Length);
                // Whole head turn relative to the chest (neck and head together), like the other face sources.
                Quaternion neck = _bones.TryGetValue("Neck", out Quaternion n) ? n : Quaternion.identity;
                Quaternion head = _bones.TryGetValue("Head", out Quaternion h) ? h : Quaternion.identity;
                d.HeadRotation = neck * head;
                d.HeadPosition = Vector3.zero;
                d.LeftEyeRotation = d.RightEyeRotation = Quaternion.identity;
                d.TimestampSeconds = _face.TimestampSeconds;
                d.Confidence = 1f;
                d.IsValid = _face.IsValid;
                return d.IsValid;
            }
        }

        public bool TryReadLatestBodyFrame(UnifiedUpperBodyFrame d)
        {
            if (d == null || !HasFreshBody) return false;
            lock (_lock)
            {
                Quaternion B(string n) => _bones.TryGetValue(n, out Quaternion q) ? q : Quaternion.identity;
                d.SpineRotation = B("Spine");
                d.ChestRotation = B("Chest") * B("UpperChest");
                d.NeckRotation = B("Neck");
                d.HeadRotation = B("Head");
                d.LeftShoulderRotation = B("LeftShoulder");
                d.LeftUpperArmRotation = B("LeftUpperArm");
                d.LeftLowerArmRotation = B("LeftLowerArm");
                d.RightShoulderRotation = B("RightShoulder");
                d.RightUpperArmRotation = B("RightUpperArm");
                d.RightLowerArmRotation = B("RightLowerArm");
                d.LeftArmVisibility = d.RightArmVisibility = 1f;
                d.LeftHand.IsTracked = d.RightHand.IsTracked = false;
                d.LeftHand.HasArm = d.RightHand.HasArm = false;
                d.TimestampSeconds = _lastBody;
                d.Confidence = 1f;
                d.IsValid = true;
                return true;
            }
        }
    }

    /// <summary>Minimal OSC 1.0 reader: messages and (nested) bundles; int, float, string and bool arguments.</summary>
    public static class Osc
    {
        public static void Parse(byte[] b, int start, int end, Action<string, List<object>> onMessage)
        {
            if (end - start < 4) return;
            if (b[start] == (byte)'#')
            {
                int p = start;
                if (ReadString(b, ref p, end) != "#bundle") return;
                p += 8; // time tag
                while (p + 4 <= end)
                {
                    int size = ReadInt(b, ref p);
                    if (size <= 0 || p + size > end) return;
                    Parse(b, p, p + size, onMessage);
                    p += size;
                }
                return;
            }
            int q = start;
            string address = ReadString(b, ref q, end);
            if (address == null || q >= end) { if (address != null) onMessage(address, new List<object>()); return; }
            string tags = ReadString(b, ref q, end);
            var args = new List<object>();
            if (tags != null && tags.Length > 0 && tags[0] == ',')
            {
                for (int i = 1; i < tags.Length; i++)
                {
                    switch (tags[i])
                    {
                        case 'i': if (q + 4 > end) return; args.Add(ReadInt(b, ref q)); break;
                        case 'f': if (q + 4 > end) return; args.Add(ReadFloat(b, ref q)); break;
                        case 's': args.Add(ReadString(b, ref q, end) ?? string.Empty); break;
                        case 'T': args.Add(true); break;
                        case 'F': args.Add(false); break;
                        default: return; // unknown type: stop rather than misread
                    }
                }
            }
            onMessage(address, args);
        }

        private static string ReadString(byte[] b, ref int p, int end)
        {
            int s = p;
            while (p < end && b[p] != 0) p++;
            if (p >= end) return null;
            string str = Encoding.ASCII.GetString(b, s, p - s);
            p = (p + 4) & ~3; // past the terminator, padded to 4
            if (p > end) p = end;
            return str;
        }

        private static int ReadInt(byte[] b, ref int p)
        {
            int v = (b[p] << 24) | (b[p + 1] << 16) | (b[p + 2] << 8) | b[p + 3];
            p += 4;
            return v;
        }

        private static float ReadFloat(byte[] b, ref int p)
        {
            int i = ReadInt(b, ref p);
            return BitConverter.ToSingle(BitConverter.GetBytes(i), 0);
        }

        // ---- writing (tests and tools) ----
        public static byte[] Message(string address, params object[] args)
        {
            var o = new List<byte>();
            WriteString(o, address);
            var tags = new StringBuilder(",");
            foreach (object a in args) tags.Append(a is int ? 'i' : a is float ? 'f' : a is string ? 's' : a is bool t ? (t ? 'T' : 'F') : '?');
            WriteString(o, tags.ToString());
            foreach (object a in args)
            {
                if (a is int i) WriteInt(o, i);
                else if (a is float f) WriteInt(o, BitConverter.ToInt32(BitConverter.GetBytes(f), 0));
                else if (a is string s) WriteString(o, s);
            }
            return o.ToArray();
        }

        public static byte[] Bundle(params byte[][] messages)
        {
            var o = new List<byte>();
            WriteString(o, "#bundle");
            for (int i = 0; i < 7; i++) o.Add(0);
            o.Add(1);
            foreach (byte[] m in messages) { WriteInt(o, m.Length); o.AddRange(m); }
            return o.ToArray();
        }

        private static void WriteString(List<byte> o, string s)
        {
            o.AddRange(Encoding.ASCII.GetBytes(s));
            int pad = 4 - (s.Length % 4);
            for (int i = 0; i < pad; i++) o.Add(0);
        }

        private static void WriteInt(List<byte> o, int v)
        {
            o.Add((byte)(v >> 24)); o.Add((byte)(v >> 16)); o.Add((byte)(v >> 8)); o.Add((byte)v);
        }
    }
}
