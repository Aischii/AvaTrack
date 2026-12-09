using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace AvaTrack.Tracking.MediaPipe
{
    /// <summary>Plain-language warnings about the webcam: wrong kind of camera, covered lens, too dark, too slow.</summary>
    public static class CameraDiagnostics
    {
        private static readonly string[] VirtualNames =
            { "obs virtual", "obs-camera", "virtual cam", "virtualcam", "snap camera", "xsplit", "manycam", "nvidia broadcast", "avatrack camera", "droidcam", "vcam", "splitcam", "streamlabs" };
        private static readonly string[] IrNames = { " ir ", "infrared", "ir camera", "windows hello", "depth" };

        /// <summary>Mean luma (0–1) of about 256 pixels spread over an RGBA frame.</summary>
        public static float MeanLuma(NativeArray<byte> rgba, int w, int h)
        {
            if (!rgba.IsCreated || w <= 0 || h <= 0 || rgba.Length < w * h * 4) return -1f;
            double sum = 0; int n = 0;
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                int px = (x * 2 + 1) * w / 32, py = (y * 2 + 1) * h / 32;
                int i = (py * w + px) * 4;
                sum += 0.299 * rgba[i] + 0.587 * rgba[i + 1] + 0.114 * rgba[i + 2];
                n++;
            }
            return (float)(sum / n / 255.0);
        }

        public static bool LooksVirtual(string name)
        {
            string s = (name ?? string.Empty).ToLowerInvariant();
            foreach (string v in VirtualNames) if (s.Contains(v)) return true;
            return false;
        }

        public static bool LooksInfrared(string name)
        {
            string s = " " + (name ?? string.Empty).ToLowerInvariant().Replace('-', ' ') + " ";
            foreach (string v in IrNames) if (s.Contains(v)) return true;
            return false;
        }

        /// <summary>
        /// Warnings for the running camera. <paramref name="brightness"/> &lt; 0 means not measured yet;
        /// <paramref name="promisedFps"/> 0 means unknown; <paramref name="secondsRunning"/> delays the speed check.
        /// </summary>
        public static List<string> Warnings(string deviceName, float brightness, float actualFps, int promisedFps, double secondsRunning)
        {
            var w = new List<string>();
            if (LooksVirtual(deviceName))
                w.Add("This looks like a virtual camera, not a real webcam. Tracking needs your real camera; pick it in the Camera list.");
            if (LooksInfrared(deviceName))
                w.Add("This looks like an infrared (Windows Hello) camera. It sees in black and white and tracks badly; pick your normal webcam.");
            if (brightness >= 0f && brightness < 0.04f)
                w.Add("The picture is almost black. Is the lens covered or the privacy shutter closed?");
            else if (brightness >= 0f && brightness < 0.15f)
                w.Add("The picture is very dark. Add light in front of you (a lamp or window facing you); tracking loses your face in the dark.");
            if (secondsRunning > 5 && promisedFps > 0 && actualFps > 0 && actualFps < promisedFps * 0.6f)
                w.Add($"The camera sends {actualFps:0} fps but promised {promisedFps}. Low light makes many webcams slow down; more light, or turning off low-light compensation in the camera's own software, usually fixes it.");
            return w;
        }
    }
}
