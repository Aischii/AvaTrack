using System;
using System.Collections.Generic;
using AvaTrack.Core.Avatars;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Avatars
{
    /// <summary>
    /// Drives an avatar in VRCFT mode. If its animator reads VRCFaceTracking parameters (…v2/JawOpen as floats,
    /// or binary bits …v2/JawOpen1/2/4/8 + Negative), they are set every frame the way VRCFaceTracking would,
    /// so the avatar's own face-tracking setup (e.g. Jerry's templates) runs. Otherwise Unified Expressions
    /// blendshapes on the face mesh are written directly.
    /// </summary>
    public sealed class VrcftDriver
    {
        private readonly struct FloatParam { public readonly int Hash; public readonly string Key; public FloatParam(int h, string k) { Hash = h; Key = k; } }
        private readonly struct BitParam
        {
            public readonly int Hash; public readonly string Key; public readonly int Bit; public readonly int BitCount; public readonly bool Negative;
            public BitParam(int h, string k, int bit, int count, bool neg) { Hash = h; Key = k; Bit = bit; BitCount = count; Negative = neg; }
        }

        private readonly List<FloatParam> _floats = new List<FloatParam>();
        private readonly List<BitParam> _bits = new List<BitParam>();
        private readonly List<int> _status = new List<int>();
        private readonly List<KeyValuePair<string, BlendshapeSlot>> _shapes = new List<KeyValuePair<string, BlendshapeSlot>>();
        private readonly Dictionary<string, float> _values = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private Animator _animator;

        /// <summary>True when the avatar's animator has VRCFaceTracking parameters.</summary>
        public bool UsesParameters => _floats.Count + _bits.Count > 0;
        public int ParameterCount => _floats.Count + _bits.Count;
        public int ShapeCount => _shapes.Count;
        public bool HasAnything => UsesParameters || _shapes.Count > 0;

        public void Bind(GameObject root, Animator animator)
        {
            _floats.Clear(); _bits.Clear(); _status.Clear(); _shapes.Clear();
            _animator = animator;
            if (root == null) return;

            if (animator != null && animator.runtimeAnimatorController != null)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (AnimatorControllerParameter p in animator.parameters) names.Add(p.name);
                foreach (AnimatorControllerParameter p in animator.parameters)
                {
                    if (p.type == AnimatorControllerParameterType.Bool && Array.IndexOf(UnifiedExpressions.StatusParameters, p.name) >= 0)
                    {
                        _status.Add(p.nameHash);
                        continue;
                    }
                    string key = UnifiedExpressions.ParameterKey(p.name);
                    if (key == null) continue;
                    if (p.type == AnimatorControllerParameterType.Float) _floats.Add(new FloatParam(p.nameHash, key));
                    else if (p.type == AnimatorControllerParameterType.Bool) AddBit(p, key, names);
                }
            }

            // Direct Unified Expressions blendshapes: pick the mesh with the most UE names.
            var probe = new UnifiedFaceFrame();
            UnifiedExpressions.Compute(probe, _values);
            var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string k in _values.Keys) wanted[ArkitBlendshapeNames.NormalizeName(k)] = k;
            int best = 0;
            foreach (SkinnedMeshRenderer r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (r.sharedMesh == null) continue;
                var found = new List<KeyValuePair<string, BlendshapeSlot>>();
                for (int i = 0; i < r.sharedMesh.blendShapeCount; i++)
                {
                    if (wanted.TryGetValue(ArkitBlendshapeNames.NormalizeName(r.sharedMesh.GetBlendShapeName(i)), out string key))
                        found.Add(new KeyValuePair<string, BlendshapeSlot>(key, new BlendshapeSlot(r, i)));
                }
                if (found.Count > best) { best = found.Count; _shapes.Clear(); _shapes.AddRange(found); }
            }
        }

        private void AddBit(AnimatorControllerParameter p, string key, HashSet<string> names)
        {
            // "JawOpen4" → base "JawOpen", bit 4; "JawOpenNegative" → sign.
            if (key.EndsWith("Negative", StringComparison.Ordinal))
            {
                _bits.Add(new BitParam(p.nameHash, key.Substring(0, key.Length - 8), 0, 0, true));
                return;
            }
            int digits = 0;
            while (digits < key.Length && char.IsDigit(key[key.Length - 1 - digits])) digits++;
            if (digits == 0 || digits == key.Length) return;
            string baseKey = key.Substring(0, key.Length - digits);
            if (!int.TryParse(key.Substring(key.Length - digits), out int bit) || bit <= 0 || (bit & (bit - 1)) != 0) return;
            string prefix = p.name.Substring(0, p.name.Length - key.Length);
            int count = 0;
            for (int b = 1; b <= 128 && names.Contains(prefix + baseKey + b); b <<= 1) count++;
            _bits.Add(new BitParam(p.nameHash, baseKey, bit, Math.Max(count, 1), false));
        }

        public void Apply(UnifiedFaceFrame frame)
        {
            if (frame == null || !HasAnything) return;
            UnifiedExpressions.Compute(frame, _values);

            if (UsesParameters && _animator != null)
            {
                foreach (FloatParam f in _floats)
                    if (_values.TryGetValue(f.Key, out float v)) _animator.SetFloat(f.Hash, v);
                foreach (BitParam b in _bits)
                {
                    if (!_values.TryGetValue(b.Key, out float v)) continue;
                    _animator.SetBool(b.Hash, b.Negative ? v < 0f : UnifiedExpressions.BinaryBit(v, b.Bit, b.BitCount));
                }
                foreach (int s in _status) _animator.SetBool(s, true);
                return;
            }

            foreach (KeyValuePair<string, BlendshapeSlot> s in _shapes)
                if (_values.TryGetValue(s.Key, out float v)) s.Value.SetNormalized(v);
        }

        /// <summary>Value computed for a UE / v2 key in the last <see cref="Apply"/> (tests, debug).</summary>
        public bool TryGetValue(string key, out float value) => _values.TryGetValue(key, out value);
    }
}
