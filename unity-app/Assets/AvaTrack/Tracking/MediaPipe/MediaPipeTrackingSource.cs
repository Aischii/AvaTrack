using System;
using System.IO;
using AvaTrack.Core.Tracking;
using Unity.Collections;
using UnityEngine.Rendering;
using Mediapipe;
using Mediapipe.Tasks.Core;
using Mediapipe.Tasks.Vision.Core;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using Mediapipe.Tasks.Vision.HandLandmarker;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using UnityEngine;

namespace AvaTrack.Tracking.MediaPipe
{
    public enum PoseModelTier
    {
        Lite = 0,
        Full = 1
    }

    /// <summary>
    /// Webcam capture and in-process MediaPipe LIVE_STREAM runner producing UnifiedFaceFrame
    /// and UnifiedUpperBodyFrame snapshots.
    /// </summary>
    public sealed class MediaPipeTrackingSource : MonoBehaviour, IFaceTrackingSource, IBodyTrackingSource
    {
        private const string ModelsSubfolder = "MediaPipeModels";

        [Header("Webcam Settings")]
        [SerializeField] private string _requestedDeviceName = string.Empty;
        [SerializeField] private int _requestedWidth = 1280;
        [SerializeField] private int _requestedHeight = 720;
        [SerializeField] private int _requestedFps = 30;

        [Header("Tracking Settings")]
        [SerializeField] private PoseModelTier _poseModelTier = PoseModelTier.Full;
        [SerializeField] private bool _mirrorTracking = true;
        [SerializeField] private bool _allowForwardBackMovement = true;
        [SerializeField] private float _distanceToCameraCm = 80f;
        [SerializeField] private bool _enableFace = true;
        [SerializeField] private bool _enablePose = true;
        [SerializeField] private bool _enableHands = true;

        private readonly object _faceLock = new object();
        private readonly object _bodyLock = new object();
        private readonly UnifiedFaceFrame _faceBuffer = new UnifiedFaceFrame();
        private readonly UnifiedFaceFrame _faceWork = new UnifiedFaceFrame();
        private readonly UnifiedUpperBodyFrame _bodyBuffer = new UnifiedUpperBodyFrame();
        private readonly UnifiedUpperBodyFrame _bodyWork = new UnifiedUpperBodyFrame();
        private readonly UnifiedUpperBodyFrame _handWork = new UnifiedUpperBodyFrame();
        private readonly MediaPipeFrameAssembler _assembler = new MediaPipeFrameAssembler();

        // Hand thresholds (docs/03): above MediaPipe's 0.5 defaults so weak detections stop flickering.
        public const float HandDetectionConfidence = 0.6f;
        public const float HandPresenceConfidence = 0.65f;
        public const float HandTrackingConfidence = 0.6f;

        // Full pose model falls back to lite when it can't keep up.
        public const float LiteFallbackFps = 20f;
        public const float FallbackWindowSeconds = 3f;

        // Frames handed to MediaPipe are wrapped without copying, so each in-flight frame keeps its own buffer.
        private const int FrameRingSize = 6;
        private readonly NativeArray<byte>[] _frameRing = new NativeArray<byte>[FrameRingSize];
        private int _frameRingIndex;
        private int _ringWidth;
        private int _ringHeight;
        private bool _readbackPending;
        private bool _asyncReadback = true;

        private int _poseResultsInWindow;
        private double _poseWindowStart;

        private WebCamTexture _webCamTexture;
        private Texture2D _frameTexture;
        private Color32[] _pixelBuffer;

        private FaceLandmarker _faceLandmarker;
        private PoseLandmarker _poseLandmarker;
        private HandLandmarker _handLandmarker;

        private bool _isRunning;
        private long _lastFrameTimestampMs;
        private double _lastFaceSampleTime = -999;
        private double _lastBodySampleTime = -999;

        public string SourceId => "MediaPipe-Webcam";
        public bool IsRunning => _isRunning;
        public bool IsReceivingData => _isRunning && (Time.realtimeSinceStartupAsDouble - Math.Max(_lastFaceSampleTime, _lastBodySampleTime)) < 0.75;
        /// <summary>The live camera picture: the WebCamTexture, or the texture native frames are uploaded to.</summary>
        public Texture PreviewTexture => _native != null ? (Texture)_nativeTexture : _webCamTexture;

        /// <summary>True when <see cref="PreviewTexture"/> rows are top-down (native capture), so a viewer flips it.</summary>
        public bool PreviewIsTopDown => _native != null;

        public bool HasVideo => _native != null ? _nativeFrames > 0 : _webCamTexture != null && _webCamTexture.isPlaying && _webCamTexture.width > 16;

        /// <summary>Use Media Foundation capture when available (Windows); falls back to WebCamTexture.</summary>
        public bool PreferNativeCapture { get; set; } = true;

        /// <summary>How frames are captured, for the preview and logs (e.g. "Media Foundation MJPG 1280×720 @30").</summary>
        public string CaptureBackend { get; private set; } = "off";

        private NativeCamera _native;
        private Texture2D _nativeTexture;
        private byte[] _nativeBuffer;
        private int _nativeFrames;
        private double _nativeOpenedAt;

        public string RequestedDeviceName { get => _requestedDeviceName; set => _requestedDeviceName = value ?? string.Empty; }
        public Vector2Int RequestedResolution
        {
            get => new Vector2Int(_requestedWidth, _requestedHeight);
            set { _requestedWidth = Mathf.Max(160, value.x); _requestedHeight = Mathf.Max(120, value.y); }
        }

        /// <summary>The live sample solver (arm proportions, mirror).</summary>
        public MediaPipeFrameAssembler Assembler => _assembler;

        /// <summary>Detected points for the camera preview overlay (filled only while enabled).</summary>
        public TrackingOverlay Overlay { get; } = new TrackingOverlay();

        /// <summary>The camera actually opened, or null when it is off.</summary>
        public string ActiveDeviceName { get; private set; }

        /// <summary>Webcam names Windows reports, in order.</summary>
        public static string[] DeviceNames()
        {
            WebCamDevice[] devices = WebCamTexture.devices;
            if (devices == null) return new string[0];
            var names = new string[devices.Length];
            for (int i = 0; i < devices.Length; i++) names[i] = devices[i].name;
            return names;
        }

        private bool _previewRequested;

        /// <summary>
        /// Keeps the camera open for the preview window even while tracking is off.
        /// The camera closes once neither tracking nor the preview needs it.
        /// </summary>
        public bool PreviewRequested
        {
            get => _previewRequested;
            set
            {
                _previewRequested = value;
                if (value) EnsureCamera();
                else if (!_isRunning) ReleaseCamera();
            }
        }

        public bool LeftHandTracked { get { lock (_bodyLock) return _bodyBuffer.LeftHand.IsTracked; } }
        public bool RightHandTracked { get { lock (_bodyLock) return _bodyBuffer.RightHand.IsTracked; } }
        public double LastFaceSampleTime => _lastFaceSampleTime;
        public double LastBodySampleTime => _lastBodySampleTime;

        /// <summary>Reopens the camera with the current device and resolution, if it is open.</summary>
        public void RestartCamera()
        {
            if (_webCamTexture == null && _native == null) return;
            ReleaseCamera();
            EnsureCamera();
        }

        private bool EnsureCamera()
        {
            if (_webCamTexture != null || _native != null) return true;
            if (PreferNativeCapture && TryOpenNative()) return true;
            string[] names = DeviceNames();
            if (names.Length == 0)
            {
                UnityEngine.Debug.LogWarning("[MediaPipeTrackingSource] No webcam devices detected.");
                return false;
            }
            string deviceName = System.Array.IndexOf(names, _requestedDeviceName) >= 0 ? _requestedDeviceName : names[0];
            _webCamTexture = new WebCamTexture(deviceName, _requestedWidth, _requestedHeight, _requestedFps);
            _webCamTexture.Play();
            ActiveDeviceName = deviceName;
            CaptureBackend = "Unity WebCamTexture";
            return true;
        }

        private bool TryOpenNative()
        {
            string[] names = NativeCamera.DeviceNames();
            if (names.Length == 0) return false;
            string deviceName = System.Array.IndexOf(names, _requestedDeviceName) >= 0 ? _requestedDeviceName : names[0];
            NativeCamera cam = NativeCamera.Open(deviceName, _requestedWidth, _requestedHeight, _requestedFps);
            if (cam == null) return false;
            _native = cam;
            _nativeFrames = 0;
            _nativeOpenedAt = Time.realtimeSinceStartupAsDouble;
            _nativeBuffer = new byte[cam.Width * cam.Height * 4];
            _nativeTexture = new Texture2D(cam.Width, cam.Height, TextureFormat.RGBA32, false) { name = "AvaTrack.NativeCamera" };
            ActiveDeviceName = deviceName;
            CaptureBackend = $"Media Foundation {cam.Format} {cam.Width}×{cam.Height} @{cam.NominalFps}";
            return true;
        }

        /// <summary>Native capture that stops or never delivers (camera busy) falls back to WebCamTexture.</summary>
        private void FallBackFromNative(string why)
        {
            UnityEngine.Debug.LogWarning($"[MediaPipeTrackingSource] Native capture {why} (0x{_native?.LastError:X8}); using WebCamTexture.");
            ReleaseCamera();
            PreferNativeCapture = false;
            EnsureCamera();
            PreferNativeCapture = true;
        }

        private void PollNative()
        {
            if (_native == null) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (!_native.TryRead(_nativeBuffer))
            {
                if (!_native.IsRunning || (_nativeFrames == 0 && now - _nativeOpenedAt > 3.0))
                {
                    FallBackFromNative(_nativeFrames == 0 ? "delivered no frames" : "stopped");
                }
                return;
            }
            _nativeFrames++;
            CountCameraFrame(now);

            if (_previewRequested)
            {
                _nativeTexture.LoadRawTextureData(_nativeBuffer);
                _nativeTexture.Apply(false);
            }

            if (!_isRunning) return;
            int w = _native.Width, h = _native.Height;
            EnsureRing(w, h);
            long tsMs = Math.Max(_lastFrameTimestampMs + 1, (long)(now * 1000.0));
            _lastFrameTimestampMs = tsMs;
            NativeArray<byte> slot = NextSlot();
            slot.CopyFrom(_nativeBuffer); // already upright (top row first), as MediaPipe expects
            Dispatch(slot, w, h, tsMs);
        }

        public const double DisconnectTimeoutSeconds = 4.0;
        public const double ReconnectPollIntervalSeconds = 2.0;

        private bool _frameDeliveredThisTick;
        private double _lastCameraFrameTime = -1;
        private double _lastReconnectPoll = -10;

        /// <summary>True when an active webcam stopped delivering frames and AvaTrack is polling for replug.</summary>
        public bool IsCameraDisconnected { get; private set; }

        private void CountCameraFrame(double now)
        {
            _frameDeliveredThisTick = true;
            _camFrames++;
            if (now - _camClock >= 1.0)
            {
                CameraFps = (float)(_camFrames / (now - _camClock));
                _camFrames = 0;
                _camClock = now;
            }
        }

        /// <summary>
        /// Detects webcam unplug/stall after <see cref="DisconnectTimeoutSeconds"/> and polls every
        /// <see cref="ReconnectPollIntervalSeconds"/> until frames resume or <paramref name="tryReopen"/> succeeds.
        /// </summary>
        public void CheckDisconnectRecovery(double nowSeconds, bool hasLiveFrame, Func<bool> tryReopen)
        {
            if (hasLiveFrame)
            {
                _lastCameraFrameTime = nowSeconds;
                if (IsCameraDisconnected)
                {
                    IsCameraDisconnected = false;
                    Notice?.Invoke("Webcam reconnected");
                }
                return;
            }

            if (!IsCameraDisconnected && _lastCameraFrameTime > 0 &&
                (nowSeconds - _lastCameraFrameTime) >= DisconnectTimeoutSeconds)
            {
                IsCameraDisconnected = true;
                if (_isRunning)
                {
                    ReleaseCamera();
                }
                _lastReconnectPoll = nowSeconds;
                Notice?.Invoke("Webcam disconnected — waiting for it to reconnect…");
                return;
            }

            if (IsCameraDisconnected && tryReopen != null &&
                (nowSeconds - _lastReconnectPoll) >= ReconnectPollIntervalSeconds)
            {
                _lastReconnectPoll = nowSeconds;
                if (tryReopen())
                {
                    IsCameraDisconnected = false;
                    _lastCameraFrameTime = nowSeconds;
                    Notice?.Invoke("Webcam reconnected");
                }
            }
        }

        private void ReleaseCamera()
        {
            if (_native != null)
            {
                _native.Dispose();
                _native = null;
                if (_nativeTexture != null) Destroy(_nativeTexture);
                _nativeTexture = null;
            }
            ActiveDeviceName = null;
            CaptureBackend = "off";
            if (_webCamTexture == null) return;
            _webCamTexture.Stop();
            Destroy(_webCamTexture);
            _webCamTexture = null;
            _readbackPending = false;
        }
        public PoseModelTier PoseTier { get => _poseModelTier; set => _poseModelTier = value; }
        public bool MirrorTracking { get => _mirrorTracking; set => _mirrorTracking = value; }
        public bool AllowForwardBackMovement { get => _allowForwardBackMovement; set => _allowForwardBackMovement = value; }
        public float DistanceToCameraCm { get => _distanceToCameraCm; set => _distanceToCameraCm = Mathf.Clamp(value, 30f, 200f); }

        /// <summary>The pose model actually running (may have fallen back from Full to Lite).</summary>
        public PoseModelTier ActivePoseTier { get; private set; }

        /// <summary>Set while recording raw samples for replay (Tracking card → Record landmarks).</summary>
        public LandmarkRecorder Recorder { get; set; }

        /// <summary>Raised on the main thread when the full pose model falls back to lite.</summary>
        public event Action<string> Notice;

        public void StartSource()
        {
            if (_isRunning)
            {
                return;
            }

            _lastCameraFrameTime = Time.realtimeSinceStartupAsDouble;
            _lastReconnectPoll = _lastCameraFrameTime;
            IsCameraDisconnected = false;

            if (!EnsureCamera()) return;

            _assembler.Reset();
            _assembler.Mirror = _mirrorTracking;
            InitializeTasks();
            _isRunning = true;
        }

        public void StopSource()
        {
            _isRunning = false;
            IsCameraDisconnected = false;
            _lastCameraFrameTime = -1;
            if (!_previewRequested) ReleaseCamera();
            Overlay.Clear();

            DisposeTasks();
            ReleaseRing();
            _readbackPending = false;
        }

        public bool TryReadLatestFaceFrame(UnifiedFaceFrame destination)
        {
            if (destination == null) return false;
            lock (_faceLock)
            {
                if (!_faceBuffer.IsValid) return false;
                Array.Copy(_faceBuffer.Blendshapes, destination.Blendshapes, destination.Blendshapes.Length);
                destination.HeadRotation = _faceBuffer.HeadRotation;
                destination.HeadPosition = _faceBuffer.HeadPosition;
                destination.LeftEyeRotation = _faceBuffer.LeftEyeRotation;
                destination.RightEyeRotation = _faceBuffer.RightEyeRotation;
                destination.TimestampSeconds = _faceBuffer.TimestampSeconds;
                destination.Confidence = _faceBuffer.Confidence;
                destination.IsValid = true;
                return true;
            }
        }

        public bool TryReadLatestBodyFrame(UnifiedUpperBodyFrame destination)
        {
            if (destination == null) return false;
            lock (_bodyLock)
            {
                if (!_bodyBuffer.IsValid) return false;
                destination.SpineRotation = _bodyBuffer.SpineRotation;
                destination.ChestRotation = _bodyBuffer.ChestRotation;
                destination.NeckRotation = _bodyBuffer.NeckRotation;
                destination.HeadRotation = _bodyBuffer.HeadRotation;
                destination.RootPositionOffset = _bodyBuffer.RootPositionOffset;
                destination.LeftShoulderRotation = _bodyBuffer.LeftShoulderRotation;
                destination.LeftUpperArmRotation = _bodyBuffer.LeftUpperArmRotation;
                destination.LeftLowerArmRotation = _bodyBuffer.LeftLowerArmRotation;
                destination.RightShoulderRotation = _bodyBuffer.RightShoulderRotation;
                destination.RightUpperArmRotation = _bodyBuffer.RightUpperArmRotation;
                destination.RightLowerArmRotation = _bodyBuffer.RightLowerArmRotation;
                destination.LeftArmVisibility = _bodyBuffer.LeftArmVisibility;
                destination.RightArmVisibility = _bodyBuffer.RightArmVisibility;
                CopyHand(_bodyBuffer.LeftHand, destination.LeftHand);
                CopyHand(_bodyBuffer.RightHand, destination.RightHand);
                destination.TimestampSeconds = _bodyBuffer.TimestampSeconds;
                destination.Confidence = _bodyBuffer.Confidence;
                destination.IsValid = true;
                return true;
            }
        }

        private void Update()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            _frameDeliveredThisTick = false;

            Recorder?.Flush();
            CheckPoseFallback();

            if (_native != null)
            {
                PollNative();
                if (_isRunning)
                {
                    CheckDisconnectRecovery(now, _frameDeliveredThisTick, EnsureCamera);
                }
                return;
            }

            if (_isRunning && _webCamTexture != null && _webCamTexture.isPlaying && _webCamTexture.didUpdateThisFrame)
            {
                CountCameraFrame(now);
                DispatchWebCamFrame(now);
            }

            if (_isRunning)
            {
                CheckDisconnectRecovery(now, _frameDeliveredThisTick, EnsureCamera);
            }
        }

        private void DispatchWebCamFrame(double now)
        {
            int w = _webCamTexture.width;
            int h = _webCamTexture.height;
            if (w <= 16 || h <= 16)
            {
                return;
            }

            EnsureRing(w, h);
            long tsMs = Math.Max(_lastFrameTimestampMs + 1, (long)(now * 1000.0));
            _lastFrameTimestampMs = tsMs;

            // Copy into a plain RGBA texture on the GPU, turning the image upright on the way. The webcam's own
            // texture can be in a YUV format that GPU readback rejects, and Unity stores it bottom row first,
            // while MediaPipe expects the top row first (an upside-down face is not detected at all).
            if (_readbackPending && _asyncReadback) return; // previous frame still on its way back; drop this one
            RenderTexture upright = BlitUpright(w, h);

            if (_asyncReadback && SystemInfo.supportsAsyncGPUReadback)
            {
                _readbackPending = true;
                AsyncGPUReadback.Request(upright, 0, TextureFormat.RGBA32, req =>
                {
                    _readbackPending = false;
                    if (req.hasError && _isRunning) { _asyncReadback = false; return; }
                    if (!_isRunning || req.hasError || req.width != _ringWidth || req.height != _ringHeight) return;
                    NativeArray<byte> slot = NextSlot();
                    NativeArray<byte> data = req.GetData<byte>();
                    if (data.Length != slot.Length) return;
                    slot.CopyFrom(data);
                    Dispatch(slot, req.width, req.height, tsMs);
                });
                return;
            }

            // Fallback: synchronous copy on the main thread.
            EnsureFrameTexture(w, h);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = upright;
            _frameTexture.ReadPixels(new UnityEngine.Rect(0, 0, w, h), 0, 0, false);
            RenderTexture.active = previous;
            NativeArray<byte> buffer = NextSlot();
            NativeArray<byte> raw = _frameTexture.GetRawTextureData<byte>();
            if (raw.Length == buffer.Length) buffer.CopyFrom(raw);
            Dispatch(buffer, w, h, tsMs);
        }

        /// <summary>CPU budget: Fluid runs every frame; Smooth/Eco cap inferences and search for hands less often.</summary>
        public TrackerMode Mode { get; set; } = TrackerMode.Smooth;

        public static float MaxInferenceFps(TrackerMode mode) => mode == TrackerMode.Eco ? 20f : mode == TrackerMode.Smooth ? 30f : 1000f;

        /// <summary>With no hand seen for this long, Smooth/Eco run the hand model on every third frame only.</summary>
        public const double HandSearchIdleSeconds = 1.0;

        private double _lastDispatchSec = -1;
        private double _lastHandSeenSec = -1;
        private int _handSkip;

        /// <summary>Decides whether a frame at <paramref name="now"/> runs the trackers, and whether hands run too.</summary>
        public static bool ShouldRun(TrackerMode mode, double now, double lastRun, double lastHandSeen, ref int handSkip, out bool runHands)
        {
            runHands = false;
            float cap = MaxInferenceFps(mode);
            if (lastRun >= 0 && now - lastRun < 1.0 / cap - 0.002) return false;
            bool idle = mode != TrackerMode.Fluid && (lastHandSeen < 0 || now - lastHandSeen > HandSearchIdleSeconds);
            runHands = !idle || (handSkip++ % 3 == 0);
            if (!idle) handSkip = 0;
            return true;
        }

        private void Dispatch(NativeArray<byte> pixels, int w, int h, long tsMs)
        {
            double now = tsMs * 0.001;
            if (!ShouldRun(Mode, now, _lastDispatchSec, System.Threading.Volatile.Read(ref _lastHandSeenSec), ref _handSkip, out bool runHands)) return;
            _lastDispatchSec = now;
            if (now - _brightnessAt > 1.0) { _brightnessAt = now; Brightness = CameraDiagnostics.MeanLuma(pixels, w, h); }
            // Packet.CreateImage transfers ownership of each Mediapipe.Image handle,
            // so each task gets its own lightweight wrapper over the same buffer.
            if (_faceLandmarker != null)
            {
                using var faceImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, w, h, w * 4, pixels);
                _faceLandmarker.DetectAsync(faceImg, tsMs);
            }

            if (_poseLandmarker != null)
            {
                using var poseImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, w, h, w * 4, pixels);
                _poseLandmarker.DetectAsync(poseImg, tsMs);
            }

            if (_handLandmarker != null && runHands)
            {
                using var handImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, w, h, w * 4, pixels);
                _handLandmarker.DetectAsync(handImg, tsMs);
            }
        }

        private RenderTexture _upright;
        private int _camFrames;
        private double _camClock;

        /// <summary>Frames per second the webcam actually delivers.</summary>
        public float CameraFps { get; private set; }

        /// <summary>Average image brightness 0–1, sampled about once a second (negative until known).</summary>
        public float Brightness { get; private set; } = -1f;
        private double _brightnessAt = -10;

        /// <summary>Frame rate the camera promised for the chosen format (0 when unknown, e.g. Unity's fallback).</summary>
        public int PromisedFps => _native != null ? _native.NominalFps : 0;

        /// <summary>True when GPU readback failed and frames are copied on the main thread instead.</summary>
        public bool UsingSyncReadback => !_asyncReadback;

        /// <summary>True when the frames sent to MediaPipe were flipped to top-row-first.</summary>
        public bool FlipsVertically => _webCamTexture != null && !_webCamTexture.videoVerticallyMirrored;

        private RenderTexture BlitUpright(int w, int h)
        {
            if (_upright == null || _upright.width != w || _upright.height != h)
            {
                if (_upright != null) { _upright.Release(); Destroy(_upright); }
                _upright = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "AvaTrack.WebcamUpright" };
                _upright.Create();
            }
            if (FlipsVertically) Graphics.Blit(_webCamTexture, _upright, new Vector2(1f, -1f), new Vector2(0f, 1f));
            else Graphics.Blit(_webCamTexture, _upright);
            return _upright;
        }

        private NativeArray<byte> NextSlot()
        {
            _frameRingIndex = (_frameRingIndex + 1) % FrameRingSize;
            return _frameRing[_frameRingIndex];
        }

        private void EnsureRing(int width, int height)
        {
            if (_ringWidth == width && _ringHeight == height && _frameRing[0].IsCreated) return;
            ReleaseRing();
            for (int i = 0; i < FrameRingSize; i++)
            {
                _frameRing[i] = new NativeArray<byte>(width * height * 4, Allocator.Persistent);
            }
            _ringWidth = width;
            _ringHeight = height;
        }

        private void ReleaseRing()
        {
            for (int i = 0; i < FrameRingSize; i++)
            {
                if (_frameRing[i].IsCreated) _frameRing[i].Dispose();
            }
            _ringWidth = _ringHeight = 0;
        }

        private void CheckPoseFallback()
        {
            if (!_isRunning || ActivePoseTier != PoseModelTier.Full || _poseLandmarker == null) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (_poseWindowStart <= 0) { _poseWindowStart = now; _poseResultsInWindow = 0; return; }
            double span = now - _poseWindowStart;
            if (span < FallbackWindowSeconds) return;

            float fps = (float)(System.Threading.Interlocked.Exchange(ref _poseResultsInWindow, 0) / span);
            _poseWindowStart = now;
            // Only when the model falls behind the camera: a 15 fps camera caps results at 15 without the model being slow.
            if (fps > 0f && fps < LiteFallbackFps && fps < CameraFps * 0.75f)
            {
                _poseLandmarker.Close();
                _poseLandmarker = null;
                CreatePoseLandmarker(Path.Combine(Application.streamingAssetsPath, ModelsSubfolder), PoseModelTier.Lite);
                Notice?.Invoke($"Body tracking switched to the light model ({fps:F0} fps was too slow)");
            }
        }

        private void InitializeTasks()
        {
            string modelsDir = Path.Combine(Application.streamingAssetsPath, ModelsSubfolder);

            if (_enableFace)
            {
                string facePath = Path.Combine(modelsDir, "face_landmarker.task");
                if (File.Exists(facePath))
                {
                    var options = new FaceLandmarkerOptions(
                        new BaseOptions(BaseOptions.Delegate.CPU, modelAssetBuffer: File.ReadAllBytes(facePath)),
                        runningMode: RunningMode.LIVE_STREAM,
                        numFaces: 1,
                        outputFaceBlendshapes: true,
                        outputFaceTransformationMatrixes: true,
                        resultCallback: OnFaceResult);
                    _faceLandmarker = FaceLandmarker.CreateFromOptions(options);
                }
            }

            if (_enablePose)
            {
                CreatePoseLandmarker(modelsDir, _poseModelTier);
            }

            if (_enableHands)
            {
                string handPath = Path.Combine(modelsDir, "hand_landmarker.task");
                if (File.Exists(handPath))
                {
                    var options = new HandLandmarkerOptions(
                        new BaseOptions(BaseOptions.Delegate.CPU, modelAssetBuffer: File.ReadAllBytes(handPath)),
                        runningMode: RunningMode.LIVE_STREAM,
                        numHands: 2,
                        minHandDetectionConfidence: HandDetectionConfidence,
                        minHandPresenceConfidence: HandPresenceConfidence,
                        minTrackingConfidence: HandTrackingConfidence,
                        resultCallback: OnHandResult);
                    _handLandmarker = HandLandmarker.CreateFromOptions(options);
                }
            }
        }

        private void CreatePoseLandmarker(string modelsDir, PoseModelTier tier)
        {
            string poseFile = tier == PoseModelTier.Full ? "pose_landmarker_full.task" : "pose_landmarker_lite.task";
            string posePath = Path.Combine(modelsDir, poseFile);
            if (!File.Exists(posePath) && tier == PoseModelTier.Full)
            {
                tier = PoseModelTier.Lite;
                posePath = Path.Combine(modelsDir, "pose_landmarker_lite.task");
            }
            if (!File.Exists(posePath)) return;

            var options = new PoseLandmarkerOptions(
                new BaseOptions(BaseOptions.Delegate.CPU, modelAssetBuffer: File.ReadAllBytes(posePath)),
                runningMode: RunningMode.LIVE_STREAM,
                numPoses: 1,
                resultCallback: OnPoseResult);
            _poseLandmarker = PoseLandmarker.CreateFromOptions(options);
            ActivePoseTier = tier;
            _poseWindowStart = 0;
        }

        private void OnFaceResult(FaceLandmarkerResult result, Mediapipe.Image image, long timestampMs)
        {
            double tsSec = timestampMs * 0.001;
            Overlay.SetFace(result.faceLandmarks, tsSec);
            FaceSample sample = MediaPipeSamples.FromFace(result, tsSec);
            if (sample == null) return;
            Recorder?.Add(sample);
            _assembler.Mirror = _mirrorTracking;
            // A hand over the face: hold the last good face (up to MaxFaceHoldSeconds) instead of the glitching one.
            bool covered = FaceBox(result, out UnityEngine.Rect box) && _assembler.HandOverFace(box, tsSec);
            if (covered)
            {
                if (_faceCoveredSince < 0) _faceCoveredSince = tsSec;
                if (tsSec - _faceCoveredSince < MaxFaceHoldSeconds) { FaceHeldByHand = true; return; }
            }
            else _faceCoveredSince = -1;
            FaceHeldByHand = false;
            if (_assembler.SolveFace(sample, _faceWork))
            {
                lock (_faceLock)
                {
                    Array.Copy(_faceWork.Blendshapes, _faceBuffer.Blendshapes, _faceWork.Blendshapes.Length);
                    _faceBuffer.HeadRotation = _faceWork.HeadRotation;
                    _faceBuffer.HeadPosition = _faceWork.HeadPosition;
                    _faceBuffer.LeftEyeRotation = _faceWork.LeftEyeRotation;
                    _faceBuffer.RightEyeRotation = _faceWork.RightEyeRotation;
                    _faceBuffer.TimestampSeconds = tsSec;
                    _faceBuffer.Confidence = _faceWork.Confidence;
                    _faceBuffer.IsValid = true;
                    _lastFaceSampleTime = tsSec;
                }
            }
        }

        /// <summary>Longest the face is frozen while a hand covers it.</summary>
        public const double MaxFaceHoldSeconds = 2.0;
        private double _faceCoveredSince = -1;

        /// <summary>True while the face is held because a hand covers it.</summary>
        public bool FaceHeldByHand { get; private set; }

        private static bool FaceBox(FaceLandmarkerResult result, out UnityEngine.Rect box)
        {
            box = default;
            if (result.faceLandmarks == null || result.faceLandmarks.Count == 0 || result.faceLandmarks[0].landmarks == null) return false;
            var lm = result.faceLandmarks[0].landmarks;
            float x0 = 1f, y0 = 1f, x1 = 0f, y1 = 0f;
            foreach (var p in lm) { x0 = Mathf.Min(x0, p.x); y0 = Mathf.Min(y0, p.y); x1 = Mathf.Max(x1, p.x); y1 = Mathf.Max(y1, p.y); }
            box = UnityEngine.Rect.MinMaxRect(x0, y0, x1, y1);
            return box.width > 0f;
        }

        private void OnPoseResult(PoseLandmarkerResult result, Mediapipe.Image image, long timestampMs)
        {
            double tsSec = timestampMs * 0.001;
            System.Threading.Interlocked.Increment(ref _poseResultsInWindow);
            Overlay.SetPose(result.poseLandmarks, tsSec);
            PoseSample sample = MediaPipeSamples.FromPose(result, tsSec);
            if (sample == null) return;
            Recorder?.Add(sample);
            _assembler.Mirror = _mirrorTracking;
            _assembler.ImageAspect = _ringHeight > 0 ? _ringWidth / (float)_ringHeight : 4f / 3f;
            _assembler.DistanceToCameraCm = _distanceToCameraCm;
            _assembler.AllowForwardBack = _allowForwardBackMovement;
            if (_assembler.SolvePose(sample, _bodyWork))
            {
                lock (_bodyLock)
                {
                    _bodyBuffer.SpineRotation = _bodyWork.SpineRotation;
                    _bodyBuffer.ChestRotation = _bodyWork.ChestRotation;
                    _bodyBuffer.NeckRotation = _bodyWork.NeckRotation;
                    _bodyBuffer.HeadRotation = _bodyWork.HeadRotation;
                    _bodyBuffer.RootPositionOffset = _bodyWork.RootPositionOffset;
                    _bodyBuffer.LeftShoulderRotation = _bodyWork.LeftShoulderRotation;
                    _bodyBuffer.LeftUpperArmRotation = _bodyWork.LeftUpperArmRotation;
                    _bodyBuffer.LeftLowerArmRotation = _bodyWork.LeftLowerArmRotation;
                    _bodyBuffer.RightShoulderRotation = _bodyWork.RightShoulderRotation;
                    _bodyBuffer.RightUpperArmRotation = _bodyWork.RightUpperArmRotation;
                    _bodyBuffer.RightLowerArmRotation = _bodyWork.RightLowerArmRotation;
                    _bodyBuffer.LeftArmVisibility = _bodyWork.LeftArmVisibility;
                    _bodyBuffer.RightArmVisibility = _bodyWork.RightArmVisibility;
                    _bodyBuffer.TimestampSeconds = tsSec;
                    _bodyBuffer.Confidence = _bodyWork.Confidence;
                    _bodyBuffer.IsValid = true;
                    _lastBodySampleTime = tsSec;
                }
            }
        }

        private void OnHandResult(HandLandmarkerResult result, Mediapipe.Image image, long timestampMs)
        {
            double tsSec = timestampMs * 0.001;
            Overlay.SetHands(result.handLandmarks, tsSec);
            HandsSample sample = MediaPipeSamples.FromHands(result, tsSec);
            if (sample.hands.Count > 0) System.Threading.Interlocked.Exchange(ref _lastHandSeenSec, tsSec);
            Recorder?.Add(sample);
            _assembler.SolveHands(sample, _handWork);
            lock (_bodyLock)
            {
                // Always publish, including "no hands", so a lost hand never stays frozen.
                CopyHand(_handWork.LeftHand, _bodyBuffer.LeftHand);
                CopyHand(_handWork.RightHand, _bodyBuffer.RightHand);
                if (_handWork.LeftHand.IsTracked || _handWork.RightHand.IsTracked) _bodyBuffer.IsValid = true;
            }
        }

        private void EnsureFrameTexture(int width, int height)
        {
            if (_frameTexture != null && _frameTexture.width == width && _frameTexture.height == height)
            {
                return;
            }

            if (_frameTexture != null)
            {
                Destroy(_frameTexture);
            }

            _frameTexture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            _pixelBuffer = new Color32[width * height];
        }

        private static void CopyHand(HandPoseFrame src, HandPoseFrame dst)
        {
            dst.IsTracked = src.IsTracked;
            dst.Confidence = src.Confidence;
            dst.Weight = src.Weight;
            dst.TimestampSeconds = src.TimestampSeconds;
            dst.WristRotation = src.WristRotation;
            dst.WristPosition = src.WristPosition;
            dst.HasArm = src.HasArm;
            dst.ArmUpper = src.ArmUpper;
            dst.ArmLower = src.ArmLower;
            Array.Copy(src.FingerRotations, dst.FingerRotations, src.FingerRotations.Length);
        }

        private void DisposeTasks()
        {
            _faceLandmarker?.Close();
            _faceLandmarker = null;

            _poseLandmarker?.Close();
            _poseLandmarker = null;

            _handLandmarker?.Close();
            _handLandmarker = null;

            if (_frameTexture != null)
            {
                Destroy(_frameTexture);
                _frameTexture = null;
            }
            if (_upright != null)
            {
                _upright.Release();
                Destroy(_upright);
                _upright = null;
            }
        }

        private void OnDestroy()
        {
            _previewRequested = false;
            StopSource();
        }

        public void Dispose()
        {
            StopSource();
        }
    }
}
