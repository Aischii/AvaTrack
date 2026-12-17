using System;
using AvaTrack.Core.Profiles;
using UnityEngine;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Orbit camera for the studio viewport: left-drag pans, scroll zooms, right-drag orbits. Every output
    /// renders from this camera (the capture rig follows it), so moving the view also frames OBS and PNGs.
    /// State is pivot + yaw/pitch + distance + FOV, and round-trips through <see cref="ProfileCameraDto"/>.
    /// </summary>
    public sealed class StudioCameraController
    {
        public const float MinDistance = 0.25f;
        public const float MaxDistance = 12f;
        public const float MinPitch = -70f;
        public const float MaxPitch = 70f;
        public const float OrbitDegreesPerPixel = 0.25f;
        public const float ZoomPerNotch = 0.1f;

        private readonly Camera _camera;

        public StudioCameraController(Camera camera)
        {
            _camera = camera ?? throw new ArgumentNullException(nameof(camera));
            Pivot = camera.transform.position + camera.transform.forward * Distance;
            Vector3 euler = camera.transform.eulerAngles;
            Yaw = euler.y;
            Pitch = NormalizePitch(euler.x);
        }

        /// <summary>Raised after any user-driven change (pan, zoom, orbit).</summary>
        public event Action ViewChanged;

        public Vector3 Pivot { get; private set; }
        public float Yaw { get; private set; }
        public float Pitch { get; private set; }
        public float Distance { get; private set; } = 1.5f;

        /// <summary>True once the user has moved the view since the last auto-frame.</summary>
        public bool IsCustom { get; private set; }

        public Camera Camera => _camera;
        public float FieldOfView => _camera != null ? _camera.fieldOfView : 28f;

        public void SetFieldOfView(float fov)
        {
            if (_camera == null) return;
            _camera.fieldOfView = Mathf.Clamp(fov, 10f, 60f);
            IsCustom = true;
            ViewChanged?.Invoke();
        }

        /// <summary>Places the camera at a pose and orbits around the point <paramref name="distance"/> ahead.</summary>
        public void SetPose(Vector3 position, Quaternion rotation, float distance, float fieldOfView, bool isCustom)
        {
            Distance = Mathf.Clamp(distance, MinDistance, MaxDistance);
            Pivot = position + rotation * Vector3.forward * Distance;
            Vector3 euler = rotation.eulerAngles;
            Yaw = euler.y;
            Pitch = Mathf.Clamp(NormalizePitch(euler.x), MinPitch, MaxPitch);
            _camera.fieldOfView = Mathf.Clamp(fieldOfView, 8f, 75f);
            IsCustom = isCustom;
            Apply();
        }

        public void Orbit(float deltaXPixels, float deltaYPixels)
        {
            Yaw += deltaXPixels * OrbitDegreesPerPixel;
            Pitch = Mathf.Clamp(Pitch - deltaYPixels * OrbitDegreesPerPixel, MinPitch, MaxPitch);
            MarkCustom();
        }

        /// <summary>Moves the pivot so the scene follows the cursor. Deltas are in screen pixels, +y up.</summary>
        public void Pan(float deltaXPixels, float deltaYPixels, float viewportHeightPixels)
        {
            float worldPerPixel = WorldUnitsPerPixel(viewportHeightPixels);
            Transform t = _camera.transform;
            Pivot -= (t.right * deltaXPixels + t.up * deltaYPixels) * worldPerPixel;
            MarkCustom();
        }

        /// <summary>Positive notches zoom in.</summary>
        public void Zoom(float notches)
        {
            Distance = Mathf.Clamp(Distance * Mathf.Exp(-notches * ZoomPerNotch), MinDistance, MaxDistance);
            MarkCustom();
        }

        public float WorldUnitsPerPixel(float viewportHeightPixels)
        {
            float visibleHeight = 2f * Distance * Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            return visibleHeight / Mathf.Max(1f, viewportHeightPixels);
        }

        public void Apply()
        {
            Quaternion rotation = Quaternion.Euler(Pitch, Yaw, 0f);
            _camera.transform.SetPositionAndRotation(Pivot - rotation * Vector3.forward * Distance, rotation);
        }

        public void WriteTo(ProfileCameraDto dto)
        {
            if (dto == null) return;
            dto.fieldOfView = _camera.fieldOfView;
            dto.position = _camera.transform.position;
            dto.eulerAngles = _camera.transform.eulerAngles;
            dto.orbitDistance = Distance;
            dto.isCustom = IsCustom;
        }

        /// <summary>Restores a saved custom view. Returns false (and changes nothing) if none was saved.</summary>
        public bool TryRestore(ProfileCameraDto dto)
        {
            if (dto == null || !dto.isCustom) return false;
            SetPose(dto.position, Quaternion.Euler(dto.eulerAngles), dto.orbitDistance > 0f ? dto.orbitDistance : 1.5f,
                dto.fieldOfView, isCustom: true);
            return true;
        }

        private void MarkCustom()
        {
            IsCustom = true;
            Apply();
            ViewChanged?.Invoke();
        }

        private static float NormalizePitch(float x) => x > 180f ? x - 360f : x;
    }
}
