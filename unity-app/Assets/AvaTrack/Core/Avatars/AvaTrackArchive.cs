using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;

namespace AvaTrack.Core.Avatars
{
    /// <summary>
    /// Reader/writer for the <c>.avatrack</c> ZIP container described in docs/04 §2:
    /// <c>manifest.json</c> + <c>preview.png</c> + <c>avatar.bundle</c>.
    /// </summary>
    public sealed class AvaTrackArchive : IDisposable
    {
        private AvaTrackArchive(string sourcePath)
        {
            SourcePath = sourcePath;
        }

        public string SourcePath { get; }

        public AvaTrackManifest Manifest { get; private set; }

        public byte[] PreviewPng { get; private set; }

        public byte[] BundleBytes { get; private set; }

        /// <summary>Validation problems found while reading; empty when the archive is well formed.</summary>
        public IReadOnlyList<string> Warnings { get; private set; } = Array.Empty<string>();

        /// <summary>Opens and fully materializes an <c>.avatrack</c> archive.</summary>
        /// <exception cref="AvaTrackArchiveException">The file is missing, not a ZIP, or lacks required entries.</exception>
        public static AvaTrackArchive Open(string archivePath)
        {
            if (string.IsNullOrWhiteSpace(archivePath))
            {
                throw new AvaTrackArchiveException("Archive path is empty.");
            }

            if (!File.Exists(archivePath))
            {
                throw new AvaTrackArchiveException($"Archive not found: {archivePath}");
            }

            using (var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return Read(stream, archivePath);
            }
        }

        /// <summary>Reads an archive from an arbitrary stream (used by tests and drag-and-drop).</summary>
        public static AvaTrackArchive Read(Stream stream, string sourcePath = null)
        {
            if (stream == null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            var archive = new AvaTrackArchive(sourcePath);
            var warnings = new List<string>();

            ZipArchive zip;
            try
            {
                zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            }
            catch (InvalidDataException ex)
            {
                throw new AvaTrackArchiveException("Not a valid .avatrack ZIP archive.", ex);
            }

            using (zip)
            {
                byte[] manifestBytes = ReadEntry(zip, AvaTrackManifest.ManifestEntryName);
                if (manifestBytes == null)
                {
                    throw new AvaTrackArchiveException(
                        $"Archive is missing {AvaTrackManifest.ManifestEntryName}.");
                }

                archive.Manifest = ParseManifest(manifestBytes);

                string bundleEntry = string.IsNullOrWhiteSpace(archive.Manifest.BundleEntry)
                    ? AvaTrackManifest.BundleEntryName
                    : archive.Manifest.BundleEntry;

                archive.BundleBytes = ReadEntry(zip, bundleEntry);
                if (archive.BundleBytes == null)
                {
                    throw new AvaTrackArchiveException($"Archive is missing bundle entry '{bundleEntry}'.");
                }

                string previewEntry = string.IsNullOrWhiteSpace(archive.Manifest.PreviewEntry)
                    ? AvaTrackManifest.PreviewEntryName
                    : archive.Manifest.PreviewEntry;

                archive.PreviewPng = ReadEntry(zip, previewEntry);
                if (archive.PreviewPng == null)
                {
                    warnings.Add($"Optional entry '{previewEntry}' is missing.");
                }
            }

            var validationErrors = Validate(archive.Manifest);
            foreach (string error in validationErrors)
            {
                warnings.Add(error);
            }

            archive.Warnings = warnings;
            return archive;
        }

        public static AvaTrackManifest ParseManifest(byte[] manifestBytes)
        {
            if (manifestBytes == null || manifestBytes.Length == 0)
            {
                throw new AvaTrackArchiveException("manifest.json is empty.");
            }

            string json;
            using (var reader = new StreamReader(new MemoryStream(manifestBytes), Encoding.UTF8, true))
            {
                json = reader.ReadToEnd();
            }

            AvaTrackManifest manifest;
            try
            {
                manifest = JsonConvert.DeserializeObject<AvaTrackManifest>(json);
            }
            catch (JsonException ex)
            {
                throw new AvaTrackArchiveException("manifest.json is not valid JSON.", ex);
            }

            if (manifest == null)
            {
                throw new AvaTrackArchiveException("manifest.json deserialized to null.");
            }

            return manifest;
        }

        /// <summary>
        /// Checks the manifest against the schema's required fields and fixed values.
        /// Returns human-readable problems; an empty list means the manifest is well formed.
        /// </summary>
        public static List<string> Validate(AvaTrackManifest manifest)
        {
            var errors = new List<string>();
            if (manifest == null)
            {
                errors.Add("manifest is null.");
                return errors;
            }

            if (string.IsNullOrWhiteSpace(manifest.SchemaVersion))
            {
                errors.Add("schemaVersion is required.");
            }
            else if (!manifest.SchemaVersion.StartsWith("1.0", StringComparison.Ordinal))
            {
                errors.Add($"Unsupported schemaVersion '{manifest.SchemaVersion}'.");
            }

            if (string.IsNullOrWhiteSpace(manifest.AvatarId)) errors.Add("avatarId is required.");
            if (string.IsNullOrWhiteSpace(manifest.DisplayName)) errors.Add("displayName is required.");
            if (string.IsNullOrWhiteSpace(manifest.ExportedAtUtc)) errors.Add("exportedAtUtc is required.");
            if (string.IsNullOrWhiteSpace(manifest.ExporterVersion)) errors.Add("exporterVersion is required.");
            if (string.IsNullOrWhiteSpace(manifest.SourceUnityVersion)) errors.Add("sourceUnityVersion is required.");
            if (string.IsNullOrWhiteSpace(manifest.PrefabAssetPath)) errors.Add("prefabAssetPath is required.");

            if (!string.Equals(manifest.RenderPipeline, "BuiltIn", StringComparison.Ordinal))
            {
                errors.Add($"renderPipeline must be 'BuiltIn' but was '{manifest.RenderPipeline}'.");
            }

            if (!string.Equals(manifest.BundleEntry, AvaTrackManifest.BundleEntryName, StringComparison.Ordinal))
            {
                errors.Add($"bundleEntry must be '{AvaTrackManifest.BundleEntryName}'.");
            }

            if (manifest.FaceMapping == null)
            {
                errors.Add("faceMapping is required.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(manifest.FaceMapping.DetectedTier))
                {
                    errors.Add("faceMapping.detectedTier is required.");
                }
                else if (!IsKnownTier(manifest.FaceMapping.DetectedTier))
                {
                    errors.Add($"faceMapping.detectedTier '{manifest.FaceMapping.DetectedTier}' is not a valid enum value.");
                }
            }

            if (manifest.SpringBones == null) errors.Add("springBones is required.");
            if (manifest.Expressions == null) errors.Add("expressions is required.");
            if (manifest.Capabilities == null) errors.Add("capabilities is required.");

            return errors;
        }

        /// <summary>Writes an <c>.avatrack</c> archive (used by the VCC exporter and by round-trip tests).</summary>
        public static void Write(string archivePath, AvaTrackManifest manifest, byte[] previewPng, byte[] bundleBytes)
        {
            if (string.IsNullOrWhiteSpace(archivePath))
            {
                throw new ArgumentException("Archive path is empty.", nameof(archivePath));
            }
            if (bundleBytes == null || bundleBytes.Length == 0)
            {
                throw new ArgumentException("Bundle bytes are empty.", nameof(bundleBytes));
            }

            string directory = Path.GetDirectoryName(Path.GetFullPath(archivePath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonConvert.SerializeObject(manifest ?? throw new ArgumentNullException(nameof(manifest)),
                Formatting.Indented);

            using (var stream = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                WriteEntry(zip, AvaTrackManifest.ManifestEntryName, Encoding.UTF8.GetBytes(json));
                if (previewPng != null && previewPng.Length > 0)
                {
                    WriteEntry(zip, AvaTrackManifest.PreviewEntryName, previewPng);
                }
                WriteEntry(zip, AvaTrackManifest.BundleEntryName, bundleBytes);
            }
        }

        private static byte[] ReadEntry(ZipArchive zip, string entryName)
        {
            ZipArchiveEntry entry = zip.GetEntry(entryName);
            if (entry == null)
            {
                return null;
            }

            using (Stream entryStream = entry.Open())
            using (var buffer = new MemoryStream())
            {
                entryStream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        private static void WriteEntry(ZipArchive zip, string entryName, byte[] bytes)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
            using (Stream entryStream = entry.Open())
            {
                entryStream.Write(bytes, 0, bytes.Length);
            }
        }

        private static bool IsKnownTier(string tier)
        {
            return string.Equals(tier, "PerfectSync", StringComparison.Ordinal)
                   || string.Equals(tier, "Vrcft", StringComparison.Ordinal)
                   || string.Equals(tier, "VrmDefault", StringComparison.Ordinal);
        }

        public void Dispose()
        {
            // Bytes are materialized on read; nothing unmanaged is held.
            BundleBytes = null;
            PreviewPng = null;
        }
    }

    /// <summary>Raised when an <c>.avatrack</c> file cannot be read or does not match the schema.</summary>
    public sealed class AvaTrackArchiveException : Exception
    {
        public AvaTrackArchiveException(string message) : base(message)
        {
        }

        public AvaTrackArchiveException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }
}
