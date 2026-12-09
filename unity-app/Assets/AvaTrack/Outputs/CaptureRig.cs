using System;
using AvaTrack.Core.Outputs;
using UnityEngine;

namespace AvaTrack.Outputs
{
    /// <summary>
    /// The docs/05 §1 capture camera: renders only avatar content into an alpha-preserving
    /// <c>ARGB32</c> sRGB RenderTexture that Spout and PNG export read from. UI Toolkit never draws into it,
    /// and the UI / guide layers are culled, so outputs never show chrome.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class CaptureRig : MonoBehaviour
    {
        /// <summary>Built-in UI layer.</summary>
        public const int UiLayer = 5;

        /// <summary>Viewport-only guides (rule of thirds, gizmos). Excluded from every output.</summary>
        public const int GuidesLayer = 30;

        /// <summary>The start menu's mannequin stage; never part of OBS or PNG output.</summary>
        public const int MenuStageLayer = 29;

        [SerializeField] private OutputResolution _resolution = OutputResolution.Fhd1080;
        [SerializeField] private BackgroundMode _background = BackgroundMode.Transparent;
        [SerializeField] private Color _solidColor = new Color(0.12f, 0.14f, 0.18f, 1f);
        [SerializeField] private Camera _followCamera;

        private Camera _camera;
        private RenderTexture _target;

        public event Action<RenderTexture> TargetChanged;

        public Camera Camera => _camera != null ? _camera : (_camera = GetComponent<Camera>());

        /// <summary>The live output texture (created on demand).</summary>
        public RenderTexture Target
        {
            get
            {
                EnsureTarget();
                return _target;
            }
        }

        /// <summary>Viewport camera whose pose and FOV the capture camera mirrors every frame.</summary>
        public Camera FollowCamera
        {
            get => _followCamera;
            set => _followCamera = value;
        }

        public OutputResolution Resolution
        {
            get => _resolution;
            set
            {
                if (_resolution != value)
                {
                    _resolution = value;
                    ReleaseTarget();
                    EnsureTarget();
                }
            }
        }

        public BackgroundMode Background
        {
            get => _background;
            set
            {
                _background = value;
                ApplyCameraSettings();
            }
        }

        public Color SolidColor
        {
            get => _solidColor;
            set
            {
                _solidColor = value;
                ApplyCameraSettings();
            }
        }

        public static Vector2Int Size(OutputResolution resolution)
        {
            switch (resolution)
            {
                case OutputResolution.Hd720: return new Vector2Int(1280, 720);
                case OutputResolution.Qhd1440: return new Vector2Int(2560, 1440);
                case OutputResolution.Uhd4K: return new Vector2Int(3840, 2160);
                default: return new Vector2Int(1920, 1080);
            }
        }

        public static Color ClearColorFor(BackgroundMode mode, Color solid)
        {
            switch (mode)
            {
                case BackgroundMode.SolidColor: return new Color(solid.r, solid.g, solid.b, 1f);
                case BackgroundMode.ChromaKeyGreen: return new Color(0f, 1f, 0f, 1f);
                case BackgroundMode.ChromaKeyBlue: return new Color(0f, 0f, 1f, 1f);
                case BackgroundMode.StudioGradient: return new Color(0.53f, 0.55f, 0.58f, 1f);
                default: return new Color(0f, 0f, 0f, 0f);
            }
        }

        /// <summary>Creates an output texture with the format docs/05 requires for clean alpha.</summary>
        public static RenderTexture CreateTarget(Vector2Int size, int msaa, string name)
        {
            var descriptor = new RenderTextureDescriptor(size.x, size.y, RenderTextureFormat.ARGB32, 24)
            {
                sRGB = true,
                msaaSamples = Mathf.Max(1, msaa),
                useMipMap = false,
            };
            var rt = new RenderTexture(descriptor) { name = name };
            rt.Create();
            return rt;
        }

        private void Awake()
        {
            ApplyCameraSettings();
        }

        private void OnEnable()
        {
            ApplyCameraSettings();
            EnsureTarget();
        }

        private void LateUpdate()
        {
            SyncToFollowCamera();
        }

        private void OnDestroy()
        {
            ReleaseTarget();
        }

        public void SyncToFollowCamera()
        {
            if (_followCamera == null)
            {
                return;
            }

            transform.SetPositionAndRotation(_followCamera.transform.position, _followCamera.transform.rotation);
            Camera.fieldOfView = _followCamera.fieldOfView;
            Camera.nearClipPlane = _followCamera.nearClipPlane;
            Camera.farClipPlane = _followCamera.farClipPlane;
        }

        public void ApplyCameraSettings()
        {
            Camera cam = Camera;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = ClearColorFor(_background, _solidColor);
            cam.cullingMask = ~((1 << UiLayer) | (1 << GuidesLayer) | (1 << MenuStageLayer));
            cam.allowHDR = false;
            cam.allowMSAA = true;
        }

        private void EnsureTarget()
        {
            if (_target != null && _target.IsCreated())
            {
                return;
            }

            _target = CreateTarget(Size(_resolution), 4, "AvaTrack Capture");
            Camera.targetTexture = _target;
            Camera.aspect = (float)_target.width / _target.height;
            TargetChanged?.Invoke(_target);
        }

        private void ReleaseTarget()
        {
            if (_target == null)
            {
                return;
            }

            if (_camera != null && _camera.targetTexture == _target)
            {
                _camera.targetTexture = null;
            }

            _target.Release();
            if (Application.isPlaying) Destroy(_target);
            else DestroyImmediate(_target);
            _target = null;
        }
    }
}
