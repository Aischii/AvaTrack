using System;
using System.IO;
using System.Threading.Tasks;
using AvaTrack.Core.Outputs;
using UniVRM10;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// Milestone 0 runtime runner: loads either a .vrm file or the M0 lilToon AssetBundle
    /// and starts any IStreamingOutputSink attached to the Capture Camera.
    /// </summary>
    public sealed class M0RuntimeSmokeRunner : MonoBehaviour
    {
        [Header("Scene Wiring")]
        [SerializeField] private Camera _captureCamera;
        [SerializeField] private RenderTexture _captureTexture;

        [Header("Smoke Test Target")]
        [SerializeField] private string _vrmFilePath = string.Empty;
        [SerializeField] private string _bundleRelativePath = "M0/m0_liltoon_test.bundle";
        [SerializeField] private bool _autoStartOnPlay = true;

        private GameObject _loadedInstance;
        private AssetBundle _loadedBundle;

        private async void Start()
        {
            if (!_autoStartOnPlay)
            {
                return;
            }

            if (_captureCamera != null && _captureTexture != null)
            {
                var sink = _captureCamera.GetComponent<IStreamingOutputSink>();
                sink?.StartOutput(_captureTexture, OutputResolution.Fhd1080);
            }

            if (!string.IsNullOrWhiteSpace(_vrmFilePath) && File.Exists(_vrmFilePath))
            {
                await LoadVrmAsync(_vrmFilePath);
            }
            else
            {
                string bundlePath = Path.Combine(Application.streamingAssetsPath, _bundleRelativePath);
                if (File.Exists(bundlePath))
                {
                    LoadSmokeBundle(bundlePath);
                }
            }
        }

        public async Task<Vrm10Instance> LoadVrmAsync(string path)
        {
            CleanupLoaded();
            Vrm10Instance vrmInstance = await Vrm10.LoadPathAsync(path, canLoadVrm0X: true);
            if (vrmInstance != null)
            {
                _loadedInstance = vrmInstance.gameObject;
            }
            return vrmInstance;
        }

        public GameObject LoadSmokeBundle(string bundlePath)
        {
            CleanupLoaded();
            _loadedBundle = AssetBundle.LoadFromFile(bundlePath);
            if (_loadedBundle == null)
            {
                throw new InvalidOperationException($"Failed to load AssetBundle from {bundlePath}");
            }

            GameObject prefab = _loadedBundle.LoadAsset<GameObject>("M0LilToonAvatarStub");
            if (prefab == null)
            {
                throw new InvalidOperationException("M0LilToonAvatarStub prefab not found inside AssetBundle");
            }

            _loadedInstance = Instantiate(prefab);
            return _loadedInstance;
        }

        private void CleanupLoaded()
        {
            if (_loadedInstance != null)
            {
                Destroy(_loadedInstance);
                _loadedInstance = null;
            }

            if (_loadedBundle != null)
            {
                _loadedBundle.Unload(true);
                _loadedBundle = null;
            }
        }

        private void OnDestroy()
        {
            CleanupLoaded();
        }
    }
}
