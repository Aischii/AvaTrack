using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using AvaTrack.Core.Tracking;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvaTrack.Tracking.MediaPipe
{
    /// <summary>
    /// Records raw MediaPipe samples (face, pose, hands) to a JSON-lines file for replay: the jitter/lag tests
    /// feed recordings back through <see cref="MediaPipeFrameAssembler"/> and the fusion router. Samples
    /// arrive on MediaPipe threads; <see cref="Flush"/> writes them from the main thread. No images are saved.
    /// </summary>
    public sealed class LandmarkRecorder : IDisposable
    {
        public const string Extension = ".avtrec";
        public const int FormatVersion = 1;

        private readonly ConcurrentQueue<string> _pending = new ConcurrentQueue<string>();
        private readonly StreamWriter _writer;
        private readonly double _maxSeconds;
        private double _firstStamp = double.NaN;
        private int _count;

        public string Path { get; }
        public bool IsFull { get; private set; }
        public int SampleCount => _count;

        /// <param name="maxSeconds">Recording length; <see cref="double.PositiveInfinity"/> for the debug log.</param>
        public LandmarkRecorder(string path, double maxSeconds = 20.0)
        {
            Path = path;
            _maxSeconds = maxSeconds;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            _writer = new StreamWriter(path, false, new UTF8Encoding(false));
            _writer.WriteLine(JsonConvert.SerializeObject(new { kind = "header", version = FormatVersion, created = DateTime.UtcNow.ToString("o") }));
        }

        public static string DefaultFolder =>
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AvaTrack", "Recordings");

        /// <summary>Logs what the avatar received this tick (after fusion, filtering and stabilisation).</summary>
        public void AddOutput(double t, UnifiedFaceFrame face, UnifiedUpperBodyFrame body)
        {
            if (IsFull) return;
            var o = new JObject { ["kind"] = "out", ["t"] = t };
            if (face != null && face.IsValid)
            {
                o["head"] = Q(face.HeadRotation);
                o["headPos"] = new JArray(face.HeadPosition.x, face.HeadPosition.y, face.HeadPosition.z);
                o["w"] = new JArray(face.Blendshapes);
            }
            if (body != null && body.IsValid)
            {
                o["spine"] = Q(body.SpineRotation);
                o["lArm"] = new JArray(Q(body.LeftUpperArmRotation), Q(body.LeftLowerArmRotation), body.LeftArmVisibility);
                o["rArm"] = new JArray(Q(body.RightUpperArmRotation), Q(body.RightLowerArmRotation), body.RightArmVisibility);
                o["lHand"] = Hand(body.LeftHand);
                o["rHand"] = Hand(body.RightHand);
            }
            _pending.Enqueue(o.ToString(Formatting.None));
        }

        /// <summary>Logs a one-line event (tracking started, model fallback, calibration…).</summary>
        public void AddEvent(double t, string message, object data = null)
        {
            var o = new JObject { ["kind"] = "event", ["t"] = t, ["msg"] = message };
            if (data != null) o["data"] = JToken.FromObject(data);
            _pending.Enqueue(o.ToString(Formatting.None));
        }

        private static JArray Q(Quaternion q) => new JArray(Math.Round(q.x, 5), Math.Round(q.y, 5), Math.Round(q.z, 5), Math.Round(q.w, 5));

        private static JToken Hand(HandPoseFrame h)
        {
            if (h == null || !h.IsTracked) return JValue.CreateNull();
            var fingers = new JArray();
            foreach (Quaternion q in h.FingerRotations) fingers.Add(Q(q));
            return new JObject { ["c"] = h.Confidence, ["wt"] = h.Weight, ["wrist"] = Q(h.WristRotation), ["f"] = fingers };
        }

        public void Add(FaceSample s)
        {
            if (s == null || !Accept(s.t)) return;
            Enqueue("face", s.t, new { w = s.weights, m = s.matrix, k = s.points != null ? Flat(s.points) : null });
            Interlocked.Increment(ref _faceSamples);
        }

        public void Add(PoseSample s)
        {
            if (s == null || !Accept(s.t)) return;
            Enqueue("pose", s.t, new { p = Flat(s.world), v = s.visibility, i = s.image != null ? Flat(s.image) : null });
            Interlocked.Increment(ref _poseSamples);
        }

        public void Add(HandsSample s)
        {
            if (s == null || !Accept(s.t)) return;
            var hands = new List<object>();
            foreach (HandSample h in s.hands)
            {
                hands.Add(new { l = h.label, s = h.score, p = Flat(h.world), wi = new[] { h.wristImage.x, h.wristImage.y, h.wristImage.z },
                    mi = new[] { h.middleImage.x, h.middleImage.y, h.middleImage.z }, tc = h.tipsCut ? 1 : 0 });
            }
            Enqueue("hands", s.t, new { h = hands });
            Interlocked.Increment(ref _handSamples);
        }

        private int _faceSamples, _poseSamples, _handSamples;

        /// <summary>Samples received per stream since the last call (for the per-second stats line).</summary>
        public (int face, int pose, int hands) TakeCounts() =>
            (Interlocked.Exchange(ref _faceSamples, 0), Interlocked.Exchange(ref _poseSamples, 0), Interlocked.Exchange(ref _handSamples, 0));

        public static string DebugLogFolder =>
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AvaTrack", "Logs");

        private bool Accept(double t)
        {
            if (IsFull) return false;
            if (double.IsNaN(_firstStamp)) _firstStamp = t;
            if (t - _firstStamp > _maxSeconds)
            {
                IsFull = true;
                return false;
            }
            return true;
        }

        private void Enqueue(string kind, double t, object data)
        {
            var o = JObject.FromObject(data);
            o["kind"] = kind;
            o["t"] = t;
            _pending.Enqueue(o.ToString(Formatting.None));
        }

        /// <summary>Writes queued samples. Call from the main thread.</summary>
        public void Flush()
        {
            while (_pending.TryDequeue(out string line))
            {
                _writer.WriteLine(line);
                _count++;
            }
            _writer.Flush();
        }

        public void Dispose()
        {
            Flush();
            _writer.Dispose();
        }

        private static float[] Flat(Vector3[] pts)
        {
            var f = new float[pts.Length * 3];
            for (int i = 0; i < pts.Length; i++) { f[i * 3] = pts[i].x; f[i * 3 + 1] = pts[i].y; f[i * 3 + 2] = pts[i].z; }
            return f;
        }

        // ---- Reading -------------------------------------------------------------------------------

        /// <summary>One recorded sample: exactly one of Face / Pose / Hands is set.</summary>
        public sealed class Entry
        {
            public double T;
            public FaceSample Face;
            public PoseSample Pose;
            public HandsSample Hands;
        }

        public static List<Entry> Load(string path)
        {
            var entries = new List<Entry>();
            // Shared read: the app may still be writing this log.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JObject o = JObject.Parse(line);
                string kind = (string)o["kind"];
                double t = (double?)o["t"] ?? 0;
                switch (kind)
                {
                    case "face":
                        var face = new FaceSample { t = t, weights = o["w"].ToObject<float[]>(), matrix = o["m"]?.Type == JTokenType.Null ? null : o["m"]?.ToObject<float[]>() };
                        if (o["k"] != null && o["k"].Type == JTokenType.Array)
                        {
                            face.points = new Vector3[FaceKit.KeyIndices.Length];
                            Unflat(o["k"].ToObject<float[]>(), face.points);
                        }
                        entries.Add(new Entry { T = t, Face = face });
                        break;
                    case "pose":
                        var pose = new PoseSample { t = t, visibility = o["v"].ToObject<float[]>() };
                        Unflat(o["p"].ToObject<float[]>(), pose.world);
                        if (o["i"] != null && o["i"].Type == JTokenType.Array)
                        {
                            pose.image = new Vector3[33];
                            Unflat(o["i"].ToObject<float[]>(), pose.image);
                        }
                        entries.Add(new Entry { T = t, Pose = pose });
                        break;
                    case "hands":
                        var hands = new HandsSample { t = t };
                        foreach (JToken h in o["h"])
                        {
                            var hand = new HandSample { label = (string)h["l"], score = (float)h["s"] };
                            Unflat(h["p"].ToObject<float[]>(), hand.world);
                            float[] wi = h["wi"].ToObject<float[]>();
                            hand.wristImage = new Vector3(wi[0], wi[1], wi[2]);
                            if (h["mi"] != null)
                            {
                                float[] mi = h["mi"].ToObject<float[]>();
                                hand.middleImage = new Vector3(mi[0], mi[1], mi[2]);
                            }
                            hand.tipsCut = h["tc"] != null && (int)h["tc"] == 1;
                            hands.hands.Add(hand);
                        }
                        entries.Add(new Entry { T = t, Hands = hands });
                        break;
                }
            }
            entries.Sort((a, b) => a.T.CompareTo(b.T));
            return entries;
        }

        private static void Unflat(float[] f, Vector3[] pts)
        {
            for (int i = 0; i < pts.Length && i * 3 + 2 < f.Length; i++) pts[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
        }
    }
}
