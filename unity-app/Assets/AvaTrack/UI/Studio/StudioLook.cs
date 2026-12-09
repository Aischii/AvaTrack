using System.Collections.Generic;
using UnityEngine;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// The studio "look" for toon avatars (docs/10). It keeps each avatar's own shader (lilToon, MToon, …) and
    /// gives it the light those shaders are tuned for: a key, a soft fill and a rim from behind. It also clamps
    /// lilToon's light range so faces never go flat or blown out, and scales outline width. Settings are global
    /// (remembered), material changes are undone when the avatar unloads.
    /// </summary>
    public sealed class StudioLook
    {
        public enum Preset { Studio = 0, Soft = 1, Dramatic = 2, Flat = 3 }
        public static readonly string[] PresetLabels = { "Studio", "Soft", "Dramatic", "Flat" };

        private struct Rig { public float Key, Fill, Rim, Ambient; public Vector3 KeyAngles; public Color KeyColor, FillColor; }

        private static readonly Rig[] Rigs =
        {
            new Rig { Key = 1.0f, Fill = 0.35f, Rim = 0.8f, Ambient = 0.55f, KeyAngles = new Vector3(35f, 160f, 0f), KeyColor = new Color(1f, 0.97f, 0.92f), FillColor = new Color(0.80f, 0.86f, 1f) },
            new Rig { Key = 0.8f, Fill = 0.55f, Rim = 0.35f, Ambient = 0.70f, KeyAngles = new Vector3(25f, 170f, 0f), KeyColor = new Color(1f, 0.98f, 0.95f), FillColor = new Color(0.92f, 0.94f, 1f) },
            new Rig { Key = 1.25f, Fill = 0.10f, Rim = 1.4f, Ambient = 0.35f, KeyAngles = new Vector3(30f, 120f, 0f), KeyColor = new Color(1f, 0.93f, 0.85f), FillColor = new Color(0.70f, 0.78f, 1f) },
            new Rig { Key = 0.6f, Fill = 0f, Rim = 0f, Ambient = 0.85f, KeyAngles = new Vector3(10f, 180f, 0f), KeyColor = Color.white, FillColor = Color.white },
        };

        private const string PresetPref = "AvaTrack.Look.Preset", RimPref = "AvaTrack.Look.Rim", MinPref = "AvaTrack.Look.LightMin",
            MaxPref = "AvaTrack.Look.LightMax", OutlinePref = "AvaTrack.Look.Outline";

        private Light _key, _fill, _rim;
        private readonly Dictionary<Material, Dictionary<string, float>> _originals = new Dictionary<Material, Dictionary<string, float>>();
        private static readonly string[] OutlineProps = { "_OutlineWidth", "_OutlineWidthFactor" };

        public Preset CurrentPreset { get => (Preset)Mathf.Clamp(PlayerPrefs.GetInt(PresetPref, 0), 0, 3); set { PlayerPrefs.SetInt(PresetPref, (int)value); ApplyLights(); } }
        /// <summary>Rim light strength, 0–2 (1 = the preset's own).</summary>
        public float RimStrength { get => PlayerPrefs.GetFloat(RimPref, 1f); set { PlayerPrefs.SetFloat(RimPref, Mathf.Clamp(value, 0f, 2f)); ApplyLights(); } }
        /// <summary>Darkest a lit toon surface may get, 0–0.5 (lilToon light min).</summary>
        public float LightFloor { get => PlayerPrefs.GetFloat(MinPref, 0.15f); set { PlayerPrefs.SetFloat(MinPref, Mathf.Clamp(value, 0f, 0.5f)); ApplyMaterials(); } }
        /// <summary>Brightest a toon surface may get, 0.6–1.5 (lilToon light max).</summary>
        public float LightCeiling { get => PlayerPrefs.GetFloat(MaxPref, 1f); set { PlayerPrefs.SetFloat(MaxPref, Mathf.Clamp(value, 0.6f, 1.5f)); ApplyMaterials(); } }
        /// <summary>Outline width multiplier, 0–2.</summary>
        public float OutlineScale { get => PlayerPrefs.GetFloat(OutlinePref, 1f); set { PlayerPrefs.SetFloat(OutlinePref, Mathf.Clamp(value, 0f, 2f)); ApplyMaterials(); } }

        public Light KeyLight => _key;
        public Light FillLight => _fill;
        public Light RimLight => _rim;

        /// <summary>Finds the scene's key light (or makes one) and adds fill and rim lights.</summary>
        public void Setup()
        {
            if (_key == null)
            {
                foreach (Light l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l.type == LightType.Directional && l.name == "Key Light") { _key = l; break; }
                if (_key == null) _key = MakeLight("Key Light", true);
            }
            if (_fill == null) _fill = MakeLight("Fill Light", false);
            if (_rim == null) _rim = MakeLight("Rim Light", false);
            ApplyLights();
        }

        private static Light MakeLight(string name, bool shadows)
        {
            var go = new GameObject(name);
            var l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            return l;
        }

        public void ApplyLights()
        {
            if (_key == null) return;
            Rig r = Rigs[(int)CurrentPreset];
            _key.intensity = r.Key; _key.color = r.KeyColor;
            _key.transform.rotation = Quaternion.Euler(r.KeyAngles);
            _fill.intensity = r.Fill; _fill.color = r.FillColor;
            _fill.transform.rotation = Quaternion.Euler(15f, -150f, 0f);
            _rim.intensity = r.Rim * RimStrength; _rim.color = Color.white;
            _rim.transform.rotation = Quaternion.Euler(20f, 0f, 0f); // from behind the avatar toward the camera
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(r.Ambient, r.Ambient * 1.02f, r.Ambient * 1.08f);
        }

        /// <summary>Remembers the avatar's materials (to undo later) and applies light range and outline scale.</summary>
        public void OnAvatarLoaded(GameObject root)
        {
            RestoreMaterials();
            if (root == null) return;
            foreach (Renderer rend in root.GetComponentsInChildren<Renderer>(true))
            {
                foreach (Material m in rend.sharedMaterials)
                {
                    if (m == null || _originals.ContainsKey(m)) continue;
                    var saved = new Dictionary<string, float>();
                    foreach (string p in new[] { "_LightMinLimit", "_LightMaxLimit", "_OutlineWidth", "_OutlineWidthFactor" })
                        if (m.HasProperty(p)) saved[p] = m.GetFloat(p);
                    if (saved.Count > 0) _originals[m] = saved;
                }
            }
            ApplyMaterials();
        }

        public int TrackedMaterialCount => _originals.Count;

        public void ApplyMaterials()
        {
            foreach (KeyValuePair<Material, Dictionary<string, float>> e in _originals)
            {
                Material m = e.Key;
                if (m == null) continue;
                if (e.Value.ContainsKey("_LightMinLimit")) m.SetFloat("_LightMinLimit", LightFloor);
                if (e.Value.ContainsKey("_LightMaxLimit")) m.SetFloat("_LightMaxLimit", LightCeiling);
                foreach (string p in OutlineProps)
                    if (e.Value.TryGetValue(p, out float w)) m.SetFloat(p, w * OutlineScale);
            }
        }

        public void RestoreMaterials()
        {
            foreach (KeyValuePair<Material, Dictionary<string, float>> e in _originals)
            {
                if (e.Key == null) continue;
                foreach (KeyValuePair<string, float> p in e.Value) e.Key.SetFloat(p.Key, p.Value);
            }
            _originals.Clear();
        }
    }
}
