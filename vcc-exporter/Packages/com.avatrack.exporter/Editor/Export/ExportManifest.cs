using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AvaTrack.Exporter.Editor.Export
{
    /// <summary>
    /// Exporter-side mirror of schemas/avatrack-manifest.schema.json (and of the runtime's
    /// <c>AvaTrack.Core.Avatars.AvaTrackManifest</c>). The VCC project has no Newtonsoft and may be offline,
    /// so the manifest serializes itself with <see cref="JsonWriter"/>; wire names must match the schema exactly.
    /// </summary>
    public sealed class ExportManifest
    {
        public const string SchemaVersion = "1.0.0";
        public const string BundleEntry = "avatar.bundle";
        public const string PreviewEntry = "preview.png";
        public const string ManifestEntry = "manifest.json";

        public string AvatarId = string.Empty;
        public string DisplayName = string.Empty;
        public string Author = string.Empty;
        public string ExportedAtUtc = string.Empty;
        public string ExporterVersion = string.Empty;
        public string SourceUnityVersion = string.Empty;
        public string PrefabAssetPath = string.Empty;
        public bool HasPreview;

        public bool PerfectSync;
        public bool Vrcft;
        public bool VrmDefault = true;
        public bool EyeBones;
        public bool FxAnimator;
        public bool HasHandColliders;
        public List<string> ShadersDetected = new List<string>();

        public string PrimaryMeshPath = string.Empty;
        public string DetectedTier = "VrmDefault";
        public int BlendshapeCount;
        public SortedDictionary<string, string> VisemeBlendshapes = new SortedDictionary<string, string>(StringComparer.Ordinal);

        public List<string> ApproximationWarnings = new List<string>();
        public List<Chain> Chains = new List<Chain>();
        public List<Collider> Colliders = new List<Collider>();

        public string FxControllerPath = string.Empty;
        public List<Parameter> Parameters = new List<Parameter>();
        public List<MenuItem> MenuItems = new List<MenuItem>();

        public sealed class Chain
        {
            public string Name;
            public string RootBonePath;
            public float StiffnessForce;
            public float DragForce;
            public float GravityPower;
            public float HitRadius;
            public List<string> IgnoreBonePaths = new List<string>();
        }

        public sealed class Collider
        {
            public string BonePath;
            public string Shape;
            public float Radius;
            public float[] Offset = new float[3];
            public float[] Tail;
        }

        public sealed class Parameter
        {
            public string Name;
            public string ValueType;
            public float DefaultValue;
            public bool Saved;
        }

        public sealed class MenuItem
        {
            public string Name;
            public string ControlType;
            public string ParameterName;
            public float Value;
            public List<MenuItem> SubMenu;
        }

        public string ToJson()
        {
            var w = new JsonWriter();
            w.BeginObject();
            w.Prop("schemaVersion", SchemaVersion);
            w.Prop("avatarId", AvatarId);
            w.Prop("displayName", DisplayName);
            w.Prop("author", Author ?? string.Empty);
            w.Prop("exportedAtUtc", ExportedAtUtc);
            w.Prop("exporterVersion", ExporterVersion);
            w.Prop("sourceUnityVersion", SourceUnityVersion);
            w.Prop("renderPipeline", "BuiltIn");
            w.Prop("bundleEntry", BundleEntry);
            if (HasPreview)
            {
                w.Prop("previewEntry", PreviewEntry);
            }
            w.Prop("prefabAssetPath", PrefabAssetPath);

            w.Key("capabilities");
            w.BeginObject();
            w.Prop("perfectSync", PerfectSync);
            w.Prop("vrcft", Vrcft);
            w.Prop("vrmDefault", VrmDefault);
            w.Prop("eyeBones", EyeBones);
            w.Prop("fxAnimator", FxAnimator);
            w.Prop("hasHandColliders", HasHandColliders);
            w.Key("shadersDetected");
            w.StringArray(ShadersDetected);
            w.EndObject();

            w.Key("faceMapping");
            w.BeginObject();
            w.Prop("primaryMeshPath", PrimaryMeshPath);
            w.Prop("detectedTier", DetectedTier);
            w.Prop("blendshapeCount", BlendshapeCount);
            w.Key("visemeBlendshapes");
            w.BeginObject();
            foreach (KeyValuePair<string, string> pair in VisemeBlendshapes)
            {
                w.Prop(pair.Key, pair.Value);
            }
            w.EndObject();
            w.EndObject();

            w.Key("springBones");
            w.BeginObject();
            w.Prop("convertedChainCount", Chains.Count);
            w.Prop("colliderCount", Colliders.Count);
            w.Key("approximationWarnings");
            w.StringArray(ApproximationWarnings);
            w.Key("chains");
            w.BeginArray();
            foreach (Chain chain in Chains)
            {
                w.BeginObject();
                w.Prop("name", chain.Name);
                w.Prop("rootBonePath", chain.RootBonePath);
                w.Prop("stiffnessForce", chain.StiffnessForce);
                w.Prop("dragForce", chain.DragForce);
                w.Prop("gravityPower", chain.GravityPower);
                w.Prop("hitRadius", chain.HitRadius);
                w.Key("ignoreBonePaths");
                w.StringArray(chain.IgnoreBonePaths);
                w.EndObject();
            }
            w.EndArray();
            w.Key("colliders");
            w.BeginArray();
            foreach (Collider collider in Colliders)
            {
                w.BeginObject();
                w.Prop("bonePath", collider.BonePath);
                w.Prop("shape", collider.Shape);
                w.Prop("radius", collider.Radius);
                w.Key("offset");
                w.NumberArray(collider.Offset);
                if (collider.Tail != null)
                {
                    w.Key("tail");
                    w.NumberArray(collider.Tail);
                }
                w.EndObject();
            }
            w.EndArray();
            w.EndObject();

            w.Key("expressions");
            w.BeginObject();
            if (!string.IsNullOrEmpty(FxControllerPath))
            {
                w.Prop("fxControllerPath", FxControllerPath);
            }
            w.Key("parameters");
            w.BeginArray();
            foreach (Parameter p in Parameters)
            {
                w.BeginObject();
                w.Prop("name", p.Name);
                w.Prop("valueType", p.ValueType);
                w.Prop("defaultValue", p.DefaultValue);
                w.Prop("saved", p.Saved);
                w.EndObject();
            }
            w.EndArray();
            w.Key("menuItems");
            WriteMenu(w, MenuItems);
            w.EndObject();

            w.EndObject();
            return w.ToString();
        }

        private static void WriteMenu(JsonWriter w, List<MenuItem> items)
        {
            w.BeginArray();
            foreach (MenuItem item in items)
            {
                w.BeginObject();
                w.Prop("name", item.Name ?? string.Empty);
                w.Prop("controlType", item.ControlType);
                if (!string.IsNullOrEmpty(item.ParameterName))
                {
                    w.Prop("parameterName", item.ParameterName);
                }
                w.Prop("value", item.Value);
                if (item.SubMenu != null)
                {
                    w.Key("subMenu");
                    WriteMenu(w, item.SubMenu);
                }
                w.EndObject();
            }
            w.EndArray();
        }
    }

    /// <summary>Minimal indented JSON writer: objects, arrays, strings, numbers, booleans.</summary>
    public sealed class JsonWriter
    {
        private readonly StringBuilder _sb = new StringBuilder();
        private readonly Stack<bool> _hasItems = new Stack<bool>();
        private bool _afterKey;

        public void BeginObject() { Open('{'); }
        public void EndObject() { Close('}'); }
        public void BeginArray() { Open('['); }
        public void EndArray() { Close(']'); }

        public void Key(string name)
        {
            Separator();
            WriteString(name);
            _sb.Append(": ");
            _afterKey = true;
        }

        public void Prop(string name, string value) { Key(name); Value(value); }
        public void Prop(string name, bool value) { Key(name); Raw(value ? "true" : "false"); }
        public void Prop(string name, int value) { Key(name); Raw(value.ToString(CultureInfo.InvariantCulture)); }
        public void Prop(string name, float value) { Key(name); Raw(FormatNumber(value)); }

        public void Value(string value)
        {
            Separator();
            WriteString(value ?? string.Empty);
        }

        public void StringArray(IEnumerable<string> values)
        {
            BeginArray();
            foreach (string v in values)
            {
                Value(v);
            }
            EndArray();
        }

        public void NumberArray(float[] values)
        {
            BeginArray();
            foreach (float v in values)
            {
                Raw(FormatNumber(v));
            }
            EndArray();
        }

        public override string ToString() => _sb.ToString();

        public static string FormatNumber(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                return "0";
            }
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private void Raw(string token)
        {
            Separator();
            _sb.Append(token);
        }

        private void Open(char bracket)
        {
            Separator();
            _sb.Append(bracket);
            _hasItems.Push(false);
        }

        private void Close(char bracket)
        {
            bool had = _hasItems.Pop();
            if (had)
            {
                NewLine();
            }
            _sb.Append(bracket);
        }

        private void Separator()
        {
            if (_afterKey)
            {
                _afterKey = false;
                return;
            }

            if (_hasItems.Count == 0)
            {
                return;
            }

            if (_hasItems.Peek())
            {
                _sb.Append(',');
            }
            else
            {
                _hasItems.Pop();
                _hasItems.Push(true);
            }
            NewLine();
        }

        private void NewLine()
        {
            _sb.Append('\n');
            _sb.Append(' ', _hasItems.Count * 2);
        }

        private void WriteString(string value)
        {
            _sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': _sb.Append("\\\""); break;
                    case '\\': _sb.Append("\\\\"); break;
                    case '\n': _sb.Append("\\n"); break;
                    case '\r': _sb.Append("\\r"); break;
                    case '\t': _sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            _sb.Append(c);
                        }
                        break;
                }
            }
            _sb.Append('"');
        }
    }
}
