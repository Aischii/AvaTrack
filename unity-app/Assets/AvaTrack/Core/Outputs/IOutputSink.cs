using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace AvaTrack.Core.Outputs
{
    public enum OutputResolution
    {
        Hd720 = 0,
        Fhd1080 = 1,
        Qhd1440 = 2,
        Uhd4K = 3
    }

    public enum BackgroundMode
    {
        Transparent = 0,
        SolidColor = 1,
        ChromaKeyGreen = 2,
        ChromaKeyBlue = 3,
        StudioGradient = 4
    }

    public interface IStreamingOutputSink : IDisposable
    {
        string SinkName { get; }
        bool IsSupported { get; }
        bool IsActive { get; }

        void StartOutput(RenderTexture sourceTexture, OutputResolution resolution);
        void StopOutput();
    }

    public sealed class ThumbnailCaptureRequest
    {
        public OutputResolution Resolution { get; set; } = OutputResolution.Fhd1080;
        public bool TransparentBackground { get; set; } = true;
        public Color FallbackBackgroundColor { get; set; } = new Color(0.12f, 0.14f, 0.18f, 1f);
        public int MsaaSamples { get; set; } = 4;
        public string OutputFilePath { get; set; } = string.Empty;
        public bool CopyToClipboard { get; set; }
    }

    public interface IThumbnailCaptureService
    {
        Task<string> CapturePngAsync(
            Camera captureCamera,
            ThumbnailCaptureRequest request,
            CancellationToken cancellationToken = default);
    }
}
