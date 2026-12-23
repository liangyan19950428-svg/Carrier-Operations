using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CarrierOperations.Runtime.Persistence
{
    /// <summary>The envelope is independent of native state IDs and inventory DTOs.</summary>
    public static class InventoryEnvelope
    {
        public const string PropertyName = "CarrierOperationsInventory";
        public const int Schema = 1;
        public const int MaximumPayloadCharacters = 32 * 1024 * 1024;

        private static JsonTextReader Reader(string text)
        {
            return new JsonTextReader(new StringReader(text))
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Double,
                MaxDepth = 128
            };
        }

        private static JToken ReadToken(JsonReader reader)
        {
            JToken token = JToken.ReadFrom(reader, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                CommentHandling = CommentHandling.Ignore
            });
            RejectNonFinite(token);
            return token;
        }

        private static void RejectNonFinite(JToken token)
        {
            if (token.Type == JTokenType.Float)
            {
                double number = token.Value<double>();
                if (Double.IsNaN(number) || Double.IsInfinity(number))
                    throw new InvalidDataException("Carrier inventory contains a non-finite number.");
            }
            foreach (JToken child in token.Children()) RejectNonFinite(child);
        }

        private static JObject ParseObject(string json)
        {
            if (String.IsNullOrWhiteSpace(json) || json.Length > MaximumPayloadCharacters)
                throw new InvalidDataException("Carrier inventory payload is absent or exceeds its size limit.");
            using (JsonTextReader reader = Reader(json))
            {
                JObject value = ReadToken(reader) as JObject;
                if (value == null || reader.Read())
                    throw new InvalidDataException("Carrier inventory must contain exactly one JSON object.");
                return value;
            }
        }

        public static string Pack(string inventoryJson)
        {
            JObject payload = ParseObject(inventoryJson);
            return new JObject(new JProperty("schema", Schema),
                new JProperty("payload", payload)).ToString(Formatting.None);
        }

        /// <summary>Streams past native fields; absence means a pre-mod save, never corruption.</summary>
        public static string ReadFromNativeSave(string nativeJson, out bool present)
        {
            present = false;
            string result = null;
            if (nativeJson == null) throw new ArgumentNullException("nativeJson");
            using (JsonTextReader reader = Reader(nativeJson))
            {
                if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
                    throw new InvalidDataException("Native save root is not an object.");
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.EndObject && reader.Depth == 0) break;
                    if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1)
                        throw new InvalidDataException("Invalid native save root.");
                    string property = (string)reader.Value;
                    if (!reader.Read()) throw new InvalidDataException("Incomplete native save property.");
                    if (property != PropertyName) { reader.Skip(); continue; }
                    if (present) throw new InvalidDataException("Duplicate carrier inventory extension.");
                    present = true;
                    JObject envelope = ReadToken(reader) as JObject;
                    if (envelope == null || envelope.Count != 2 ||
                        envelope["schema"] == null || envelope["schema"].Type != JTokenType.Integer ||
                        envelope["schema"].Value<long>() != Schema || !(envelope["payload"] is JObject))
                        throw new InvalidDataException("Unsupported or corrupt carrier inventory schema; original data was not replaced.");
                    result = envelope["payload"].ToString(Formatting.None);
                    if (result.Length > MaximumPayloadCharacters)
                        throw new InvalidDataException("Carrier inventory exceeds its size limit.");
                }
            }
            return result;
        }
    }
}
