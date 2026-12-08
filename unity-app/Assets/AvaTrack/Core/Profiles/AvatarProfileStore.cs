using System;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace AvaTrack.Core.Profiles
{
    /// <summary>
    /// Loads and saves per-avatar user profiles as JSON, one file per <c>avatarKey</c>, under
    /// <see cref="Application.persistentDataPath"/>/profiles.
    ///
    /// persistentDataPath is used because it survives application updates, needs no elevation, and
    /// never writes into the folder the user keeps their avatars in.
    /// </summary>
    public static class AvatarProfileStore
    {
        public const string ProfilesFolderName = "profiles";
        private const string Extension = ".json";

        /// <summary>
        /// Shared serializer settings: Unity structs are written as schema-shaped objects, and the
        /// output is indented so profiles stay hand-editable.
        /// </summary>
        private static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            Converters = { new Vector3JsonConverter() },
        };

        /// <summary>Folder holding one profile per avatar.</summary>
        public static string ProfilesDirectory =>
            Path.Combine(Application.persistentDataPath, ProfilesFolderName);

        /// <summary>Absolute path a given avatar's profile would be written to.</summary>
        public static string PathFor(string avatarKey)
        {
            return Path.Combine(ProfilesDirectory, SanitizeKey(avatarKey) + Extension);
        }

        public static bool Exists(string avatarKey)
        {
            return File.Exists(PathFor(avatarKey));
        }

        /// <summary>
        /// Loads the saved profile for <paramref name="avatarKey"/>, or returns a fresh default
        /// profile when none exists or the file cannot be parsed.
        /// </summary>
        public static AvatarProfileData Load(string avatarKey, string displayName = null)
        {
            AvatarProfileData profile = null;
            string path = PathFor(avatarKey);

            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    profile = JsonConvert.DeserializeObject<AvatarProfileData>(json, SerializerSettings);
                }
                catch (Exception ex) when (ex is IOException || ex is JsonException)
                {
                    Debug.LogWarning($"[AvatarProfileStore] Could not read profile '{path}': {ex.Message}. Using defaults.");
                }
            }

            profile ??= new AvatarProfileData();

            // Keep identity fields consistent even if the file was edited by hand.
            profile.avatarKey = avatarKey ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                profile.displayName = displayName;
            }

            return profile;
        }

        /// <summary>Serializes <paramref name="profile"/> to its per-avatar file, creating the folder as needed.</summary>
        public static void Save(AvatarProfileData profile)
        {
            if (profile == null)
            {
                throw new ArgumentNullException(nameof(profile));
            }
            if (string.IsNullOrWhiteSpace(profile.avatarKey))
            {
                throw new ArgumentException("Profile has no avatarKey.", nameof(profile));
            }

            Directory.CreateDirectory(ProfilesDirectory);

            string json = JsonConvert.SerializeObject(profile, SerializerSettings);
            string path = PathFor(profile.avatarKey);

            // Write via a temporary file so a crash mid-write cannot truncate an existing profile.
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            File.Move(tempPath, path);
        }

        /// <summary>Deletes a saved profile, returning true when a file was removed.</summary>
        public static bool Delete(string avatarKey)
        {
            string path = PathFor(avatarKey);
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }

        /// <summary>Strips characters that are illegal in Windows file names so avatar keys stay usable.</summary>
        private static string SanitizeKey(string avatarKey)
        {
            if (string.IsNullOrWhiteSpace(avatarKey))
            {
                return "unnamed";
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            var buffer = new System.Text.StringBuilder(avatarKey.Length);
            foreach (char c in avatarKey)
            {
                buffer.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }

            string sanitized = buffer.ToString().Trim().Trim('.');
            return string.IsNullOrEmpty(sanitized) ? "unnamed" : sanitized;
        }
    }
}
