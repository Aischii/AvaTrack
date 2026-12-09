using System.Collections.Generic;
using System.Threading;
using Mediapipe.Tasks.Components.Containers;
using UnityEngine;

namespace AvaTrack.Tracking.MediaPipe
{
    /// <summary>
    /// The latest detected points in image space, for the camera preview overlay.
    /// Points are normalised MediaPipe image coordinates: x to the right, y down the frame buffer
    /// MediaPipe received. Only filled while <see cref="Enabled"/> is set, so it costs nothing otherwise.
    /// </summary>
    public sealed class TrackingOverlay
    {
        public const int FacePoints = 478;
        public const int PosePoints = 33;
        public const int HandPoints = 21;

        private readonly object _lock = new object();
        private readonly Snapshot _live = new Snapshot();
        private int _faceResults, _poseResults, _handResults;

        public volatile bool Enabled;

        public sealed class Snapshot
        {
            public readonly Vector2[] Face = new Vector2[FacePoints];
            public int FaceCount;
            public double FaceTime = -999;

            public readonly Vector2[] Pose = new Vector2[PosePoints];
            public readonly float[] PoseVisibility = new float[PosePoints];
            public int PoseCount;
            public double PoseTime = -999;

            public readonly Vector2[][] Hands = { new Vector2[HandPoints], new Vector2[HandPoints] };
            public int HandCount;
            public double HandTime = -999;

            public void CopyFrom(Snapshot s)
            {
                System.Array.Copy(s.Face, Face, s.FaceCount);
                FaceCount = s.FaceCount;
                FaceTime = s.FaceTime;
                System.Array.Copy(s.Pose, Pose, PosePoints);
                System.Array.Copy(s.PoseVisibility, PoseVisibility, PosePoints);
                PoseCount = s.PoseCount;
                PoseTime = s.PoseTime;
                for (int h = 0; h < 2; h++) System.Array.Copy(s.Hands[h], Hands[h], HandPoints);
                HandCount = s.HandCount;
                HandTime = s.HandTime;
            }
        }

        public void SetFace(List<NormalizedLandmarks> faces, double t)
        {
            Interlocked.Increment(ref _faceResults);
            if (!Enabled) return;
            lock (_lock)
            {
                _live.FaceTime = t;
                _live.FaceCount = 0;
                if (faces == null || faces.Count == 0 || faces[0].landmarks == null) return;
                List<NormalizedLandmark> lm = faces[0].landmarks;
                int n = Mathf.Min(lm.Count, FacePoints);
                for (int i = 0; i < n; i++) _live.Face[i] = new Vector2(lm[i].x, lm[i].y);
                _live.FaceCount = n;
            }
        }

        public void SetPose(List<NormalizedLandmarks> poses, double t)
        {
            Interlocked.Increment(ref _poseResults);
            if (!Enabled) return;
            lock (_lock)
            {
                _live.PoseTime = t;
                _live.PoseCount = 0;
                if (poses == null || poses.Count == 0 || poses[0].landmarks == null) return;
                List<NormalizedLandmark> lm = poses[0].landmarks;
                int n = Mathf.Min(lm.Count, PosePoints);
                for (int i = 0; i < n; i++)
                {
                    _live.Pose[i] = new Vector2(lm[i].x, lm[i].y);
                    _live.PoseVisibility[i] = lm[i].visibility ?? 1f;
                }
                _live.PoseCount = n;
            }
        }

        public void SetHands(List<NormalizedLandmarks> hands, double t)
        {
            Interlocked.Increment(ref _handResults);
            if (!Enabled) return;
            lock (_lock)
            {
                _live.HandTime = t;
                _live.HandCount = 0;
                if (hands == null) return;
                for (int h = 0; h < hands.Count && h < 2; h++)
                {
                    List<NormalizedLandmark> lm = hands[h].landmarks;
                    if (lm == null || lm.Count < HandPoints) continue;
                    for (int i = 0; i < HandPoints; i++) _live.Hands[_live.HandCount][i] = new Vector2(lm[i].x, lm[i].y);
                    _live.HandCount++;
                }
            }
        }

        /// <summary>Test/replay hook: writes points directly.</summary>
        public void SetRaw(Vector2[] face, Vector2[] pose, Vector2[][] hands, double t)
        {
            lock (_lock)
            {
                _live.FaceCount = face?.Length ?? 0;
                if (face != null) System.Array.Copy(face, _live.Face, Mathf.Min(face.Length, FacePoints));
                _live.PoseCount = pose?.Length ?? 0;
                if (pose != null)
                {
                    System.Array.Copy(pose, _live.Pose, Mathf.Min(pose.Length, PosePoints));
                    for (int i = 0; i < PosePoints; i++) _live.PoseVisibility[i] = 1f;
                }
                _live.HandCount = 0;
                if (hands != null)
                {
                    foreach (Vector2[] hand in hands)
                    {
                        if (hand == null || hand.Length < HandPoints || _live.HandCount >= 2) continue;
                        System.Array.Copy(hand, _live.Hands[_live.HandCount++], HandPoints);
                    }
                }
                _live.FaceTime = _live.PoseTime = _live.HandTime = t;
            }
        }

        public void CopyTo(Snapshot destination)
        {
            lock (_lock) destination.CopyFrom(_live);
        }

        /// <summary>Results received since the last call, per stream (face, pose, hands).</summary>
        public Vector3Int TakeResultCounts() => new Vector3Int(
            Interlocked.Exchange(ref _faceResults, 0),
            Interlocked.Exchange(ref _poseResults, 0),
            Interlocked.Exchange(ref _handResults, 0));

        public void Clear()
        {
            lock (_lock)
            {
                _live.FaceCount = _live.PoseCount = _live.HandCount = 0;
                _live.FaceTime = _live.PoseTime = _live.HandTime = -999;
            }
        }
    }
}
