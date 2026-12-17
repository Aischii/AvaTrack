using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AvaTrack.Core.Outputs;
using UnityEngine;

namespace AvaTrack.Outputs
{
    /// <summary>
    /// High-resolution transparent PNG export (docs/05 §3.5). Renders the capture camera once into an
    /// off-screen MSAA target at the requested size, so the live output and window size are untouched.
    /// </summary>
    public sealed class PngCaptureService : IThumbnailCaptureService
    {
        public static string DefaultFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AvaTrack");

        public static string DefaultFilePath(DateTime now) =>
            Path.Combine(DefaultFolder, $"AvaTrack_{now:yyyyMMdd_HHmmss}.png");

        public Task<string> CapturePngAsync(Camera captureCamera, ThumbnailCaptureRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CaptureToFile(captureCamera, request));
        }

        /// <summary>Renders, encodes and writes the PNG. Returns the written path.</summary>
        public string CaptureToFile(Camera captureCamera, ThumbnailCaptureRequest request)
        {
            byte[] png = CapturePng(captureCamera, request);
            string path = string.IsNullOrWhiteSpace(request.OutputFilePath)
                ? DefaultFilePath(DateTime.Now)
                : request.OutputFilePath;

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.WriteAllBytes(path, png);

            if (request.CopyToClipboard && !WindowsClipboard.TrySetPng(png))
            {
                GUIUtility.systemCopyBuffer = path;
            }

            return path;
        }

        /// <summary>Renders <paramref name="captureCamera"/> and copies the PNG directly to the clipboard.</summary>
        public (byte[] png, bool copiedPng) CaptureToClipboard(Camera captureCamera, ThumbnailCaptureRequest request)
        {
            byte[] png = CapturePng(captureCamera, request);
            bool copied = WindowsClipboard.TrySetPng(png);
            return (png, copied);
        }

        /// <summary>Renders <paramref name="captureCamera"/> at the requested size and returns PNG bytes.</summary>
        public byte[] CapturePng(Camera captureCamera, ThumbnailCaptureRequest request)
        {
            if (captureCamera == null) throw new ArgumentNullException(nameof(captureCamera));
            if (request == null) throw new ArgumentNullException(nameof(request));

            Vector2Int size = CaptureRig.Size(request.Resolution);
            RenderTexture msaaTarget = CaptureRig.CreateTarget(size, request.MsaaSamples, "AvaTrack PNG");
            RenderTexture resolved = CaptureRig.CreateTarget(size, 1, "AvaTrack PNG Resolved");

            RenderTexture previousTarget = captureCamera.targetTexture;
            Color previousBackground = captureCamera.backgroundColor;
            CameraClearFlags previousFlags = captureCamera.clearFlags;
            float previousAspect = captureCamera.aspect;
            RenderTexture previousActive = RenderTexture.active;
            Texture2D readback = null;

            try
            {
                captureCamera.clearFlags = CameraClearFlags.SolidColor;
                captureCamera.backgroundColor = request.TransparentBackground
                    ? new Color(0f, 0f, 0f, 0f)
                    : request.FallbackBackgroundColor;
                captureCamera.targetTexture = msaaTarget;
                captureCamera.aspect = (float)size.x / size.y;
                captureCamera.Render();

                Graphics.Blit(msaaTarget, resolved);

                RenderTexture.active = resolved;
                readback = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false, false);
                readback.ReadPixels(new Rect(0, 0, size.x, size.y), 0, 0, false);
                readback.Apply(false);
                return readback.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previousActive;
                captureCamera.targetTexture = previousTarget;
                captureCamera.backgroundColor = previousBackground;
                captureCamera.clearFlags = previousFlags;
                captureCamera.aspect = previousAspect;
                Release(msaaTarget);
                Release(resolved);
                if (readback != null) Destroy(readback);
            }
        }

        private static void Release(RenderTexture rt)
        {
            rt.Release();
            Destroy(rt);
        }

        private static void Destroy(UnityEngine.Object obj)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }
    }
}
