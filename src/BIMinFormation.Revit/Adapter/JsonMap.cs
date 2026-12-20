using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>
    /// JSON object editable by key (configuration of the Revit export window), through System.Text.Json. Unknown keys pass
    /// through untouched.
    /// </summary>
    internal sealed class JsonMap
    {
        private readonly JsonObject _values;

        private JsonMap(JsonObject values) => _values = values;

        public static JsonMap? Parse(string json)
        {
            try
            {
                return JsonNode.Parse(json) is JsonObject values ? new JsonMap(values) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public string? GetString(string key) =>
            _values.TryGetPropertyValue(key, out var node) && node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

        /// <summary>The value as text: a string as it is, a number as written (<c>ActivePhaseId</c>: -1).</summary>
        public string? GetText(string key) =>
            _values.TryGetPropertyValue(key, out var node) && node is JsonValue value
                ? value.TryGetValue(out string? text) ? text : value.ToJsonString()
                : null;

        public void Set(string key, string value) => _values[key] = value;

        public void Set(string key, bool value) => _values[key] = value;

        public void Set(string key, int value) => _values[key] = value;

        public bool GetBool(string key) =>
            _values.TryGetPropertyValue(key, out var node) && node is JsonValue value
            && (value.TryGetValue(out bool flag) ? flag : value.TryGetValue(out string? text) && bool.TryParse(text, out flag) && flag);

        /// <summary>Copies one key from another map (absent there: removed here).</summary>
        public void CopyFrom(JsonMap other, string key)
        {
            if (other._values.TryGetPropertyValue(key, out var node) && node != null) _values[key] = node.DeepClone();
            else _values.Remove(key);
        }

        /// <summary>
        /// Every key with its value as an exporter option text: a string as it is, true/false, a number as written, an
        /// object or a list as JSON. Null values are left out.
        /// </summary>
        public IEnumerable<KeyValuePair<string, string>> Options()
        {
            foreach (var pair in _values)
            {
                if (pair.Value == null) continue;
                string text = pair.Value is JsonValue value
                    ? value.TryGetValue(out string? s) ? s! : value.TryGetValue(out bool b) ? (b ? "true" : "false") : value.ToJsonString()
                    : pair.Value.ToJsonString();
                yield return new KeyValuePair<string, string>(pair.Key, text);
            }
        }

        public override string ToString() => _values.ToJsonString();
    }
}
