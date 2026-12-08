using System;
using System.Globalization;
using AvaTrack.Core.Tracking;
using UnityEngine;

namespace AvaTrack.Tracking.IFacialMocap
{
    /// <summary>
    /// Parses iFacialMocap UDP datagrams (port 49983) into a UnifiedFaceFrame.
    /// Supports both 0..100 (legacy/default iFacialMocap) and 0..1 scalar formats,
    /// '-' / '=' / '&' key-value separators, and =head# / rightEye# / leftEye# transforms.
    /// </summary>
    public static class IFacialMocapParser
    {
        private static readonly char[] BlendshapeSeparators = { '-', '=', '&' };

        public static bool TryParsePacket(string payload, UnifiedFaceFrame target, double timestampSeconds)
        {
            if (string.IsNullOrWhiteSpace(payload) || target == null)
            {
                return false;
            }

            target.Clear();
            bool parsedAny = false;

            string[] tokens = payload.Split('|', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i].Trim();
                if (token.Length == 0)
                {
                    continue;
                }

                if (token.Contains("#"))
                {
                    if (TryParseTransformToken(token, target))
                    {
                        parsedAny = true;
                    }
                    continue;
                }

                int sepIndex = token.LastIndexOfAny(BlendshapeSeparators);
                if (sepIndex <= 0 || sepIndex >= token.Length - 1)
                {
                    continue;
                }

                string rawKey = token.Substring(0, sepIndex).Trim();
                string rawVal = token.Substring(sepIndex + 1).Trim();

                if (!ArkitBlendshapeNames.TryParseName(rawKey, out ArkitBlendshape shape))
                {
                    continue;
                }

                if (!float.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedVal))
                {
                    continue;
                }

                // iFacialMocap typically sends 0..100 for blendshapes; if <= 1.01 assume already normalized unless explicitly 0..100 small value?
                // Wait: iFacialMocap sends integers 0..100 (e.g. eyeBlinkLeft-85, jawOpen-0) or floats 0..100 (e.g. 12.5).
                // Values > 1.0f are always 0..100 scale. To handle small 0..100 floats consistently with standard iFM packets,
                // iFM's specification scales blendshapes by 100 when '-' or '&' is used, whereas '=' may be 0..1 or 0..100.
                float normalized = parsedVal > 1.0f ? parsedVal * 0.01f : (token[sepIndex] == '-' && parsedVal > 0f && !rawVal.Contains(".") ? parsedVal * 0.01f : parsedVal);
                target.SetWeight(shape, normalized);
                parsedAny = true;
            }

            if (parsedAny)
            {
                target.TimestampSeconds = timestampSeconds;
                target.Confidence = 1.0f;
                target.IsValid = true;
            }

            return parsedAny;
        }

        private static bool TryParseTransformToken(string token, UnifiedFaceFrame target)
        {
            string cleaned = token.TrimStart('=');
            int hashIdx = cleaned.IndexOf('#');
            if (hashIdx <= 0 || hashIdx >= cleaned.Length - 1)
            {
                return false;
            }

            string name = cleaned.Substring(0, hashIdx).Trim();
            string[] parts = cleaned.Substring(hashIdx + 1).Split(',');
            if (parts.Length < 3)
            {
                return false;
            }

            if (!TryParseFloat(parts[0], out float rx) ||
                !TryParseFloat(parts[1], out float ry) ||
                !TryParseFloat(parts[2], out float rz))
            {
                return false;
            }

            // Convert iOS ARKit right-handed Euler (pitch, yaw, roll) to Unity left-handed rotation.
            Quaternion rot = Quaternion.Euler(-rx, -ry, rz);

            if (name.Equals("head", StringComparison.OrdinalIgnoreCase))
            {
                target.HeadRotation = rot;
                if (parts.Length >= 6 &&
                    TryParseFloat(parts[3], out float px) &&
                    TryParseFloat(parts[4], out float py) &&
                    TryParseFloat(parts[5], out float pz))
                {
                    target.HeadPosition = new Vector3(-px, py, pz);
                }
                return true;
            }

            if (name.Equals("rightEye", StringComparison.OrdinalIgnoreCase))
            {
                target.RightEyeRotation = rot;
                return true;
            }

            if (name.Equals("leftEye", StringComparison.OrdinalIgnoreCase))
            {
                target.LeftEyeRotation = rot;
                return true;
            }

            return false;
        }

        private static bool TryParseFloat(string s, out float value)
        {
            return float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
