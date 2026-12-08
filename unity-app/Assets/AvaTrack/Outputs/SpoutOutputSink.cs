using System;
using AvaTrack.Core.Outputs;
using Klak.Spout;
using UnityEngine;

namespace AvaTrack.Outputs
{
    /// <summary>
    /// Streams a transparent alpha-channel RenderTexture over Spout2 via KlakSpout.
    /// </summary>
    public sealed class SpoutOutputSink : MonoBehaviour, IStreamingOutputSink
    {
        [SerializeField] private SpoutSender _spoutSender;
        [SerializeField] private string _spoutName = "AvaTrack";
        [SerializeField] private bool _keepAlpha = true;

        public string SinkName => "Spout2 (OBS)";
        public bool IsSupported => Application.platform == RuntimePlatform.WindowsEditor ||
                                   Application.platform == RuntimePlatform.WindowsPlayer;
        public bool IsActive => _spoutSender != null && _spoutSender.enabled;

        private void Reset()
        {
            _spoutSender = GetComponent<SpoutSender>();
        }

        public void ConfigureSender(SpoutSender sender, string spoutName = "AvaTrack", bool keepAlpha = true)
        {
            _spoutSender = sender;
            _spoutName = spoutName;
            _keepAlpha = keepAlpha;
        }

        public void StartOutput(RenderTexture sourceTexture, OutputResolution resolution)
        {
            if (_spoutSender == null)
            {
                _spoutSender = GetComponent<SpoutSender>() ?? gameObject.AddComponent<SpoutSender>();
            }

            if (sourceTexture == null)
            {
                throw new ArgumentNullException(nameof(sourceTexture));
            }

            _spoutSender.spoutName = _spoutName;
            _spoutSender.keepAlpha = _keepAlpha;
            _spoutSender.captureMethod = CaptureMethod.Texture;
            _spoutSender.sourceTexture = sourceTexture;
            _spoutSender.enabled = true;
        }

        public void StopOutput()
        {
            if (_spoutSender != null)
            {
                _spoutSender.enabled = false;
            }
        }

        public void Dispose()
        {
            StopOutput();
        }
    }
}
