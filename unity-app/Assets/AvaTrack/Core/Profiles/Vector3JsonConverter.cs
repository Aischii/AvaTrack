using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvaTrack.Core.Profiles
{
    /// <summary>
    /// Serializes <see cref="Vector3"/> as the <c>{ x, y, z }</c> object that
    /// schemas/avatar-profile.schema.json defines.
    ///
    /// Newtonsoft's default reflection-based handling of <see cref="Vector3"/> recurses through its
    /// computed <c>normalized</c> property and throws "Self referencing loop detected"; this converter
    /// also keeps the on-disk shape schema-valid.
    /// </summary>
    public sealed class Vector3JsonConverter : JsonConverter<Vector3>
    {
        public override void WriteJson(JsonWriter writer, Vector3 value, JsonSerializer serializer)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("x");
            writer.WriteValue(value.x);
            writer.WritePropertyName("y");
            writer.WriteValue(value.y);
            writer.WritePropertyName("z");
            writer.WriteValue(value.z);
            writer.WriteEndObject();
        }

        public override Vector3 ReadJson(
            JsonReader reader,
            Type objectType,
            Vector3 existingValue,
            bool hasExistingValue,
            JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null)
            {
                return Vector3.zero;
            }

            if (reader.TokenType == JsonToken.StartArray)
            {
                var array = JArray.Load(reader);
                return new Vector3(
                    array.Count > 0 ? array[0].Value<float>() : 0f,
                    array.Count > 1 ? array[1].Value<float>() : 0f,
                    array.Count > 2 ? array[2].Value<float>() : 0f);
            }

            JObject obj = JObject.Load(reader);
            return new Vector3(
                obj["x"]?.Value<float>() ?? 0f,
                obj["y"]?.Value<float>() ?? 0f,
                obj["z"]?.Value<float>() ?? 0f);
        }
    }
}
