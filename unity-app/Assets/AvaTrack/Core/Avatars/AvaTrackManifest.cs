using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace AvaTrack.Core.Avatars
{
    /// <summary>
    /// Strongly typed mirror of schemas/avatrack-manifest.schema.json.
    /// Shared by the runtime reader and the VCC exporter so both ends agree on wire names.
    /// </summary>
    [Serializable]
    public sealed class AvaTrackManifest
    {
        public const string CurrentSchemaVersion = "1.0.0";
        public const string BundleEntryName = "avatar.bundle";
        public const string PreviewEntryName = "preview.png";
        public const string ManifestEntryName = "manifest.json";

        [JsonProperty("schemaVersion")]
        public string SchemaVersion { get; set; } = CurrentSchemaVersion;

        [JsonProperty("avatarId")]
        public string AvatarId { get; set; } = string.Empty;

        [JsonProperty("displayName")]
        public string DisplayName { get; set; } = string.Empty;

        [JsonProperty("author")]
        public string Author { get; set; } = string.Empty;

        [JsonProperty("exportedAtUtc")]
        public string ExportedAtUtc { get; set; } = string.Empty;

        [JsonProperty("exporterVersion")]
        public string ExporterVersion { get; set; } = string.Empty;

        [JsonProperty("sourceUnityVersion")]
        public string SourceUnityVersion { get; set; } = string.Empty;

        [JsonProperty("renderPipeline")]
        public string RenderPipeline { get; set; } = "BuiltIn";

        [JsonProperty("bundleEntry")]
        public string BundleEntry { get; set; } = BundleEntryName;

        [JsonProperty("previewEntry")]
        public string PreviewEntry { get; set; } = PreviewEntryName;

        [JsonProperty("prefabAssetPath")]
        public string PrefabAssetPath { get; set; } = string.Empty;

        [JsonProperty("capabilities")]
        public AvaTrackCapabilities Capabilities { get; set; } = new AvaTrackCapabilities();

        [JsonProperty("faceMapping")]
        public AvaTrackFaceMapping FaceMapping { get; set; } = new AvaTrackFaceMapping();

        [JsonProperty("springBones")]
        public AvaTrackSpringBones SpringBones { get; set; } = new AvaTrackSpringBones();

        [JsonProperty("expressions")]
        public AvaTrackExpressions Expressions { get; set; } = new AvaTrackExpressions();
    }

    [Serializable]
    public sealed class AvaTrackCapabilities
    {
        [JsonProperty("perfectSync")]
        public bool PerfectSync { get; set; }

        [JsonProperty("vrcft")]
        public bool Vrcft { get; set; }

        [JsonProperty("vrmDefault")]
        public bool VrmDefault { get; set; } = true;

        [JsonProperty("eyeBones")]
        public bool EyeBones { get; set; }

        [JsonProperty("fxAnimator")]
        public bool FxAnimator { get; set; }

        [JsonProperty("hasHandColliders")]
        public bool HasHandColliders { get; set; }

        [JsonProperty("shadersDetected")]
        public List<string> ShadersDetected { get; set; } = new List<string>();
    }

    [Serializable]
    public sealed class AvaTrackFaceMapping
    {
        [JsonProperty("primaryMeshPath")]
        public string PrimaryMeshPath { get; set; } = string.Empty;

        [JsonProperty("detectedTier")]
        public string DetectedTier { get; set; } = "VrmDefault";

        [JsonProperty("blendshapeCount")]
        public int BlendshapeCount { get; set; }

        [JsonProperty("visemeBlendshapes")]
        public Dictionary<string, string> VisemeBlendshapes { get; set; } = new Dictionary<string, string>();
    }

    [Serializable]
    public sealed class AvaTrackSpringBones
    {
        [JsonProperty("convertedChainCount")]
        public int ConvertedChainCount { get; set; }

        [JsonProperty("colliderCount")]
        public int ColliderCount { get; set; }

        [JsonProperty("approximationWarnings")]
        public List<string> ApproximationWarnings { get; set; } = new List<string>();

        [JsonProperty("chains")]
        public List<AvaTrackSpringChain> Chains { get; set; } = new List<AvaTrackSpringChain>();

        [JsonProperty("colliders")]
        public List<AvaTrackSpringCollider> Colliders { get; set; } = new List<AvaTrackSpringCollider>();
    }

    [Serializable]
    public sealed class AvaTrackSpringChain
    {
        [JsonProperty("name")]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("rootBonePath")]
        public string RootBonePath { get; set; } = string.Empty;

        [JsonProperty("stiffnessForce")]
        public float StiffnessForce { get; set; }

        [JsonProperty("dragForce")]
        public float DragForce { get; set; } = 0.4f;

        [JsonProperty("gravityPower")]
        public float GravityPower { get; set; }

        [JsonProperty("hitRadius")]
        public float HitRadius { get; set; }

        [JsonProperty("ignoreBonePaths")]
        public List<string> IgnoreBonePaths { get; set; } = new List<string>();
    }

    [Serializable]
    public sealed class AvaTrackSpringCollider
    {
        [JsonProperty("bonePath")]
        public string BonePath { get; set; } = string.Empty;

        [JsonProperty("shape")]
        public string Shape { get; set; } = "Sphere";

        [JsonProperty("radius")]
        public float Radius { get; set; }

        [JsonProperty("offset")]
        public float[] Offset { get; set; } = new float[3];

        [JsonProperty("tail")]
        public float[] Tail { get; set; }
    }

    [Serializable]
    public sealed class AvaTrackExpressions
    {
        [JsonProperty("fxControllerPath")]
        public string FxControllerPath { get; set; } = string.Empty;

        [JsonProperty("parameters")]
        public List<AvaTrackExpressionParameter> Parameters { get; set; } = new List<AvaTrackExpressionParameter>();

        [JsonProperty("menuItems")]
        public List<AvaTrackMenuItem> MenuItems { get; set; } = new List<AvaTrackMenuItem>();
    }

    [Serializable]
    public sealed class AvaTrackExpressionParameter
    {
        [JsonProperty("name")]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("valueType")]
        public string ValueType { get; set; } = "Bool";

        [JsonProperty("defaultValue")]
        public float DefaultValue { get; set; }

        [JsonProperty("saved")]
        public bool Saved { get; set; }
    }

    [Serializable]
    public sealed class AvaTrackMenuItem
    {
        [JsonProperty("name")]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("controlType")]
        public string ControlType { get; set; } = "Button";

        [JsonProperty("parameterName")]
        public string ParameterName { get; set; } = string.Empty;

        [JsonProperty("value")]
        public float Value { get; set; }

        [JsonProperty("subMenu")]
        public List<AvaTrackMenuItem> SubMenu { get; set; }
    }
}
