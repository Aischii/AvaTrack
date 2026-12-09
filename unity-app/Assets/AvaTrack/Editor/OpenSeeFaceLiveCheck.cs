using System.Threading;
using AvaTrack.Core.Tracking;
using AvaTrack.Tracking.OpenSeeFace;
using UnityEditor;
using UnityEngine;

namespace AvaTrack.Editor
{
    /// <summary>Manual check: runs OpenSeeFace on the first webcam for 15 s and logs packets/s and a few values.</summary>
    public static class OpenSeeFaceLiveCheck
    {
        public static void Run()
        {
            var src = new OpenSeeFaceSource { CameraName = WebCamTexture.devices.Length > 0 ? WebCamTexture.devices[0].name : null };
            src.StartSource();
            var f = new UnifiedFaceFrame();
            int got = 0;
            for (int i = 0; i < 150; i++)
            {
                Thread.Sleep(100);
                if (src.TryReadLatestFaceFrame(f)) got++;
                if (i % 20 == 19)
                    Debug.Log($"[OSF] t={i / 10}s receiving={src.IsReceivingData} pps={src.PacketsPerSecond:0} err={src.Error} head={f.HeadRotation.eulerAngles} jaw={f.GetWeight(ArkitBlendshape.JawOpen):F2} blinkL={f.GetWeight(ArkitBlendshape.EyeBlinkLeft):F2}");
            }
            src.StopSource();
            Debug.Log($"[OSF] RESULT frames={got}/150 lastPps={src.PacketsPerSecond:0}");
            if (Application.isBatchMode) EditorApplication.Exit(got > 30 ? 0 : 1);
        }
    }
}
