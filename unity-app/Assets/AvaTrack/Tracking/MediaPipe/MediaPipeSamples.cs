using System.Collections.Generic;
using AvaTrack.Core.Tracking;
using Mediapipe.Tasks.Components.Containers;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using Mediapipe.Tasks.Vision.HandLandmarker;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using UnityEngine;

namespace AvaTrack.Tracking.MediaPipe
{
    /// <summary>Raw face result: ARKit-indexed weights in camera view (not mirrored) and the transform matrix.</summary>
    public sealed class FaceSample
    {
        public double t;
        public float[] weights = new float[(int)ArkitBlendshape.Count];
        public float[] matrix; // 16 column-major values, or null
        public Vector3[] points; // FaceKit.KeyIndices image points (normalised), or null without the iris model
    }

    /// <summary>Raw pose result: 33 world landmarks (MediaPipe axes, metres) and their visibility.</summary>
    public sealed class PoseSample
    {
        public double t;
        public Vector3[] world = new Vector3[33];
        public float[] visibility = new float[33];
        /// <summary>Normalised image points (x right, y down), or null in older recordings.</summary>
        public Vector3[] image;
    }

    public sealed class HandSample
    {
        public string label;   // MediaPipe handedness ("Left"/"Right", camera view)
        public float score;
        public Vector3[] world = new Vector3[21]; // hand world landmarks (metres, hand-centred)
        public Vector3 wristImage;                // normalised image position of the wrist
        public Vector3 middleImage;               // normalised image position of the middle knuckle (landmark 9)
        public bool tipsCut;                      // a fingertip is at or past the image edge: finger shapes are guesses

        /// <summary>Margin (normalised image units) inside which a fingertip counts as cut off by the frame edge.</summary>
        public const float EdgeMargin = 0.02f;

        public static bool TipOutside(float x, float y) =>
            x < EdgeMargin || x > 1f - EdgeMargin || y < EdgeMargin || y > 1f - EdgeMargin;
    }

    public sealed class HandsSample
    {
        public double t;
        public List<HandSample> hands = new List<HandSample>();
    }

    /// <summary>Converts MediaPipe task results into plain samples (recordable, replayable).</summary>
    public static class MediaPipeSamples
    {
        public static FaceSample FromFace(FaceLandmarkerResult result, double t)
        {
            if (result.faceBlendshapes == null || result.faceBlendshapes.Count == 0) return null;
            List<Category> categories = result.faceBlendshapes[0].categories;
            if (categories == null || categories.Count == 0) return null;

            var sample = new FaceSample { t = t };
            foreach (Category cat in categories)
            {
                if (ArkitBlendshapeNames.TryParseName(cat.categoryName, out ArkitBlendshape shape))
                {
                    sample.weights[(int)shape] = cat.score;
                }
            }

            if (result.faceLandmarks != null && result.faceLandmarks.Count > 0 && result.faceLandmarks[0].landmarks != null
                && result.faceLandmarks[0].landmarks.Count >= 478)
            {
                var lm = result.faceLandmarks[0].landmarks;
                sample.points = new Vector3[FaceKit.KeyIndices.Length];
                for (int i = 0; i < FaceKit.KeyIndices.Length; i++)
                {
                    var p = lm[FaceKit.KeyIndices[i]];
                    sample.points[i] = new Vector3(p.x, p.y, p.z);
                }
            }

            if (result.facialTransformationMatrixes != null && result.facialTransformationMatrixes.Count > 0)
            {
                Matrix4x4 m = result.facialTransformationMatrixes[0];
                sample.matrix = new float[16];
                for (int i = 0; i < 16; i++) sample.matrix[i] = m[i];
            }
            return sample;
        }

        public static PoseSample FromPose(PoseLandmarkerResult result, double t)
        {
            if (result.poseWorldLandmarks == null || result.poseWorldLandmarks.Count == 0) return null;
            List<Landmark> lm = result.poseWorldLandmarks[0].landmarks;
            if (lm == null || lm.Count < 25) return null;

            var sample = new PoseSample { t = t };
            int n = Mathf.Min(lm.Count, 33);
            for (int i = 0; i < n; i++)
            {
                sample.world[i] = new Vector3(lm[i].x, lm[i].y, lm[i].z);
                sample.visibility[i] = lm[i].visibility ?? 1f;
            }
            if (result.poseLandmarks != null && result.poseLandmarks.Count > 0 && result.poseLandmarks[0].landmarks != null
                && result.poseLandmarks[0].landmarks.Count >= 25)
            {
                List<NormalizedLandmark> img = result.poseLandmarks[0].landmarks;
                sample.image = new Vector3[33];
                for (int i = 0; i < Mathf.Min(img.Count, 33); i++) sample.image[i] = new Vector3(img[i].x, img[i].y, img[i].z);
            }
            return sample;
        }

        public static HandsSample FromHands(HandLandmarkerResult result, double t)
        {
            var sample = new HandsSample { t = t };
            if (result.handLandmarks == null) return sample;

            for (int h = 0; h < result.handLandmarks.Count; h++)
            {
                var hand = new HandSample { label = "Right", score = 1f };
                if (result.handedness != null && h < result.handedness.Count
                    && result.handedness[h].categories != null && result.handedness[h].categories.Count > 0)
                {
                    hand.label = result.handedness[h].categories[0].categoryName ?? "Right";
                    hand.score = result.handedness[h].categories[0].score;
                }

                List<NormalizedLandmark> image = result.handLandmarks[h].landmarks;
                List<Landmark> world = result.handWorldLandmarks != null && h < result.handWorldLandmarks.Count
                    ? result.handWorldLandmarks[h].landmarks
                    : null;
                if (image == null || image.Count < 21) continue;

                hand.wristImage = new Vector3(image[0].x, image[0].y, image[0].z);
                hand.middleImage = new Vector3(image[9].x, image[9].y, image[9].z);
                foreach (int tip in new[] { 4, 8, 12, 16, 20 })
                {
                    if (HandSample.TipOutside(image[tip].x, image[tip].y)) { hand.tipsCut = true; break; }
                }
                for (int i = 0; i < 21; i++)
                {
                    // Prefer metric 3D world points; fall back to image points (x/y normalised, z relative).
                    hand.world[i] = world != null && world.Count >= 21
                        ? new Vector3(world[i].x, world[i].y, world[i].z)
                        : new Vector3(image[i].x, image[i].y, image[i].z);
                }
                sample.hands.Add(hand);
            }
            return sample;
        }
    }
}
