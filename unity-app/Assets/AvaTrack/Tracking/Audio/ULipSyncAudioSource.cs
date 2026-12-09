using AvaTrack.Core.Tracking;
using UnityEngine;
using uLipSync;

namespace AvaTrack.Tracking.Audio
{
    /// <summary>
    /// Audio microphone lip-sync adapter wrapping hecomi/uLipSync (Burst/Jobs MFCC).
    /// Exposes normalized A/I/U/E/O vowel weights and jaw openness via ILipSyncSource.
    /// </summary>
    public sealed class ULipSyncAudioSource : MonoBehaviour, ILipSyncSource
    {
        [SerializeField] private uLipSync.uLipSync _lipSync;
        [SerializeField] private uLipSyncMicrophone _microphone;
        [SerializeField] private float _sensitivity = 1.0f;
        [SerializeField] private float _smoothness = 0.25f;

        private readonly object _lock = new object();
        private float _a, _i, _u, _e, _o, _jawOpen;
        private bool _isRunning;
        private double _lastUpdateRealtime = -999;

        public string SourceId => "uLipSync-Microphone";
        public bool IsRunning => _isRunning;
        public bool IsReceivingData => _isRunning && (Time.realtimeSinceStartupAsDouble - _lastUpdateRealtime) < 0.5;
        public float Sensitivity { get => _sensitivity; set => _sensitivity = Mathf.Clamp(value, 0.1f, 4f); }
        public float Smoothness { get => _smoothness; set => _smoothness = Mathf.Clamp01(value); }

        /// <summary>Volume (after gain) below which the mic counts as silent, 0–0.5.</summary>
        public float Gate { get; set; } = 0.05f;

        /// <summary>Latest input level after gain, 0–1 (for a level meter).</summary>
        public float Level { get; private set; }

        /// <summary>Microphone device names (Unity order).</summary>
        public static string[] DeviceNames() => Microphone.devices;

        /// <summary>Selects the microphone by index (restarts recording if running).</summary>
        public void SetDevice(int index)
        {
            if (_microphone == null) _microphone = GetComponent<uLipSyncMicrophone>();
            if (_microphone != null) _microphone.index = Mathf.Max(0, index);
        }

        private void Awake()
        {
            if (_lipSync == null) _lipSync = GetComponent<uLipSync.uLipSync>();
            if (_microphone == null) _microphone = GetComponent<uLipSyncMicrophone>();
        }

        public void StartSource()
        {
            if (_isRunning) return;

            if (_lipSync == null) _lipSync = gameObject.GetComponent<uLipSync.uLipSync>() ?? gameObject.AddComponent<uLipSync.uLipSync>();
            if (_microphone == null) _microphone = gameObject.GetComponent<uLipSyncMicrophone>() ?? gameObject.AddComponent<uLipSyncMicrophone>();

            _lipSync.onLipSyncUpdate.AddListener(OnLipSyncUpdate);
            _microphone.StartRecord();
            _isRunning = true;
        }

        public void StopSource()
        {
            _isRunning = false;

            if (_lipSync != null)
            {
                _lipSync.onLipSyncUpdate.RemoveListener(OnLipSyncUpdate);
            }
            if (_microphone != null)
            {
                _microphone.StopRecord();
            }

            lock (_lock)
            {
                _a = _i = _u = _e = _o = _jawOpen = 0f;
            }
        }

        public bool TryReadVowelWeights(out float a, out float i, out float u, out float e, out float o, out float jawOpen)
        {
            lock (_lock)
            {
                a = _a;
                i = _i;
                u = _u;
                e = _e;
                o = _o;
                jawOpen = _jawOpen;
                return _isRunning;
            }
        }

        /// <summary>
        /// Public callback compatible with uLipSync's LipSyncUpdateEvent as well as unit tests.
        /// </summary>
        public void OnLipSyncUpdate(LipSyncInfo info)
        {
            float vol = Mathf.Clamp01(info.volume * _sensitivity);
            Level = vol;
            if (vol < Gate) vol = 0f;
            float rawA = 0f, rawI = 0f, rawU = 0f, rawE = 0f, rawO = 0f;

            if (info.phonemeRatios != null && info.phonemeRatios.Count > 0)
            {
                info.phonemeRatios.TryGetValue("A", out rawA);
                info.phonemeRatios.TryGetValue("I", out rawI);
                info.phonemeRatios.TryGetValue("U", out rawU);
                info.phonemeRatios.TryGetValue("E", out rawE);
                info.phonemeRatios.TryGetValue("O", out rawO);

                rawA = Mathf.Clamp01(rawA * vol);
                rawI = Mathf.Clamp01(rawI * vol);
                rawU = Mathf.Clamp01(rawU * vol);
                rawE = Mathf.Clamp01(rawE * vol);
                rawO = Mathf.Clamp01(rawO * vol);
            }
            else if (vol > 0.02f)
            {
                // Fallback when no uLipSync profile is assigned yet: drive A/jaw proportionally to volume.
                rawA = vol;
            }

            float targetJaw = Mathf.Clamp01(Mathf.Max(vol * 0.9f, rawA * 0.95f + rawO * 0.65f + rawE * 0.55f));
            float lerpFactor = 1f - _smoothness * 0.85f;

            lock (_lock)
            {
                _a = Mathf.Lerp(_a, rawA, lerpFactor);
                _i = Mathf.Lerp(_i, rawI, lerpFactor);
                _u = Mathf.Lerp(_u, rawU, lerpFactor);
                _e = Mathf.Lerp(_e, rawE, lerpFactor);
                _o = Mathf.Lerp(_o, rawO, lerpFactor);
                _jawOpen = Mathf.Lerp(_jawOpen, targetJaw, lerpFactor);
                _lastUpdateRealtime = Time.realtimeSinceStartupAsDouble;
            }
        }

        private void OnDestroy()
        {
            StopSource();
        }

        public void Dispose()
        {
            StopSource();
        }
    }
}
