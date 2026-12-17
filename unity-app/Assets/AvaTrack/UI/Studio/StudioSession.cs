using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AvaTrack.Avatars;
using AvaTrack.Core.Mocap;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Outputs;
using AvaTrack.Core.Tracking;
using AvaTrack.Outputs;
using AvaTrack.Tracking.Audio;
using AvaTrack.Tracking.Calibration;
using AvaTrack.Tracking.Fusion;
using AvaTrack.Tracking.IFacialMocap;
using AvaTrack.Tracking.MediaPipe;
using AvaTrack.Tracking.OpenSeeFace;
using AvaTrack.Tracking.Vmc;
using UnityEngine;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// The app's composition root: owns the avatar host, the tracking sources and fusion router, the capture
    /// rig and the outputs, and exposes them as plain commands for the UI. Holds no UI references, so it can be
    /// driven by tests, hotkeys or (later) VMC/OSC.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class StudioSession : MonoBehaviour
    {
        private const string RecentKey = "AvaTrack.RecentAvatars";
        private const string LibraryFolderKey = "AvaTrack.LibraryFolder";
        private const int MaxRecent = 5;

        [SerializeField] private Camera _viewportCamera;
        [SerializeField] private CaptureRig _captureRig;
        [SerializeField] private SpoutOutputSink _spout;
        [SerializeField] private AvaTrackAvatarHost _host;
        [SerializeField] private MediaPipeTrackingSource _webcam;

        private readonly UnifiedFaceFrame _face = new UnifiedFaceFrame();
        private readonly UnifiedUpperBodyFrame _body = new UnifiedUpperBodyFrame();
        private readonly PngCaptureService _png = new PngCaptureService();
        private readonly CalibrationController _calibration = new CalibrationController();
        private readonly DesktopOverlayController _overlay = new DesktopOverlayController();
        private readonly UnifiedFaceFrame _photoFace = new UnifiedFaceFrame();
        private readonly UnifiedUpperBodyFrame _photoBody = new UnifiedUpperBodyFrame();
        private readonly HashSet<string> _activeExpressions = new HashSet<string>();

        private IFacialMocapUdpSource _iphone;
        private TrackingFusionRouter _router;
        private MotionStylePreset _motionStyle = MotionStylePreset.Normal;
        private ResponsivenessPreset _responsiveness = ResponsivenessPreset.Snappy;
        private bool _away;
        private StudioCameraController _cameraController;
        private float _viewSaveAt = -1f;

        /// <summary>Raised whenever anything the UI shows has changed.</summary>
        public event Action Changed;

        /// <summary>Raised after an avatar finished loading successfully.</summary>
        public event Action AvatarLoaded;

        /// <summary>Raised for each new status message (shown as a toast). The bool is true for errors.</summary>
        public event Action<string, bool> StatusRaised;

        /// <summary>Viewport orbit camera (pan / zoom / orbit). Outputs follow it.</summary>
        public StudioCameraController CameraController
        {
            get
            {
                if (_cameraController == null && _viewportCamera != null)
                {
                    _cameraController = new StudioCameraController(_viewportCamera);
                    _cameraController.ViewChanged += OnViewChanged;
                }
                return _cameraController;
            }
        }

        public Camera ViewportCamera => _viewportCamera;
        public CaptureRig CaptureRig => _captureRig;
        public AvaTrackAvatarHost Host => _host;

        public bool IsLoading { get; private set; }
        public bool HasAvatar => _host != null && _host.IsLoaded;
        public string AvatarName => HasAvatar ? _host.Current.DisplayName : string.Empty;
        public string AvatarPath { get; private set; } = string.Empty;

        public bool IsTracking => _router != null;
        public TrackingSourceMode TrackingMode { get; private set; } = TrackingSourceMode.WebcamOnly;
        public bool IsReceivingTracking =>
            IsTracking && ((_webcam != null && _webcam.IsReceivingData) || (_iphone != null && _iphone.IsReceivingData));
        public bool IsCalibrating => _calibration.IsQuickCalibrating;
        public float CalibrationProgress => _calibration.CalibrationProgress01;
        public string IPhoneEndpoint => $"{IFacialMocapUdpSource.GetLocalIPv4Address()}:{IFacialMocapUdpSource.DefaultPort}";

        public bool IsSpoutActive => _spout != null && _spout.IsActive;
        public bool SpoutSupported => _spout != null && _spout.IsSupported;

        public string LastCapturePath { get; private set; } = string.Empty;
        public string StatusMessage { get; private set; } = "Ready";
        public bool StatusIsError { get; private set; }

        public void Configure(Camera viewport, CaptureRig rig, SpoutOutputSink spout, AvaTrackAvatarHost host,
            MediaPipeTrackingSource webcam)
        {
            _viewportCamera = viewport;
            _captureRig = rig;
            _spout = spout;
            _host = host;
            _webcam = webcam;
        }

        /// <summary>Lighting and toon-material look (Look card).</summary>
        public StudioLook Look { get; } = new StudioLook();
        private bool _lookReady;

        /// <summary>Creates the look lights once (safe to call repeatedly).</summary>
        public void EnsureLook()
        {
            if (_lookReady) return;
            _lookReady = true;
            Look.Setup();
        }

        // ---- Avatar ---------------------------------------------------------------------------

        /// <summary>Human-readable face tier for the setup checklist badge.</summary>
        /// <summary>Face mode choices: profile value and label.</summary>
        public static readonly string[] FaceModeValues = { "Auto", "VrmDefault", "PerfectSync", "Vrcft" };
        public static readonly string[] FaceModeLabels = { "Auto (detected)", "Standard", "Perfect Sync (ARKit 52)", "VRCFT (Unified Expressions)" };

        public int FaceModeIndex
        {
            get
            {
                if (!HasAvatar || _host.Profile == null) return 0;
                return Mathf.Max(0, System.Array.FindIndex(FaceModeValues, v => string.Equals(v, _host.Profile.faceMapping.modeOverride, System.StringComparison.OrdinalIgnoreCase)));
            }
        }

        /// <summary>Forces a face mode for this avatar (saved). A mode the avatar can't do falls back to the detected one.</summary>
        public void SetFaceMode(int index)
        {
            if (!HasAvatar || _host.Profile == null) return;
            _host.Profile.faceMapping.modeOverride = FaceModeValues[Mathf.Clamp(index, 0, FaceModeValues.Length - 1)];
            _host.ApplyProfile();
            _host.SaveProfile();
            Changed?.Invoke();
        }

        /// <summary>What the avatar supports, e.g. "Standard · Perfect Sync · VRCFT".</summary>
        public string SupportedFaceModes
        {
            get
            {
                if (!HasAvatar) return string.Empty;
                FaceTrackingCapability t = _host.Current.SupportedFaceTiers;
                var parts = new System.Collections.Generic.List<string>();
                if ((t & FaceTrackingCapability.VrmDefault) != 0) parts.Add("Standard");
                if ((t & FaceTrackingCapability.PerfectSync) != 0) parts.Add("Perfect Sync");
                if ((t & FaceTrackingCapability.Vrcft) != 0) parts.Add("VRCFT");
                return string.Join(" · ", parts);
            }
        }

        public string FaceTierLabel
        {
            get
            {
                if (!HasAvatar) return string.Empty;
                FaceTrackingCapability tier = _host.Current.ActiveFaceTier;
                if ((tier & FaceTrackingCapability.PerfectSync) != 0) return "Perfect Sync (52)";
                if ((tier & FaceTrackingCapability.Vrcft) != 0) return "VRCFT";
                if ((tier & FaceTrackingCapability.VrmDefault) != 0) return "Standard expressions";
                return "No face shapes";
            }
        }

        /// <summary>The avatar library folder picked on the start menu ("" when none).</summary>
        public string LibraryFolder
        {
            get => PlayerPrefs.GetString(LibraryFolderKey, string.Empty);
            set
            {
                PlayerPrefs.SetString(LibraryFolderKey, value ?? string.Empty);
                PlayerPrefs.Save();
            }
        }

        /// <summary>Recent avatar paths as stored, including ones that no longer exist.</summary>
        public IReadOnlyList<string> RecentAvatarsRaw
        {
            get
            {
                var list = new List<string>();
                foreach (string p in PlayerPrefs.GetString(RecentKey, string.Empty).Split('\n'))
                {
                    if (!string.IsNullOrWhiteSpace(p)) list.Add(p);
                }
                return list;
            }
        }

        /// <summary>
        /// "Use last avatar": the most recent avatar that still exists. <paramref name="missingName"/> names the
        /// last-used file when it was moved or deleted and an older one was picked instead.
        /// </summary>
        public string ResolveLastAvatar(out string missingName)
        {
            missingName = null;
            IReadOnlyList<string> raw = RecentAvatarsRaw;
            for (int i = 0; i < raw.Count; i++)
            {
                if (File.Exists(raw[i]))
                {
                    if (i > 0) missingName = Path.GetFileName(raw[0]);
                    return raw[i];
                }
            }
            if (raw.Count > 0) missingName = Path.GetFileName(raw[0]);
            return null;
        }

        /// <summary>Shows or hides the loaded avatar (hidden while the start menu is open).</summary>
        public void SetAvatarVisible(bool visible)
        {
            if (HasAvatar && _host.Current.RootObject != null)
            {
                _host.Current.RootObject.SetActive(visible);
            }
        }

        public IReadOnlyList<string> RecentAvatars
        {
            get
            {
                string raw = PlayerPrefs.GetString(RecentKey, string.Empty);
                var list = new List<string>();
                foreach (string p in raw.Split('\n'))
                {
                    if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) list.Add(p);
                }
                return list;
            }
        }

        public async Task<bool> LoadAvatarAsync(string path)
        {
            if (IsLoading) return false;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                SetStatus($"File not found: {path}", true);
                return false;
            }

            IsLoading = true;
            SetStatus($"Loading {Path.GetFileName(path)}…", false);
            try
            {
                StopMotionRecording(); // a recording belongs to one avatar
                await _host.LoadAsync(path);
                AvatarPath = path;
                EnsureLook();
                Look.OnAvatarLoaded(_host.Current?.RootObject);
                RememberRecent(path);
                if (CameraController == null || !CameraController.TryRestore(_host.Profile?.camera))
                {
                    FrameAvatar();
                }
                _captureRig?.SyncToFollowCamera();
                SetStatus($"Loaded {AvatarName}", false);
                AvatarLoaded?.Invoke();
                return true;
            }
            catch (Exception ex)
            {
                string message = FormatAvatarLoadError(path, ex, HasAvatar);
                SetStatus(message, true);
                Debug.LogWarning($"[StudioSession] Failed to load '{path}': {ex.Message}");
                return false;
            }
            finally
            {
                IsLoading = false;
                Changed?.Invoke();
            }
        }

        private static string FormatAvatarLoadError(string path, Exception ex, bool keptPrevious)
        {
            string file = Path.GetFileName(path);
            string reason;
            if (ex is AvaTrackArchiveException)
            {
                reason = $"\"{file}\" is damaged or not a valid .avatrack bundle";
            }
            else if (ex is NotSupportedException)
            {
                reason = $"\"{file}\" is not supported — pick a .vrm or .avatrack file";
            }
            else if (ex is FileNotFoundException || ex is IOException)
            {
                reason = $"Could not read \"{file}\" ({ex.Message})";
            }
            else
            {
                reason = $"\"{file}\" failed to load ({ex.Message})";
            }

            return keptPrevious ? $"{reason}. Your previous avatar is still loaded." : $"{reason}.";
        }

        /// <summary>Auto-frames the avatar and forgets any saved custom view (double-click / Reset view).</summary>
        public void ResetView()
        {
            FrameAvatar();
            SaveView();
            SetStatus("View reset", false);
            Changed?.Invoke();
        }

        /// <summary>Points the viewport (and therefore every output) at the avatar's head and shoulders.</summary>
        public void FrameAvatar()
        {
            if (!HasAvatar || _viewportCamera == null) return;

            GameObject root = _host.Current.RootObject;
            Animator animator = _host.Current.HumanoidAnimator;
            Transform head = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;

            Vector3 target;
            float frameHeight;
            if (head != null)
            {
                // Bust shot: the head bone sits at the skull base, the crown is ~1/6 of the height above it.
                // Keep a little headroom above the crown and cut around mid-chest.
                float height = Mathf.Max(0.5f, head.position.y - root.transform.position.y);
                frameHeight = height * 0.5f;
                float frameTop = head.position.y + height * 0.2f;
                target = new Vector3(head.position.x, frameTop - frameHeight * 0.5f, head.position.z);
            }
            else
            {
                Bounds b = RendererBounds(root);
                frameHeight = b.size.y * 1.1f;
                target = b.center;
            }

            const float fov = 28f;
            float distance = frameHeight * 0.5f / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            Vector3 forward = root.transform.forward;
            CameraController.SetPose(target + forward * distance, Quaternion.LookRotation(-forward, Vector3.up),
                distance, fov, isCustom: false);
            _captureRig?.SyncToFollowCamera();
        }

        private static Bounds RendererBounds(GameObject root)
        {
            Renderer[] renderers = root.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return new Bounds(root.transform.position + Vector3.up, Vector3.one);
            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
            return b;
        }

        private void RememberRecent(string path)
        {
            var list = new List<string>(RecentAvatars);
            list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, path);
            if (list.Count > MaxRecent) list.RemoveRange(MaxRecent, list.Count - MaxRecent);
            PlayerPrefs.SetString(RecentKey, string.Join("\n", list));
            PlayerPrefs.Save();
        }

        // ---- Tracking -------------------------------------------------------------------------

        public void StartTracking(TrackingSourceMode mode)
        {
            StopTracking(notify: false);
            TrackingMode = mode;
            LogEvent("tracking start", new { mode = mode.ToString() });

            try
            {
                bool useWebcam = mode != TrackingSourceMode.IPhoneOnly;
                bool useIphone = mode != TrackingSourceMode.WebcamOnly;
                bool light = useWebcam && TrackerMode == TrackerMode.Light && OpenSeeFaceSource.Available;

                if (light)
                {
                    _osf = new OpenSeeFaceSource
                    {
                        CameraName = _webcam != null ? _webcam.RequestedDeviceName : null,
                        Mirror = MirrorTracking,
                    };
                    _osf.StartSource();
                }
                else if (useWebcam && _webcam != null)
                {
                    ApplyCameraSettings(restart: false);
                    ApplyArmRatios();
                    _webcam.Mode = TrackerMode;
                    _webcam.Notice -= OnTrackerNotice;
                    _webcam.Notice += OnTrackerNotice;
                    _webcam.StartSource();
                }
                if (useIphone)
                {
                    _iphone = new IFacialMocapUdpSource();
                    _iphone.StartSource();
                }

                ApplySavedExpressionRange();
                ILipSyncSource mic = StartMic();
                if (mode == TrackingSourceMode.Hybrid && VmcEnabled)
                {
                    _vmc = new VmcReceiver(VmcPort);
                    _vmc.StartSource();
                }
                _router = new TrackingFusionRouter(
                    light ? _osf : useWebcam ? (IFaceTrackingSource)_webcam : null,
                    _iphone,
                    light ? null : useWebcam ? _webcam : null,
                    mic,
                    _calibration)
                {
                    ActiveMode = mode,
                    MotionStyle = _motionStyle,
                    Responsiveness = _responsiveness,
                    IsAwayModeActive = _away,
                    FaceStrength = FaceStrength,
                    HeadRange = HeadRange,
                    LipSyncMode = mic != null ? LipSyncBlendMode.VowelBlend : LipSyncBlendMode.Disabled,
                    VmcFace = _vmc,
                    VmcBody = _vmc,
                    AutoRezero = AutoRezero,
                };

                _autoCalibrateAt = -1f;
                _autoCalibratePending = true;
                _trackingStartedAt = Time.realtimeSinceStartupAsDouble;
                SetStatus(mode == TrackingSourceMode.WebcamOnly
                    ? "Webcam tracking started"
                    : $"Tracking started — point iFacialMocap at {IPhoneEndpoint}", false);
            }
            catch (Exception ex)
            {
                StopTracking(notify: false);
                SetStatus("Could not start tracking: " + ex.Message, true);
                Debug.LogException(ex);
            }

            Changed?.Invoke();
        }

        private bool _iphoneEverReceived;
        private bool _iphoneDisconnected;
        private double _iphoneLastSeen = -999;

        public bool IsIPhoneDisconnected => _iphoneDisconnected;

        /// <summary>
        /// Tracks iFacialMocap Wi-Fi dropouts and reconnects, raising clear status toasts on state transitions.
        /// </summary>
        public void TickIPhoneWatchdog(double nowSeconds, bool iphoneReceiving)
        {
            if (iphoneReceiving)
            {
                _iphoneEverReceived = true;
                _iphoneLastSeen = nowSeconds;
                if (_iphoneDisconnected)
                {
                    _iphoneDisconnected = false;
                    SetStatus("iPhone reconnected", false);
                    Changed?.Invoke();
                }
                return;
            }

            if (_iphoneEverReceived && !_iphoneDisconnected && (nowSeconds - _iphoneLastSeen) > 2.5)
            {
                _iphoneDisconnected = true;
                SetStatus(TrackingMode == TrackingSourceMode.IPhoneOnly
                    ? "iPhone connection lost — waiting for iFacialMocap…"
                    : "iPhone connection lost — using webcam", true);
                Changed?.Invoke();
            }
        }

        private void ResetIPhoneWatchdog()
        {
            _iphoneEverReceived = false;
            _iphoneDisconnected = false;
            _iphoneLastSeen = -999;
        }

        public void StopTracking() => StopTracking(notify: true);

        private void StopTracking(bool notify)
        {
            if (_router != null) LogEvent("tracking stop");
            _router = null;
            ResetIPhoneWatchdog();
            CancelExpressionCapture();
            StopMic();
            _vmc?.Dispose();
            _vmc = null;
            _osf?.Dispose();
            _osf = null;
            if (_webcam != null && _webcam.IsRunning) _webcam.StopSource();
            if (_iphone != null)
            {
                _iphone.Dispose();
                _iphone = null;
            }

            if (notify)
            {
                SetStatus("Tracking stopped", false);
                Changed?.Invoke();
            }
        }

        /// <summary>Global expression hotkeys for the loaded avatar, plus app-wide re-center / clear keys.</summary>
        public ExpressionHotkeys Hotkeys
        {
            get
            {
                if (_hotkeys != null) return _hotkeys;
                _hotkeys = new ExpressionHotkeys();
                foreach (string id in ExpressionHotkeys.ActionIds)
                {
                    if (PlayerPrefs.HasKey("AvaTrack.Hotkey" + id)) _hotkeys.Global[id] = PlayerPrefs.GetString("AvaTrack.Hotkey" + id);
                }
                _hotkeys.GlobalAction += OnHotkeyAction;
                return _hotkeys;
            }
        }
        private ExpressionHotkeys _hotkeys;

        private void OnHotkeyAction(string id)
        {
            if (id == null)
            {
                foreach (var kv in _hotkeys.Global) PlayerPrefs.SetString("AvaTrack.Hotkey" + kv.Key, kv.Value);
                PlayerPrefs.Save();
                return;
            }
            if (id == ExpressionHotkeys.Recenter) Recenter();
            else if (id == ExpressionHotkeys.ClearExpressions)
            {
                _activeExpressions.Clear();
                SetStatus("Expressions cleared", false);
            }
            else if (id == ExpressionHotkeys.RecordMotion) ToggleMotionRecording();
            else if (id == ExpressionHotkeys.ToggleOverlayClickThrough && IsDesktopOverlayActive) ToggleOverlayClickThrough();
            Changed?.Invoke();
        }

        /// <summary>Re-zeroes head and body to the current pose (no countdown).</summary>
        public void Recenter()
        {
            if (_router == null) return;
            _router.RecenterRequested = true;
            LogEvent("recenter");
            SetStatus("Re-centered", false);
        }

        public bool AutoRezero
        {
            get => PlayerPrefs.GetInt("AvaTrack.AutoRezero", 0) == 1;
            set { PlayerPrefs.SetInt("AvaTrack.AutoRezero", value ? 1 : 0); if (_router != null) _router.AutoRezero = value; }
        }

        private double _trackingStartedAt;
        private OpenSeeFaceSource _osf;

        /// <summary>Light mode status, or null when OpenSeeFace is not running.</summary>
        public string LightTrackerStatus =>
            _osf == null ? null :
            _osf.Error ?? (_osf.IsReceivingData ? $"OpenSeeFace · {_osf.PacketsPerSecond:0} faces/s" : "OpenSeeFace is starting (a few seconds)…");

        private readonly List<string> _cameraWarningsCache = new List<string>();

        /// <summary>Plain-language problems with the running webcam (empty when fine or off).</summary>
        public List<string> CameraWarnings
        {
            get
            {
                if (_router == null || _webcam == null || !_webcam.IsRunning)
                {
                    _cameraWarningsCache.Clear();
                    return _cameraWarningsCache;
                }
                if (_webcam.IsCameraDisconnected)
                {
                    _cameraWarningsCache.Clear();
                    _cameraWarningsCache.Add("Webcam disconnected — waiting for it to plug back in.");
                    return _cameraWarningsCache;
                }
                return CameraDiagnostics.Warnings(_webcam.ActiveDeviceName, _webcam.HasVideo ? _webcam.Brightness : -1f,
                    _webcam.CameraFps, _webcam.PromisedFps, Time.realtimeSinceStartupAsDouble - _trackingStartedAt);
            }
        }

        // ---- VMC receive ----
        private VmcReceiver _vmc;
        public bool VmcEnabled
        {
            get => PlayerPrefs.GetInt("AvaTrack.Vmc", 1) == 1;
            set { PlayerPrefs.SetInt("AvaTrack.Vmc", value ? 1 : 0); RestartIfTracking(); }
        }
        public int VmcPort
        {
            get => PlayerPrefs.GetInt("AvaTrack.VmcPort", VmcReceiver.DefaultPort);
            set { PlayerPrefs.SetInt("AvaTrack.VmcPort", Mathf.Clamp(value, 1024, 65535)); RestartIfTracking(); }
        }
        public string VmcStatus =>
            !VmcEnabled ? "Off" :
            _vmc == null ? (IsTracking ? "Only in Auto source" : $"Waiting for tracking to start (port {VmcPort})") :
            _vmc.Error != null ? _vmc.Error :
            _vmc.HasFreshFace || _vmc.HasFreshBody ? $"Receiving on port {VmcPort}: " + (_vmc.HasFreshFace ? "face" : "") + (_vmc.HasFreshFace && _vmc.HasFreshBody ? " + " : "") + (_vmc.HasFreshBody ? "body" : "") :
            $"Listening on port {VmcPort}, nothing received yet";

        private void RestartIfTracking()
        {
            if (!IsTracking) return;
            TrackingSourceMode m = TrackingMode;
            StopTracking(notify: false);
            StartTracking(m);
        }

        // ---- Expression capture (per person) ----------------------------------------------------

        private const string FacePeaksKey = "AvaTrack.FacePeaks";
        private ExpressionCapture _capture;

        public ExpressionCapture ExpressionCaptureRun => _capture;
        public bool IsCapturingExpressions => _capture != null && _capture.IsRunning;
        public bool HasExpressionRange => ExpressionCapture.Deserialize(PlayerPrefs.GetString(FacePeaksKey, string.Empty)) != null;

        /// <summary>Starts the guided expression capture (tracking must be running with a face).</summary>
        public bool StartExpressionCapture()
        {
            if (_router == null) { SetStatus("Start tracking before capturing expressions", true); return false; }
            _capture = new ExpressionCapture();
            _capture.Begin(Time.realtimeSinceStartupAsDouble);
            _router.Capture = _capture;
            LogEvent("expression capture start");
            Changed?.Invoke();
            return true;
        }

        public void CancelExpressionCapture()
        {
            if (_capture == null) return;
            _capture.Cancel();
            if (_router != null) _router.Capture = null;
            _capture = null;
            Changed?.Invoke();
        }

        private void FinishExpressionCaptureIfDone()
        {
            if (_capture == null || !_capture.IsDone) return;
            PlayerPrefs.SetString(FacePeaksKey, ExpressionCapture.Serialize(_capture.Peaks));
            PlayerPrefs.Save();
            ApplySavedExpressionRange();
            if (_router != null) _router.Capture = null;
            _capture = null;
            LogEvent("expression capture done");
            SetStatus("Expressions captured — your face now reaches the avatar's full range", false);
            Changed?.Invoke();
        }

        /// <summary>Forgets the captured expression range (back to the full 0–1 range per shape).</summary>
        public void ResetExpressionRange()
        {
            PlayerPrefs.DeleteKey(FacePeaksKey);
            for (int i = 0; i < _calibration.Data.ObservedFaceMax.Length; i++) _calibration.Data.ObservedFaceMax[i] = 1f;
            Changed?.Invoke();
        }

        private void ApplySavedExpressionRange()
        {
            float[] peaks = ExpressionCapture.Deserialize(PlayerPrefs.GetString(FacePeaksKey, string.Empty));
            if (peaks != null) ExpressionCapture.ApplyPeaks(peaks, _calibration.Data);
        }

        // ---- Microphone lip sync ------------------------------------------------------------------

        private const string MicOnKey = "AvaTrack.MicLipSync", MicDeviceKey = "AvaTrack.MicDevice",
            MicGainKey = "AvaTrack.MicGain", MicGateKey = "AvaTrack.MicGate";
        private ULipSyncAudioSource _mic;

        public bool MicLipSync
        {
            get => PlayerPrefs.GetInt(MicOnKey, 1) == 1;
            set
            {
                PlayerPrefs.SetInt(MicOnKey, value ? 1 : 0);
                if (_router == null) return;
                if (value) { ILipSyncSource m = StartMic(); _router.LipSyncMode = m != null ? LipSyncBlendMode.VowelBlend : LipSyncBlendMode.Disabled; }
                else { _router.LipSyncMode = LipSyncBlendMode.Disabled; StopMic(); }
                Changed?.Invoke();
            }
        }

        public string[] MicDevices => ULipSyncAudioSource.DeviceNames();
        public int MicDeviceIndex
        {
            get => Mathf.Clamp(PlayerPrefs.GetInt(MicDeviceKey, 0), 0, Mathf.Max(0, MicDevices.Length - 1));
            set { PlayerPrefs.SetInt(MicDeviceKey, value); if (_mic != null) { _mic.SetDevice(value); } }
        }
        public float MicGain { get => PlayerPrefs.GetFloat(MicGainKey, 1f); set { PlayerPrefs.SetFloat(MicGainKey, value); if (_mic != null) _mic.Sensitivity = value; } }
        public float MicGate { get => PlayerPrefs.GetFloat(MicGateKey, 0.05f); set { PlayerPrefs.SetFloat(MicGateKey, value); if (_mic != null) _mic.Gate = value; } }
        public float MicLevel => _mic != null && _mic.IsRunning ? _mic.Level : 0f;
        public bool MicRunning => _mic != null && _mic.IsRunning;

        private ILipSyncSource StartMic()
        {
            if (!MicLipSync || MicDevices.Length == 0) return null;
            if (_mic == null) _mic = FindFirstObjectByType<ULipSyncAudioSource>();
            if (_mic == null)
            {
                var go = new GameObject("Lip Sync");
                go.AddComponent<AudioSource>();
                var micComp = go.AddComponent<uLipSync.uLipSyncMicrophone>();
                micComp.isAutoStart = false;
                go.AddComponent<uLipSync.uLipSync>().outputSoundGain = 0f;
                _mic = go.AddComponent<ULipSyncAudioSource>();
            }
            try
            {
                _mic.SetDevice(MicDeviceIndex);
                _mic.Sensitivity = MicGain;
                _mic.Gate = MicGate;
                _mic.StartSource();
                return _mic;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[StudioSession] Mic lip sync unavailable: " + ex.Message);
                return null;
            }
        }

        private void StopMic()
        {
            if (_mic != null && _mic.IsRunning) _mic.StopSource();
        }

        /// <summary>1-click calibrate: hold a neutral pose for 3 seconds.</summary>
        public void Calibrate()
        {
            if (!IsTracking)
            {
                SetStatus("Start tracking before calibrating", true);
                Changed?.Invoke();
                return;
            }

            _calibration.BeginQuickCalibration(Time.realtimeSinceStartupAsDouble);
            LogEvent("calibration start");
            SetStatus("Calibrating — look at the camera and hold still", false);
            Changed?.Invoke();
        }

        public bool AwayMode
        {
            get => _away;
            set
            {
                _away = value;
                if (_router != null) _router.IsAwayModeActive = value;
                LogEvent("away " + (value ? "on" : "off"));
                SetStatus(value ? "Away mode on" : "Away mode off", false);
                Changed?.Invoke();
            }
        }

        public MotionStylePreset MotionStyle
        {
            get => _motionStyle;
            set
            {
                _motionStyle = value;
                if (_router != null) _router.MotionStyle = value;
                Changed?.Invoke();
            }
        }

        public ResponsivenessPreset Responsiveness
        {
            get => _responsiveness;
            set
            {
                _responsiveness = value;
                if (_router != null) _router.Responsiveness = value;
                Changed?.Invoke();
            }
        }

        public bool MirrorTracking
        {
            get => _webcam == null || _webcam.MirrorTracking;
            set
            {
                if (_webcam != null) _webcam.MirrorTracking = value;
                if (_osf != null) _osf.Mirror = value;
                Changed?.Invoke();
            }
        }

        // ---- Face strength --------------------------------------------------------------------

        private const string FaceStrengthKey = "AvaTrack.FaceStrength";
        private bool _autoCalibratePending;

        // ---- Calibration wizard state (per person, shared by all avatars) --------------------------
        private const string WizardDoneKey = "AvaTrack.CalibrationWizardDone";
        private const string UpperArmKey = "AvaTrack.UpperArmRatio";
        private const string LowerArmKey = "AvaTrack.LowerArmRatio";

        /// <summary>True once the calibration wizard has been completed (or skipped) on this PC.</summary>
        public bool WizardDone
        {
            get => PlayerPrefs.GetInt(WizardDoneKey, 0) == 1;
            set { PlayerPrefs.SetInt(WizardDoneKey, value ? 1 : 0); PlayerPrefs.Save(); Changed?.Invoke(); }
        }

        public float UpperArmRatio => PlayerPrefs.GetFloat(UpperArmKey, 0.85f);
        public float LowerArmRatio => PlayerPrefs.GetFloat(LowerArmKey, 0.78f);

        /// <summary>Stores measured arm proportions (share of shoulder width) and applies them live.</summary>
        public void SetArmRatios(float upper, float lower)
        {
            upper = Mathf.Clamp(upper, 0.6f, 1.2f);
            lower = Mathf.Clamp(lower, 0.55f, 1.1f);
            PlayerPrefs.SetFloat(UpperArmKey, upper);
            PlayerPrefs.SetFloat(LowerArmKey, lower);
            PlayerPrefs.Save();
            ApplyArmRatios();
            LogEvent("arm proportions", new { upper, lower });
        }

        private void ApplyArmRatios()
        {
            if (_webcam == null) return;
            _webcam.Assembler.UpperArmRatio = UpperArmRatio;
            _webcam.Assembler.LowerArmRatio = LowerArmRatio;
        }

        /// <summary>The wizard runs its own calibration; this stops the automatic one for the current start.</summary>
        public void SuppressAutoCalibrate() => _autoCalibratePending = false;
        private float _autoCalibrateAt = -1f;

        private const string HeadRangeKey = "AvaTrack.HeadRange";

        /// <summary>Head movement multiplier, 0.5–2 (remembered).</summary>
        public float HeadRange
        {
            get => Mathf.Clamp(PlayerPrefs.GetFloat(HeadRangeKey, 1.2f), 0.5f, 2f);
            set
            {
                value = Mathf.Clamp(value, 0.5f, 2f);
                PlayerPrefs.SetFloat(HeadRangeKey, value);
                if (_router != null) _router.HeadRange = value;
            }
        }

        /// <summary>Webcam expression strength, 0.5–1.5 (remembered).</summary>
        public float FaceStrength
        {
            get => Mathf.Clamp(PlayerPrefs.GetFloat(FaceStrengthKey, 1f), 0.5f, 1.5f);
            set
            {
                value = Mathf.Clamp(value, 0.5f, 1.5f);
                PlayerPrefs.SetFloat(FaceStrengthKey, value);
                if (_router != null) _router.FaceStrength = value;
            }
        }

        private const string TrackerModeKey = "AvaTrack.TrackerMode";

        /// <summary>Webcam CPU budget (remembered).</summary>
        public TrackerMode TrackerMode
        {
            get => (TrackerMode)Mathf.Clamp(PlayerPrefs.GetInt(TrackerModeKey, (int)TrackerMode.Smooth), 0, 3);
            set
            {
                bool wasLight = TrackerMode == TrackerMode.Light;
                PlayerPrefs.SetInt(TrackerModeKey, (int)value);
                if (_webcam != null && value != TrackerMode.Light) _webcam.Mode = value;
                if (wasLight != (value == TrackerMode.Light)) RestartIfTracking();
            }
        }

        // ---- Camera ---------------------------------------------------------------------------

        private const string CameraDeviceKey = "AvaTrack.CameraDevice";
        private const string CameraResolutionKey = "AvaTrack.CameraResolution";

        public static readonly Vector2Int[] CameraResolutions =
        {
            new Vector2Int(640, 480), new Vector2Int(1280, 720), new Vector2Int(1920, 1080),
        };
        public static readonly string[] CameraResolutionLabels = { "640 × 480", "1280 × 720", "1920 × 1080" };

        public MediaPipeTrackingSource Webcam => _webcam;

        /// <summary>Face source the Tracking Kit is using right now ("iPhone", "Webcam" or "none").</summary>
        public string ActiveFaceSource => _router != null && IsTracking ? _router.ActiveFaceSource : "none";
        public string[] CameraDevices => MediaPipeTrackingSource.DeviceNames();

        /// <summary>The chosen webcam name ("" = first camera). Switching reopens an open camera.</summary>
        public string CameraDevice
        {
            get => PlayerPrefs.GetString(CameraDeviceKey, string.Empty);
            set
            {
                value ??= string.Empty;
                if (value == CameraDevice) return;
                PlayerPrefs.SetString(CameraDeviceKey, value);
                PlayerPrefs.Save();
                ApplyCameraSettings(restart: true);
                LogEvent("camera device", new { device = value });
                Changed?.Invoke();
            }
        }

        /// <summary>Index into <see cref="CameraResolutions"/> (default 1280 × 720).</summary>
        public int CameraResolutionIndex
        {
            get => Mathf.Clamp(PlayerPrefs.GetInt(CameraResolutionKey, 1), 0, CameraResolutions.Length - 1);
            set
            {
                value = Mathf.Clamp(value, 0, CameraResolutions.Length - 1);
                if (value == CameraResolutionIndex) return;
                PlayerPrefs.SetInt(CameraResolutionKey, value);
                PlayerPrefs.Save();
                ApplyCameraSettings(restart: true);
                LogEvent("camera resolution", new { resolution = CameraResolutionLabels[value] });
                Changed?.Invoke();
            }
        }

        /// <summary>Opens the camera for the preview window (or lets it close when tracking is off).</summary>
        public bool PreviewOpen
        {
            get => _webcam != null && _webcam.PreviewRequested;
            set
            {
                if (_webcam == null) return;
                ApplyCameraSettings(restart: false);
                _webcam.PreviewRequested = value;
                _webcam.Overlay.Enabled = value && _overlayEnabled;
                Changed?.Invoke();
            }
        }

        private bool _overlayEnabled = true;
        public bool OverlayEnabled
        {
            get => _overlayEnabled;
            set
            {
                _overlayEnabled = value;
                if (_webcam != null) _webcam.Overlay.Enabled = value && _webcam.PreviewRequested;
            }
        }

        private void ApplyCameraSettings(bool restart)
        {
            if (_webcam == null) return;
            _webcam.RequestedDeviceName = CameraDevice;
            _webcam.RequestedResolution = CameraResolutions[CameraResolutionIndex];
            if (restart && _webcam.PreviewTexture != null)
            {
                _webcam.RestartCamera();
                SetStatus($"Camera: {_webcam.ActiveDeviceName ?? "none"} · {_webcam.CaptureBackend}", false);
            }
        }

        // ---- Outputs --------------------------------------------------------------------------

        // ---- Virtual camera ("AvaTrack Camera") ----
        private VirtualCameraOutput _vcam;
        private bool _vcamRestored;
        private VirtualCameraOutput VCam
        {
            get
            {
                if (_vcam == null)
                {
                    _vcam = gameObject.AddComponent<VirtualCameraOutput>();
                    if (_captureRig != null) _captureRig.TargetChanged += rt => _vcam.SetSource(rt);
                }
                return _vcam;
            }
        }
        public bool VirtualCameraSupported => VirtualCameraOutput.Supported;
        public bool VirtualCameraInstalled => VirtualCameraOutput.Installed;
        public bool VirtualCameraOn => _vcam != null && _vcam.IsActive;
        public bool VirtualCameraBusy => _vcam != null && _vcam.Busy;
        public bool VirtualCameraNeedsUpdate => VirtualCameraInstalled && VirtualCameraOutput.NeedsUpdate;

        public string VirtualCameraStatus =>
            !VirtualCameraSupported ? "Needs Windows 11." :
            VirtualCameraBusy ? "Waiting for the Windows admin prompt…" :
            !VirtualCameraInstalled ? (_vcam?.LastError ?? "Not installed.") :
            VirtualCameraNeedsUpdate ? "An update for AvaTrack Camera is ready: click Update (one admin prompt)." :
            !VirtualCameraOn ? (_vcam?.LastError ?? "Installed. Off.") :
            _vcam.IsDelivering ? "On: an app is showing AvaTrack Camera." :
            "On: pick \"AvaTrack Camera\" in Discord, Zoom, Meet or your browser.";

        public async void InstallVirtualCamera(bool install)
        {
            bool ok = install ? await VCam.Install() : await VCam.Uninstall();
            SetStatus(ok ? (install ? "AvaTrack Camera installed" : "AvaTrack Camera removed")
                         : (VCam.LastError ?? "The camera install did not finish"), !ok);
            if (!install) PlayerPrefs.SetInt("AvaTrack.VCam", 0);
            Changed?.Invoke();
        }

        public void SetVirtualCamera(bool on)
        {
            if (_captureRig == null) return;
            if (on)
            {
                bool ok = VCam.StartOutput(_captureRig.Target);
                SetStatus(ok ? "AvaTrack Camera is on" : VCam.LastError, !ok);
                PlayerPrefs.SetInt("AvaTrack.VCam", ok ? 1 : 0);
            }
            else
            {
                _vcam?.StopOutput();
                PlayerPrefs.SetInt("AvaTrack.VCam", 0);
                SetStatus("AvaTrack Camera is off", false);
            }
            Changed?.Invoke();
        }

        /// <summary>Turns the camera back on at launch if it was on last time.</summary>
        private void RestoreVirtualCamera()
        {
            if (_vcamRestored || _captureRig == null) return;
            _vcamRestored = true;
            if (PlayerPrefs.GetInt("AvaTrack.VCam", 0) == 1 && VirtualCameraInstalled && !VirtualCameraNeedsUpdate) VCam.StartOutput(_captureRig.Target);
        }

        public void SetSpout(bool enabled)
        {
            if (_spout == null || _captureRig == null) return;

            if (enabled)
            {
                if (!_spout.IsSupported)
                {
                    SetStatus("Spout2 needs Windows with Direct3D 11", true);
                }
                else
                {
                    _spout.StartOutput(_captureRig.Target, _captureRig.Resolution);
                    SetStatus("Sending to OBS — add a Spout2 source named \"AvaTrack\"", false);
                }
            }
            else
            {
                _spout.StopOutput();
                SetStatus("Spout2 stopped", false);
            }

            Changed?.Invoke();
        }

        public OutputResolution OutputResolution
        {
            get => _captureRig != null ? _captureRig.Resolution : OutputResolution.Fhd1080;
            set
            {
                if (_captureRig == null) return;
                bool wasLive = IsSpoutActive;
                _captureRig.Resolution = value;
                if (wasLive) _spout.StartOutput(_captureRig.Target, value);
                Changed?.Invoke();
            }
        }

        public BackgroundMode OutputBackground
        {
            get => _captureRig != null ? _captureRig.Background : BackgroundMode.Transparent;
            set
            {
                if (_captureRig == null) return;
                _captureRig.Background = value;
                Changed?.Invoke();
            }
        }

        // ---- Expressions & Hand Gestures (Radial Wheel / Strip) -------------------------------

        public HandGesture? LeftHandGesture { get; private set; }
        public HandGesture? RightHandGesture { get; private set; }

        public bool IsExpressionActive(string expressionId) =>
            !string.IsNullOrEmpty(expressionId) && (_activeExpressions.Contains(expressionId) || Hotkeys.IsActive(expressionId));

        public void SetExpression(string expressionId, float weight, bool active)
        {
            if (string.IsNullOrEmpty(expressionId) || !HasAvatar) return;
            if (active) _activeExpressions.Add(expressionId);
            else _activeExpressions.Remove(expressionId);

            _host.SetExpression(expressionId, weight, active);
            Hotkeys.SyncActive(expressionId, active);
            Changed?.Invoke();
        }

        public void ClearAllExpressions()
        {
            if (HasAvatar)
            {
                foreach (var item in _host.Current.Expressions)
                {
                    _host.SetExpression(item.Id, 0f, false);
                }
            }
            _activeExpressions.Clear();
            Hotkeys.ClearAll((id, on) => { if (HasAvatar) _host.SetExpression(id, 0f, on); });
            ClearHandGestures();
            if (!string.IsNullOrEmpty(PhotoExpressionId))
            {
                PhotoExpressionId = string.Empty;
                PhotoExpressionWeight = 1f;
            }
            SetStatus("Expressions and gestures cleared", false);
            Changed?.Invoke();
        }

        public void SetHandGesture(bool isLeftHand, HandGesture? gesture)
        {
            if (isLeftHand) LeftHandGesture = gesture;
            else RightHandGesture = gesture;
            _host?.SetHandGestureOverride(isLeftHand, gesture);
            Changed?.Invoke();
        }

        public void SetBothHandGestures(HandGesture? gesture)
        {
            LeftHandGesture = gesture;
            RightHandGesture = gesture;
            if (_host != null)
            {
                _host.SetHandGestureOverride(true, gesture);
                _host.SetHandGestureOverride(false, gesture);
            }
            Changed?.Invoke();
        }

        public void ClearHandGestures()
        {
            LeftHandGesture = null;
            RightHandGesture = null;
            if (_host != null)
            {
                _host.SetHandGestureOverride(true, null);
                _host.SetHandGestureOverride(false, null);
            }
            Changed?.Invoke();
        }

        // ---- Thumbnail / Photo Studio Mode ------------------------------------------------------

        public bool IsPhotoStudioOpen { get; private set; }
        public PhotoPosePreset PhotoPose { get; private set; } = PhotoPosePreset.Live;
        public bool PhotoLookAtCamera { get; private set; }
        public string PhotoExpressionId { get; private set; } = string.Empty;
        public float PhotoExpressionWeight { get; private set; } = 1f;
        public float PhotoFreezeCountdown { get; private set; } = -1f;

        public void EnterPhotoStudio()
        {
            if (IsPhotoStudioOpen) return;
            IsPhotoStudioOpen = true;
            PhotoPose = IsTracking ? PhotoPosePreset.Live : PhotoPosePreset.NeutralStand;
            if (!IsTracking) ApplyPhotoPresetPose(PhotoPosePreset.NeutralStand);
            Changed?.Invoke();
        }

        public void ExitPhotoStudio()
        {
            if (!IsPhotoStudioOpen) return;
            IsPhotoStudioOpen = false;
            PhotoFreezeCountdown = -1f;
            PhotoPose = PhotoPosePreset.Live;
            PhotoLookAtCamera = false;
            if (!string.IsNullOrEmpty(PhotoExpressionId) && HasAvatar)
            {
                _host.SetExpression(PhotoExpressionId, 0f, false);
            }
            PhotoExpressionId = string.Empty;
            if (!IsTracking && HasAvatar)
            {
                _host.Current.ResetToDefaultPose();
            }
            Changed?.Invoke();
        }

        public void SetPhotoPose(PhotoPosePreset preset)
        {
            PhotoFreezeCountdown = -1f;
            PhotoPose = preset;
            if (preset == PhotoPosePreset.Frozen)
            {
                FreezeCurrentPose();
                return;
            }
            if (preset != PhotoPosePreset.Live)
            {
                ApplyPhotoPresetPose(preset);
            }
            Changed?.Invoke();
        }

        public void FreezeCurrentPose()
        {
            PhotoFreezeCountdown = -1f;
            PhotoPose = PhotoPosePreset.Frozen;
            CopyFaceFrame(_face, _photoFace);
            CopyBodyFrame(_body, _photoBody);
            if (!_photoFace.IsValid) _photoFace.IsValid = true;
            if (!_photoBody.IsValid) _photoBody.IsValid = true;
            SetStatus("Pose frozen for Photo Studio", false);
            Changed?.Invoke();
        }

        public void StartPhotoFreezeTimer(float seconds)
        {
            PhotoFreezeCountdown = Mathf.Max(0.5f, seconds);
            SetStatus($"Freezing pose in {Mathf.CeilToInt(PhotoFreezeCountdown)} s…", false);
            Changed?.Invoke();
        }

        public void SetPhotoExpression(string expressionId, float weight)
        {
            if (HasAvatar && !string.IsNullOrEmpty(PhotoExpressionId) && PhotoExpressionId != expressionId)
            {
                _host.SetExpression(PhotoExpressionId, 0f, false);
            }

            PhotoExpressionId = expressionId ?? string.Empty;
            PhotoExpressionWeight = Mathf.Clamp01(weight);
            if (HasAvatar && !string.IsNullOrEmpty(PhotoExpressionId))
            {
                _host.SetExpression(PhotoExpressionId, PhotoExpressionWeight, PhotoExpressionWeight > 0.001f);
            }
            Changed?.Invoke();
        }

        public void SetPhotoLookAtCamera(bool enabled)
        {
            PhotoLookAtCamera = enabled;
            Changed?.Invoke();
        }

        public void SetFieldOfView(float fov)
        {
            CameraController?.SetFieldOfView(fov);
            Changed?.Invoke();
        }

        public string CapturePhotoStudioPng(OutputResolution resolution, bool copyToClipboard, string outputPath = null)
        {
            if (_captureRig == null) return null;

            try
            {
                _captureRig.SyncToFollowCamera();
                var req = new ThumbnailCaptureRequest
                {
                    Resolution = resolution,
                    TransparentBackground = _captureRig.Background == BackgroundMode.Transparent,
                    FallbackBackgroundColor = CaptureRig.ClearColorFor(_captureRig.Background, _captureRig.SolidColor),
                    OutputFilePath = outputPath ?? string.Empty,
                    CopyToClipboard = copyToClipboard,
                };

                if (copyToClipboard && string.IsNullOrEmpty(outputPath))
                {
                    var (_, copied) = _png.CaptureToClipboard(_captureRig.Camera, req);
                    SetStatus(copied ? "Copied transparent PNG to clipboard" : "Rendered PNG (clipboard unavailable)", !copied);
                    return null;
                }

                LastCapturePath = _png.CaptureToFile(_captureRig.Camera, req);
                SetStatus(copyToClipboard
                    ? $"Saved & copied {Path.GetFileName(LastCapturePath)}"
                    : $"Saved {Path.GetFileName(LastCapturePath)}", false);
                return LastCapturePath;
            }
            catch (Exception ex)
            {
                SetStatus("Photo Studio capture failed: " + ex.Message, true);
                Debug.LogException(ex);
                return null;
            }
            finally
            {
                Changed?.Invoke();
            }
        }

        private void ApplyPhotoPresetPose(PhotoPosePreset preset)
        {
            _photoFace.Clear();
            _photoFace.IsValid = true;
            PhotoPosePresets.ApplyPreset(preset, _photoBody, out HandGesture? lg, out HandGesture? rg);
            LeftHandGesture = lg;
            RightHandGesture = rg;
            if (_host != null)
            {
                _host.SetHandGestureOverride(true, lg);
                _host.SetHandGestureOverride(false, rg);
            }
        }

        private static void CopyFaceFrame(UnifiedFaceFrame src, UnifiedFaceFrame dst)
        {
            dst.Clear();
            if (src == null) return;
            Array.Copy(src.Blendshapes, dst.Blendshapes, src.Blendshapes.Length);
            dst.HeadRotation = src.HeadRotation;
            dst.HeadPosition = src.HeadPosition;
            dst.LeftEyeRotation = src.LeftEyeRotation;
            dst.RightEyeRotation = src.RightEyeRotation;
            dst.TimestampSeconds = src.TimestampSeconds;
            dst.Confidence = src.Confidence;
            dst.IsValid = src.IsValid;
        }

        private static void CopyBodyFrame(UnifiedUpperBodyFrame src, UnifiedUpperBodyFrame dst)
        {
            if (src == null) return;
            dst.SpineRotation = src.SpineRotation;
            dst.ChestRotation = src.ChestRotation;
            dst.NeckRotation = src.NeckRotation;
            dst.HeadRotation = src.HeadRotation;
            dst.RootPositionOffset = src.RootPositionOffset;
            dst.LeftShoulderRotation = src.LeftShoulderRotation;
            dst.LeftUpperArmRotation = src.LeftUpperArmRotation;
            dst.LeftLowerArmRotation = src.LeftLowerArmRotation;
            dst.RightShoulderRotation = src.RightShoulderRotation;
            dst.RightUpperArmRotation = src.RightUpperArmRotation;
            dst.RightLowerArmRotation = src.RightLowerArmRotation;
            CopyHand(src.LeftHand, dst.LeftHand);
            CopyHand(src.RightHand, dst.RightHand);
            dst.TimestampSeconds = src.TimestampSeconds;
            dst.Confidence = src.Confidence;
            dst.IsValid = src.IsValid;
        }

        private static void CopyHand(HandPoseFrame src, HandPoseFrame dst)
        {
            dst.IsTracked = src.IsTracked;
            dst.Confidence = src.Confidence;
            dst.WristRotation = src.WristRotation;
            dst.WristPosition = src.WristPosition;
            Array.Copy(src.FingerRotations, dst.FingerRotations, src.FingerRotations.Length);
        }

        // ---- Desktop Overlay (Win32 transparent + Alt+O click-through) ------------------------

        public DesktopOverlayController Overlay => _overlay;
        public bool IsDesktopOverlayActive => _overlay.IsOverlayActive;
        public bool IsOverlayClickThrough => _overlay.IsClickThrough;

        public void SetDesktopOverlay(bool active)
        {
            if (IsDesktopOverlayActive == active) return;
            if (active && IsPhotoStudioOpen) ExitPhotoStudio();
            _overlay.SetOverlay(active);
            if (!active)
            {
                SetStatus("Desktop overlay exited", false);
            }
            else
            {
                string key = Hotkeys.Global.TryGetValue(ExpressionHotkeys.ToggleOverlayClickThrough, out string k) && !string.IsNullOrEmpty(k) ? k : "Alt+O";
                SetStatus($"Desktop overlay active — drag avatar to move, {key} for click-through", false);
            }
            Changed?.Invoke();
        }

        public void SetOverlayClickThrough(bool clickThrough)
        {
            _overlay.SetClickThrough(clickThrough);
            Changed?.Invoke();
        }

        public void ToggleOverlayClickThrough()
        {
            if (!IsDesktopOverlayActive) return;
            _overlay.ToggleClickThrough();
            SetStatus(_overlay.IsClickThrough ? "Click-through on" : "Click-through off", false);
            Changed?.Invoke();
        }

        public void BeginOverlayWindowDrag()
        {
            _overlay.BeginWindowDrag();
        }

        /// <summary>Saves a transparent PNG of the current frame. Returns the path, or null on failure.</summary>
        public string CapturePng(OutputResolution resolution, string outputPath = null)
        {
            if (_captureRig == null) return null;

            try
            {
                _captureRig.SyncToFollowCamera();
                LastCapturePath = _png.CaptureToFile(_captureRig.Camera, new ThumbnailCaptureRequest
                {
                    Resolution = resolution,
                    TransparentBackground = _captureRig.Background == BackgroundMode.Transparent,
                    FallbackBackgroundColor = CaptureRig.ClearColorFor(_captureRig.Background, _captureRig.SolidColor),
                    OutputFilePath = outputPath ?? string.Empty,
                });
                SetStatus($"Saved {Path.GetFileName(LastCapturePath)}", false);
                return LastCapturePath;
            }
            catch (Exception ex)
            {
                SetStatus("PNG capture failed: " + ex.Message, true);
                Debug.LogException(ex);
                return null;
            }
            finally
            {
                Changed?.Invoke();
            }
        }

        // ---- View persistence ---------------------------------------------------------------------

        private void OnViewChanged()
        {
            _captureRig?.SyncToFollowCamera();
            // Debounced: a drag fires many changes; write the profile once it settles.
            _viewSaveAt = Time.realtimeSinceStartup + 0.5f;
        }

        /// <summary>Writes the current view into the avatar profile and saves it.</summary>
        public void SaveView()
        {
            _viewSaveAt = -1f;
            if (!HasAvatar || _host.Profile == null || CameraController == null) return;
            CameraController.WriteTo(_host.Profile.camera);
            _host.SaveProfile();
        }

        // ---- Landmark recordings (jitter tests) -------------------------------------------------

        private LandmarkRecorder _recorder;

        public bool IsRecordingLandmarks => _recorder != null;
        public string LastRecordingPath { get; private set; }
        public float RecordingProgress => _recorder == null ? 0f : Mathf.Clamp01(_recorder.SampleCount / 1800f);

        /// <summary>Records ~20 s of raw MediaPipe samples to Documents/AvaTrack/Recordings/&lt;label&gt;-&lt;time&gt;.avtrec.</summary>
        public bool StartLandmarkRecording(string label, string folder = null)
        {
            if (_webcam == null || !_webcam.IsRunning)
            {
                SetStatus("Start the webcam first, then record", true);
                return false;
            }
            if (IsDebugLogging)
            {
                SetStatus("Turn off the debug log first (it already records the same data)", true);
                return false;
            }
            StopLandmarkRecording(notify: false);
            string name = $"{label}-{DateTime.Now:yyyyMMdd-HHmmss}{LandmarkRecorder.Extension}";
            _recorder = new LandmarkRecorder(Path.Combine(folder ?? LandmarkRecorder.DefaultFolder, name));
            _webcam.Recorder = _recorder;
            SetStatus($"Recording {label}… 20 s", false);
            Changed?.Invoke();
            return true;
        }

        public void StopLandmarkRecording(bool notify = true)
        {
            if (_recorder == null) return;
            if (_webcam != null && _webcam.Recorder == _recorder) _webcam.Recorder = null;
            _recorder.Dispose();
            LastRecordingPath = _recorder.Path;
            int count = _recorder.SampleCount;
            _recorder = null;
            if (notify) SetStatus($"Saved {count} samples to {Path.GetFileName(LastRecordingPath)}", false);
            Changed?.Invoke();
        }

        // ---- Debug log (Tracking card → Debug log) ----------------------------------------------

        public const double DebugLogMaxSeconds = 30 * 60;
        private const float DebugOutputInterval = 1f / 30f;
        private LandmarkRecorder _debugLog;
        private float _nextDebugOutput;
        private float _nextDebugStats;

        public bool IsDebugLogging => _debugLog != null;
        public string DebugLogPath => _debugLog?.Path;
        public string LastDebugLogPath { get; private set; }

        /// <summary>
        /// Continuous log of raw MediaPipe samples, the output frames the avatar received (30 Hz), events and a
        /// per-second stats line, to Documents/AvaTrack/Logs. Replayable like a test recording. Stops at 30 min.
        /// </summary>
        public void SetDebugLog(bool on, string folder = null)
        {
            if (on == IsDebugLogging) return;
            if (on)
            {
                StopLandmarkRecording(notify: false);
                string name = $"tracking-{DateTime.Now:yyyyMMdd-HHmmss}{LandmarkRecorder.Extension}";
                _debugLog = new LandmarkRecorder(Path.Combine(folder ?? LandmarkRecorder.DebugLogFolder, name), DebugLogMaxSeconds);
                if (_webcam != null) _webcam.Recorder = _debugLog;
                LogEvent("debug log started", new
                {
                    mode = TrackingMode.ToString(),
                    tracking = IsTracking,
                    responsiveness = _responsiveness.ToString(),
                    motionStyle = _motionStyle.ToString(),
                    mirror = MirrorTracking,
                    avatar = HasAvatar ? AvatarName : null,
                    poseModel = _webcam != null ? _webcam.ActivePoseTier.ToString() : null,
                    app = Application.version,
                    unity = Application.unityVersion,
                });
                SetStatus($"Debug log on: {name}", false);
            }
            else
            {
                LogEvent("debug log stopped");
                if (_webcam != null && _webcam.Recorder == _debugLog) _webcam.Recorder = null;
                _debugLog.Dispose();
                LastDebugLogPath = _debugLog.Path;
                _debugLog = null;
                SetStatus($"Debug log saved: {Path.GetFileName(LastDebugLogPath)}", false);
            }
            Changed?.Invoke();
        }

        /// <summary>Adds an event line to the debug log (no-op when it's off).</summary>
        public void LogEvent(string message, object data = null) =>
            _debugLog?.AddEvent(Time.realtimeSinceStartupAsDouble, message, data);

        private void UpdateDebugLog()
        {
            if (_debugLog == null) return;
            if (_debugLog.IsFull)
            {
                SetDebugLog(false);
                return;
            }
            if (_webcam != null && _webcam.IsRunning && _webcam.Recorder != _debugLog) _webcam.Recorder = _debugLog;

            float now = Time.realtimeSinceStartup;
            if (_router != null && now >= _nextDebugOutput)
            {
                _nextDebugOutput = now + DebugOutputInterval;
                _debugLog.AddOutput(Time.realtimeSinceStartupAsDouble, _face, _body);
            }
            if (now >= _nextDebugStats)
            {
                float span = _nextDebugStats <= 0f ? 1f : 1f + (now - _nextDebugStats);
                _nextDebugStats = now + 1f;
                var (f, p, h) = _debugLog.TakeCounts();
                LogEvent("stats", new
                {
                    appFps = Mathf.RoundToInt(1f / Mathf.Max(1e-4f, Time.smoothDeltaTime)),
                    cameraFps = _webcam != null ? Mathf.RoundToInt(_webcam.CameraFps) : 0,
                    cameraSize = _webcam != null && _webcam.PreviewTexture != null ? $"{_webcam.PreviewTexture.width}x{_webcam.PreviewTexture.height}" : "",
                    syncReadback = _webcam != null && _webcam.UsingSyncReadback,
                    capture = _webcam != null ? _webcam.CaptureBackend : null,
                    faceHz = f / span,
                    poseHz = p / span,
                    handHz = h / span,
                    poseModel = _webcam != null ? _webcam.ActivePoseTier.ToString() : null,
                    receiving = IsReceivingTracking,
                    away = AwayMode,
                    calibrating = IsCalibrating,
                    leftHand = _body.LeftHand.IsTracked ? _body.LeftHand.Weight : 0f,
                    rightHand = _body.RightHand.IsTracked ? _body.RightHand.Weight : 0f,
                });
            }
            _debugLog.Flush();
        }

        // ---- Motion capture -----------------------------------------------------------------------

        /// <summary>Frames per second offered for the exported files.</summary>
        public static readonly int[] MotionRates = { 30, 60 };
        private Task<string> _motionSave;

        public static string MotionFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AvaTrack", "Motion");

        public bool IsRecordingMotion => _host != null && _host.Recorder != null;
        public bool IsSavingMotion => _motionSave != null;
        public double MotionSeconds => IsRecordingMotion ? _host.Recorder.Clip.Duration : 0d;

        /// <summary>Path of the last saved .vrma; the .bvh sits next to it.</summary>
        public string LastMotionPath { get; private set; } = string.Empty;

        public int MotionRate
        {
            get => PlayerPrefs.GetInt("AvaTrack.MotionRate", 30) == 60 ? 60 : 30;
            set => PlayerPrefs.SetInt("AvaTrack.MotionRate", value);
        }

        public void ToggleMotionRecording()
        {
            if (IsRecordingMotion) StopMotionRecording();
            else StartMotionRecording();
        }

        /// <summary>Records what the avatar does, so every source, filter and expression hotkey is in the result.</summary>
        public bool StartMotionRecording()
        {
            if (IsRecordingMotion || IsSavingMotion) return false;
            string problem = !HasAvatar ? "Load an avatar before recording"
                : !_host.CanRecordMotion ? "This avatar has no humanoid skeleton to record"
                : !IsTracking ? "Start tracking before recording" : null;
            if (problem != null)
            {
                SetStatus(problem, true);
                return false;
            }
            _host.StartRecording();
            LogEvent("motion recording started");
            SetStatus("Recording motion", false);
            Changed?.Invoke();
            return true;
        }

        /// <summary>Ends the recording and writes a .vrma and a .bvh in the background.</summary>
        public void StopMotionRecording(string folder = null)
        {
            if (!IsRecordingMotion) return;
            MotionClip clip = _host.StopRecording();
            LogEvent("motion recording stopped");
            if (clip.Frames.Count < 2)
            {
                SetStatus("Nothing was recorded", true);
                Changed?.Invoke();
                return;
            }
            string name = string.Join("_", AvatarName.Split(Path.GetInvalidFileNameChars())).Trim();
            string path = Path.Combine(folder ?? MotionFolder, $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}");
            int rate = MotionRate;
            _motionSave = Task.Run(() => SaveMotion(clip, path, rate));
            SetStatus("Saving motion…", false);
            Changed?.Invoke();
        }

        private static string SaveMotion(MotionClip clip, string path, int rate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path + ".vrma", VrmaWriter.Write(clip, rate));
            File.WriteAllText(path + ".bvh", BvhWriter.Write(clip, rate));
            return path + ".vrma";
        }

        /// <summary>Stops at the time limit and reports a finished save. Called every frame.</summary>
        public void UpdateMotionRecording()
        {
            if (IsRecordingMotion && _host.Recorder.IsFull) StopMotionRecording();
            if (_motionSave == null || !_motionSave.IsCompleted) return;
            Task<string> done = _motionSave;
            _motionSave = null;
            if (done.IsFaulted)
            {
                SetStatus("Could not save the motion: " + done.Exception.GetBaseException().Message, true);
            }
            else
            {
                LastMotionPath = done.Result;
                SetStatus($"Saved {Path.GetFileNameWithoutExtension(LastMotionPath)} (.vrma and .bvh)", false);
            }
            Changed?.Invoke();
        }

        public void OpenMotionFolder()
        {
            Directory.CreateDirectory(MotionFolder);
            Application.OpenURL(new Uri(MotionFolder).AbsoluteUri);
        }

        // ---- Loop ---------------------------------------------------------------------------------

        private void Update()
        {
            EnsureLook();
            FinishExpressionCaptureIfDone();
            RestoreVirtualCamera();
            UpdateMotionRecording();
            Hotkeys.Tick(this);
            if (_viewSaveAt > 0f && Time.realtimeSinceStartup >= _viewSaveAt)
            {
                SaveView();
            }

            if (PhotoFreezeCountdown > 0f)
            {
                PhotoFreezeCountdown -= Time.unscaledDeltaTime;
                if (PhotoFreezeCountdown <= 0f)
                {
                    FreezeCurrentPose();
                }
            }

            if (_recorder != null && _recorder.IsFull) StopLandmarkRecording();

            if (_router == null)
            {
                UpdateDebugLog();
                ApplyPhotoStudioStaticPoseIfNeeded();
                return;
            }

            // Quick calibration on every start, once frames have been flowing for a moment.
            if (_autoCalibratePending && IsReceivingTracking)
            {
                if (_autoCalibrateAt < 0f) _autoCalibrateAt = Time.realtimeSinceStartup + 1f;
                else if (Time.realtimeSinceStartup >= _autoCalibrateAt)
                {
                    _autoCalibratePending = false;
                    Calibrate();
                    SetStatus("Calibrating — sit naturally, relax your face and look at the camera (3 s)", false);
                }
            }

            bool wasCalibrating = _calibration.IsQuickCalibrating;
            double nowDouble = Time.realtimeSinceStartupAsDouble;
            if (_iphone != null)
            {
                TickIPhoneWatchdog(nowDouble, _iphone.IsReceivingData);
            }
            _router.Tick(nowDouble, _face, _body);

            if (_host != null && _host.IsLoaded)
            {
                if (IsPhotoStudioOpen && PhotoPose != PhotoPosePreset.Live)
                {
                    ApplyPhotoStudioStaticPoseIfNeeded();
                }
                else
                {
                    if (PhotoLookAtCamera && _viewportCamera != null)
                    {
                        Transform head = _host.Current.HumanoidAnimator != null
                            ? _host.Current.HumanoidAnimator.GetBoneTransform(HumanBodyBones.Head)
                            : null;
                        PhotoPosePresets.ApplyLookAtCamera(head, _viewportCamera.transform, _face);
                    }
                    if (_face.IsValid) _host.ApplyFaceFrame(_face);
                    if (_body.IsValid) _host.ApplyBodyFrame(_body);
                }
            }

            UpdateDebugLog();

            if (wasCalibrating && !_calibration.IsQuickCalibrating)
            {
                LogEvent("calibration finished");
                SetStatus("Calibrated", false);
                Changed?.Invoke();
            }
        }

        private void ApplyPhotoStudioStaticPoseIfNeeded()
        {
            if (!IsPhotoStudioOpen || PhotoPose == PhotoPosePreset.Live || _host == null || !_host.IsLoaded) return;

            if (PhotoLookAtCamera && _viewportCamera != null)
            {
                Transform head = _host.Current.HumanoidAnimator != null
                    ? _host.Current.HumanoidAnimator.GetBoneTransform(HumanBodyBones.Head)
                    : null;
                PhotoPosePresets.ApplyLookAtCamera(head, _viewportCamera.transform, _photoFace);
            }

            if (_photoFace.IsValid) _host.ApplyFaceFrame(_photoFace);
            if (_photoBody.IsValid) _host.ApplyBodyFrame(_photoBody);
        }

        private bool _cleanedUp;

        private void OnApplicationQuit()
        {
            CleanupOnExit();
        }

        private void OnDestroy()
        {
            CleanupOnExit();
        }

        private void CleanupOnExit()
        {
            if (_cleanedUp) return;
            _cleanedUp = true;

            // Closing the app must never hang or lose a take.
            SafeShutdown(() => _overlay.Dispose(), "DesktopOverlay");
            SafeShutdown(() => StopMotionRecording(), "MotionRecording");
            SafeShutdown(() =>
            {
                if (_motionSave != null && !_motionSave.IsCompleted)
                {
                    _motionSave.Wait(TimeSpan.FromSeconds(5));
                }
            }, "MotionSaveWait");
            SafeShutdown(() => { if (_viewSaveAt > 0f) SaveView(); }, "SaveView");
            SafeShutdown(() => StopTracking(notify: false), "StopTracking");
            SafeShutdown(() => _vcam?.StopOutput(), "VirtualCamera");
            SafeShutdown(() => _spout?.StopOutput(), "Spout");
            SafeShutdown(() => { if (IsDebugLogging) SetDebugLog(false); }, "DebugLog");
        }

        private static void SafeShutdown(Action action, string label)
        {
            try { action(); }
            catch (Exception ex) { Debug.LogWarning($"[StudioSession] Shutdown cleanup ({label}): {ex.Message}"); }
        }

        private void OnTrackerNotice(string message) => SetStatus(message, false);

        private void OnDisable()
        {
            if (IsDebugLogging) SetDebugLog(false);
        }

        private void SetStatus(string message, bool isError)
        {
            if (isError) LogEvent("error: " + message);
            StatusMessage = message;
            StatusIsError = isError;
            StatusRaised?.Invoke(message, isError);
        }
    }
}
