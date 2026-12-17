using System;
using Unity.Profiling;
using UnityEngine;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Tracks rolling 60-frame CPU frame time, FPS, GC allocations, and managed heap memory
    /// against Milestone 4's &lt; 8 ms main-thread frame budget with zero per-frame allocations.
    /// </summary>
    public sealed class StudioPerformanceMonitor : IDisposable
    {
        public const int WindowSize = 60;
        public const float TargetFrameBudgetMs = 8.0f;

        private readonly float[] _frameMsSamples = new float[WindowSize];
        private int _sampleCount;
        private int _writeIndex;
        private float _sumMs;

        private ProfilerRecorder _mainThreadRecorder;
        private ProfilerRecorder _gcAllocRecorder;
        private bool _recordersCreated;

        public float AverageFrameMs => _sampleCount > 0 ? _sumMs / _sampleCount : 0f;
        public float AverageFps => AverageFrameMs > 0.01f ? 1000f / AverageFrameMs : 0f;
        public long GcBytesPerFrame { get; private set; }
        public float ManagedMemoryMb => GC.GetTotalMemory(false) / (1024f * 1024f);
        public bool IsWithinBudget => _sampleCount > 0 && AverageFrameMs <= TargetFrameBudgetMs;

        public void EnsureStarted()
        {
            if (_recordersCreated) return;
            _recordersCreated = true;

            try
            {
                _mainThreadRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 1);
                _gcAllocRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
            }
            catch
            {
                // Gracefully fall back to unscaledDeltaTime if profiler counters are unavailable.
            }
        }

        public void Sample(float unscaledDeltaTimeSeconds)
        {
            EnsureStarted();

            float frameMs = _mainThreadRecorder.Valid && _mainThreadRecorder.CurrentValue > 0
                ? _mainThreadRecorder.CurrentValue * 1e-6f
                : Mathf.Max(0.01f, unscaledDeltaTimeSeconds * 1000f);

            RecordSample(frameMs);

            if (_gcAllocRecorder.Valid)
            {
                GcBytesPerFrame = _gcAllocRecorder.CurrentValue;
            }
        }

        /// <summary>Records an explicit frame duration in milliseconds (for deterministic unit checks).</summary>
        public void RecordSample(float frameMs)
        {
            frameMs = Mathf.Max(0.01f, frameMs);
            if (_sampleCount < WindowSize)
            {
                _frameMsSamples[_writeIndex] = frameMs;
                _sumMs += frameMs;
                _sampleCount++;
            }
            else
            {
                _sumMs -= _frameMsSamples[_writeIndex];
                _frameMsSamples[_writeIndex] = frameMs;
                _sumMs += frameMs;
            }
            _writeIndex = (_writeIndex + 1) % WindowSize;
        }

        public string FormatSummary()
        {
            if (_sampleCount == 0) return "Performance: warming up…";
            float kb = GcBytesPerFrame / 1024f;
            return $"Frame: {AverageFrameMs:F2} ms ({AverageFps:F0} fps) · Heap: {ManagedMemoryMb:F0} MB · GC: {kb:F1} KB/f";
        }

        public void Dispose()
        {
            if (_mainThreadRecorder.Valid) _mainThreadRecorder.Dispose();
            if (_gcAllocRecorder.Valid) _gcAllocRecorder.Dispose();
            _recordersCreated = false;
        }
    }
}
