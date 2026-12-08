using System;
using System.Collections.Generic;

namespace AvaTrack.Core.Tracking
{
    /// <summary>
    /// Canonical 52 ARKit facial blendshapes used as AvaTrack's internal face bus.
    /// </summary>
    public enum ArkitBlendshape
    {
        // Left Eye (7)
        EyeBlinkLeft = 0,
        EyeLookDownLeft = 1,
        EyeLookInLeft = 2,
        EyeLookOutLeft = 3,
        EyeLookUpLeft = 4,
        EyeSquintLeft = 5,
        EyeWideLeft = 6,

        // Right Eye (7)
        EyeBlinkRight = 7,
        EyeLookDownRight = 8,
        EyeLookInRight = 9,
        EyeLookOutRight = 10,
        EyeLookUpRight = 11,
        EyeSquintRight = 12,
        EyeWideRight = 13,

        // Jaw (4)
        JawForward = 14,
        JawLeft = 15,
        JawRight = 16,
        JawOpen = 17,

        // Mouth (23)
        MouthClose = 18,
        MouthFunnel = 19,
        MouthPucker = 20,
        MouthLeft = 21,
        MouthRight = 22,
        MouthSmileLeft = 23,
        MouthSmileRight = 24,
        MouthFrownLeft = 25,
        MouthFrownRight = 26,
        MouthDimpleLeft = 27,
        MouthDimpleRight = 28,
        MouthStretchLeft = 29,
        MouthStretchRight = 30,
        MouthRollLower = 31,
        MouthRollUpper = 32,
        MouthShrugLower = 33,
        MouthShrugUpper = 34,
        MouthPressLeft = 35,
        MouthPressRight = 36,
        MouthLowerDownLeft = 37,
        MouthLowerDownRight = 38,
        MouthUpperUpLeft = 39,
        MouthUpperUpRight = 40,

        // Brow (5)
        BrowDownLeft = 41,
        BrowDownRight = 42,
        BrowInnerUp = 43,
        BrowOuterUpLeft = 44,
        BrowOuterUpRight = 45,

        // Cheek (3)
        CheekPuff = 46,
        CheekSquintLeft = 47,
        CheekSquintRight = 48,

        // Nose (2)
        NoseSneerLeft = 49,
        NoseSneerRight = 50,

        // Tongue (1)
        TongueOut = 51,

        Count = 52
    }

    /// <summary>
    /// Fast canonical name and alias lookup utilities for the 52 ARKit blendshapes.
    /// </summary>
    public static class ArkitBlendshapeNames
    {
        private static readonly string[] CanonicalNames = new string[(int)ArkitBlendshape.Count];
        private static readonly Dictionary<string, ArkitBlendshape> NormalizedLookup =
            new Dictionary<string, ArkitBlendshape>(StringComparer.OrdinalIgnoreCase);

        static ArkitBlendshapeNames()
        {
            for (int i = 0; i < (int)ArkitBlendshape.Count; i++)
            {
                var shape = (ArkitBlendshape)i;
                string enumName = shape.ToString();
                string camelName = char.ToLowerInvariant(enumName[0]) + enumName.Substring(1);
                CanonicalNames[i] = camelName;

                NormalizedLookup[NormalizeKey(enumName)] = shape;
            }
        }

        public static string GetCanonicalName(ArkitBlendshape blendshape)
        {
            int index = (int)blendshape;
            if (index < 0 || index >= CanonicalNames.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(blendshape));
            }
            return CanonicalNames[index];
        }

        public static bool TryParseName(string rawName, out ArkitBlendshape blendshape)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                blendshape = default;
                return false;
            }

            return NormalizedLookup.TryGetValue(NormalizeKey(rawName), out blendshape);
        }

        /// <summary>
        /// Normalizes an arbitrary blendshape name so that eye_blink_left / EyeBlinkLeft / eyeBlinkLeft
        /// all collapse to the same lookup key. Exposed so avatar-side detectors reuse the exact same rules.
        /// </summary>
        public static string NormalizeName(string input) => NormalizeKey(input);

        private static string NormalizeKey(string input)
        {
            // Strip underscores, hyphens, and spaces so eye_blink_left / EyeBlinkLeft / eyeBlinkLeft all match.
            Span<char> buffer = input.Length <= 128 ? stackalloc char[input.Length] : new char[input.Length];
            int count = 0;
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c != '_' && c != '-' && c != ' ')
                {
                    buffer[count++] = char.ToLowerInvariant(c);
                }
            }
            return new string(buffer.Slice(0, count));
        }
    }
}
