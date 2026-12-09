using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace AvaTrack.Core.Avatars
{
    /// <summary>One avatar file found in a library folder.</summary>
    public sealed class AvatarLibraryEntry
    {
        public string Path { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty; // "VRM 0.x", "VRM 1.0", "AvaTrack"

        /// <summary>Encoded image (PNG/JPEG) embedded in the file, or null.</summary>
        public byte[] Thumbnail { get; set; }

        /// <summary>Up to two letters for the placeholder card.</summary>
        public string Initials
        {
            get
            {
                string[] words = DisplayName.Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
                string initials = string.Concat(words.Take(2).Select(w => char.ToUpperInvariant(w[0])));
                return initials.Length > 0 ? initials : "?";
            }
        }
    }

    /// <summary>
    /// Lists the avatars in a folder for the start menu. Reads only metadata and the embedded thumbnail —
    /// the VRM meta thumbnail from the GLB, or <c>preview.png</c> + <c>manifest.json</c> from an .avatrack —
    /// so a folder of dozens of avatars lists instantly without loading any model. Thread-safe (no Unity API).
    /// </summary>
    public static class AvatarLibrary
    {
        public const int MaxThumbnailBytes = 8 * 1024 * 1024;

        public static readonly string[] Extensions = { ".vrm", ".avatrack" };

        /// <summary>Scans <paramref name="folder"/> and its immediate subfolders, sorted by name.</summary>
        public static List<AvatarLibraryEntry> Scan(string folder)
        {
            var entries = new List<AvatarLibraryEntry>();
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return entries;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
                    .Concat(Directory.EnumerateDirectories(folder)
                        .SelectMany(d => SafeFiles(d)));
            }
            catch (Exception)
            {
                return entries;
            }

            foreach (string file in files)
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (!Extensions.Contains(ext)) continue;

                AvatarLibraryEntry entry = ext == ".vrm" ? ReadVrm(file) : ReadAvaTrack(file);
                if (entry != null) entries.Add(entry);
            }

            return entries.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static IEnumerable<string> SafeFiles(string dir)
        {
            try { return Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly).ToList(); }
            catch (Exception) { return Enumerable.Empty<string>(); }
        }

        // ---- VRM (GLB) --------------------------------------------------------------------------

        public static AvatarLibraryEntry ReadVrm(string path)
        {
            var entry = new AvatarLibraryEntry
            {
                Path = path,
                DisplayName = Path.GetFileNameWithoutExtension(path),
                Kind = "VRM",
            };

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new BinaryReader(stream))
                {
                    if (stream.Length < 20 || reader.ReadUInt32() != 0x46546C67) return entry; // "glTF"
                    reader.ReadUInt32(); // version
                    reader.ReadUInt32(); // total length

                    uint jsonLength = reader.ReadUInt32();
                    if (reader.ReadUInt32() != 0x4E4F534A) return entry; // "JSON"
                    JObject gltf = JObject.Parse(Encoding.UTF8.GetString(reader.ReadBytes((int)jsonLength)));

                    long binStart = 0;
                    if (stream.Position + 8 <= stream.Length)
                    {
                        reader.ReadUInt32(); // bin length
                        if (reader.ReadUInt32() == 0x004E4942) binStart = stream.Position; // "BIN\0"
                    }

                    int? imageIndex = null;
                    JToken vrm1 = gltf.SelectToken("extensions.VRMC_vrm.meta");
                    JToken vrm0 = gltf.SelectToken("extensions.VRM.meta");
                    if (vrm1 != null)
                    {
                        entry.Kind = "VRM 1.0";
                        entry.DisplayName = NonEmpty((string)vrm1["name"], entry.DisplayName);
                        imageIndex = (int?)vrm1["thumbnailImage"];
                    }
                    else if (vrm0 != null)
                    {
                        entry.Kind = "VRM 0.x";
                        entry.DisplayName = NonEmpty((string)vrm0["title"], entry.DisplayName);
                        int? texture = (int?)vrm0["texture"];
                        if (texture >= 0) imageIndex = (int?)gltf["textures"]?[texture.Value]?["source"];
                    }

                    if (imageIndex >= 0 && binStart > 0)
                    {
                        entry.Thumbnail = ReadImage(gltf, imageIndex.Value, stream, binStart);
                    }
                }
            }
            catch (Exception)
            {
                // Unreadable metadata: keep the file-name entry; loading will report the real error.
            }

            return entry;
        }

        private static byte[] ReadImage(JObject gltf, int imageIndex, Stream stream, long binStart)
        {
            JToken image = gltf["images"]?[imageIndex];
            int? viewIndex = (int?)image?["bufferView"];
            if (viewIndex == null) return null;

            JToken view = gltf["bufferViews"]?[viewIndex.Value];
            long offset = (long?)view?["byteOffset"] ?? 0;
            long length = (long?)view?["byteLength"] ?? 0;
            if (length <= 0 || length > MaxThumbnailBytes || binStart + offset + length > stream.Length) return null;

            var bytes = new byte[length];
            stream.Position = binStart + offset;
            int read = 0;
            while (read < length)
            {
                int n = stream.Read(bytes, read, (int)length - read);
                if (n <= 0) return null;
                read += n;
            }
            return bytes;
        }

        // ---- .avatrack (ZIP) -------------------------------------------------------------------

        public static AvatarLibraryEntry ReadAvaTrack(string path)
        {
            var entry = new AvatarLibraryEntry
            {
                Path = path,
                DisplayName = Path.GetFileNameWithoutExtension(path),
                Kind = "AvaTrack",
            };

            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry manifest = zip.GetEntry(AvaTrackManifest.ManifestEntryName);
                    if (manifest != null && manifest.Length < 4 * 1024 * 1024)
                    {
                        using (var reader = new StreamReader(manifest.Open(), Encoding.UTF8))
                        {
                            JObject json = JObject.Parse(reader.ReadToEnd());
                            entry.DisplayName = NonEmpty((string)json["displayName"], entry.DisplayName);
                        }
                    }

                    ZipArchiveEntry preview = zip.GetEntry(AvaTrackManifest.PreviewEntryName);
                    if (preview != null && preview.Length > 0 && preview.Length <= MaxThumbnailBytes)
                    {
                        using (Stream s = preview.Open())
                        using (var ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            entry.Thumbnail = ms.ToArray();
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Not a readable archive: keep the file-name entry.
            }

            return entry;
        }

        private static string NonEmpty(string value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }
}
