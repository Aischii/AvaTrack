using System;
using System.IO;
using AvaTrack.Core.Tracking;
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
        [SerializeField] private PoseModelTier _poseModelTier = PoseModelTier.Lite;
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
        public WebCamTexture PreviewTexture => _webCamTexture;

        public string RequestedDeviceName { get => _requestedDeviceName; set => _requestedDeviceName = value; }
        public PoseModelTier PoseTier { get => _poseModelTier; set => _poseModelTier = value; }
        public bool MirrorTracking { get => _mirrorTracking; set => _mirrorTracking = value; }
        public bool AllowForwardBackMovement { get => _allowForwardBackMovement; set => _allowForwardBackMovement = value; }
        public float DistanceToCameraCm { get => _distanceToCameraCm; set => _distanceToCameraCm = Mathf.Clamp(value, 30f, 200f); }

        public void StartSource()
        {
            if (_isRunning)
            {
                return;
            }

            if (WebCamTexture.devices == null || WebCamTexture.devices.Length == 0)
            {
                UnityEngine.Debug.LogWarning("[MediaPipeTrackingSource] No webcam devices detected.");
                return;
            }

            string deviceName = string.IsNullOrWhiteSpace(_requestedDeviceName)
                ? WebCamTexture.devices[0].name
                : _requestedDeviceName;

            _webCamTexture = new WebCamTexture(deviceName, _requestedWidth, _requestedHeight, _requestedFps);
            _webCamTexture.Play();

            InitializeTasks();
            _isRunning = true;
        }

        public void StopSource()
        {
            _isRunning = false;

            if (_webCamTexture != null)
            {
                _webCamTexture.Stop();
                Destroy(_webCamTexture);
                _webCamTexture = null;
            }

            DisposeTasks();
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
            if (!_isRunning || _webCamTexture == null || !_webCamTexture.isPlaying || !_webCamTexture.didUpdateThisFrame)
            {
                return;
            }

            int w = _webCamTexture.width;
            int h = _webCamTexture.height;
            if (w <= 16 || h <= 16)
            {
                return;
            }

            EnsureFrameTexture(w, h);
            _webCamTexture.GetPixels32(_pixelBuffer);
            _frameTexture.SetPixels32(_pixelBuffer);
            _frameTexture.Apply(false);

            long tsMs = Math.Max(_lastFrameTimestampMs + 1, (long)(Time.realtimeSinceStartupAsDouble * 1000.0));
            _lastFrameTimestampMs = tsMs;

            var rawBytes = _frameTexture.GetRawTextureData<byte>();

            // Packet.CreateImage transfers ownership of each Mediapipe.Image handle,
            // so each task gets its own lightweight wrapper over the same NativeArray<byte>.
            if (_faceLandmarker != null)
            {
                using var faceImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, w, h, w * 4, rawBytes);
                _faceLandmarker.DetectAsync(faceImg, tsMs);
            }

            if (_poseLandmarker != null)
            {
                using var poseImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, w, h, w * 4, rawBytes);
                _poseLandmarker.DetectAsync(poseImg, tsMs);
            }

            if (_handLandmarker != null)
            {
                using var handImg = new Mediapipe.Image(ImageFormat.Types.Format.Srgba, w, h, w * 4, rawBytes);
                _handLandmarker.DetectAsync(handImg, tsMs);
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
                string poseFile = _poseModelTier == PoseModelTier.Full ? "pose_landmarker_full.task" : "pose_landmarker_lite.task";
                string posePath = Path.Combine(modelsDir, poseFile);
                if (File.Exists(posePath))
                {
                    var options = new PoseLandmarkerOptions(
                        new BaseOptions(BaseOptions.Delegate.CPU, modelAssetBuffer: File.ReadAllBytes(posePath)),
                        runningMode: RunningMode.LIVE_STREAM,
                        numPoses: 1,
                        resultCallback: OnPoseResult);
                    _poseLandmarker = PoseLandmarker.CreateFromOptions(options);
                }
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
                        resultCallback: OnHandResult);
                    _handLandmarker = HandLandmarker.CreateFromOptions(options);
                }
            }
        }

        private void OnFaceResult(FaceLandmarkerResult result, Mediapipe.Image image, long timestampMs)
        {
            double tsSec = timestampMs * 0.001;
            if (MediaPipeRigSolver.ApplyFaceResult(result, _faceWork, tsSec, _mirrorTracking))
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

        private void OnPoseResult(PoseLandmarkerResult result, Mediapipe.Image image, long timestampMs)
        {
            double tsSec = timestampMs * 0.001;
            if (MediaPipeRigSolver.ApplyPoseResult(
                    result,
                    _bodyWork,
                    tsSec,
                    _distanceToCameraCm,
                    _mirrorTracking,
                    _allowForwardBackMovement))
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
                    _bodyBuffer.TimestampSeconds = tsSec;
                    _bodyBuffer.Confidence = _bodyWork.Confidence;
                    _bodyBuffer.IsValid = true;
                    _lastBodySampleTime = tsSec;
                }
            }
        }

        private void OnHandResult(HandLandmarkerResult result, Mediapipe.Image image, long timestampMs)
        {
            if (MediaPipeRigSolver.ApplyHandResult(result, _bodyWork, _mirrorTracking))
            {
                lock (_bodyLock)
                {
                    CopyHand(_bodyWork.LeftHand, _bodyBuffer.LeftHand);
                    CopyHand(_bodyWork.RightHand, _bodyBuffer.RightHand);
                    _bodyBuffer.IsValid = true;
                }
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
            dst.WristRotation = src.WristRotation;
            dst.WristPosition = src.WristPosition;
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
