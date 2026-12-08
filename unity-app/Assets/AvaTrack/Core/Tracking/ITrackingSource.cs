using System;

namespace AvaTrack.Core.Tracking
{
    public interface ITrackingSource : IDisposable
    {
        string SourceId { get; }
        bool IsRunning { get; }
        bool IsReceivingData { get; }
        void StartSource();
        void StopSource();
    }

    public interface IFaceTrackingSource : ITrackingSource
    {
        bool TryReadLatestFaceFrame(UnifiedFaceFrame destination);
    }

    public interface IBodyTrackingSource : ITrackingSource
    {
        bool TryReadLatestBodyFrame(UnifiedUpperBodyFrame destination);
    }

    public interface ILipSyncSource : ITrackingSource
    {
        /// <summary>
        /// Reads normalized Japanese 5-vowel weights (A, I, U, E, O) plus overall jaw openness [0..1].
        /// </summary>
        bool TryReadVowelWeights(out float a, out float i, out float u, out float e, out float o, out float jawOpen);
    }

    /// <summary>
    /// Combines webcam MediaPipe, iFacialMocap UDP, and uLipSync audio into filtered unified frames.
    /// </summary>
    public interface ITrackingFusionRouter
    {
        TrackingSourceMode ActiveMode { get; set; }
        MotionStylePreset MotionStyle { get; set; }
        ResponsivenessPreset Responsiveness { get; set; }
        LipSyncBlendMode LipSyncMode { get; set; }
        bool IsAwayModeActive { get; set; }

        void Tick(
            double currentTimeSeconds,
            UnifiedFaceFrame outFace,
            UnifiedUpperBodyFrame outBody);
    }
}
