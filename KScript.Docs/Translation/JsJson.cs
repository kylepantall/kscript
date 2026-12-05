using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KScript.Docs.Translation
{
    /// <summary>
    /// JSON written as JavaScript's JSON.stringify writes it: only quotes, backslashes and control characters
    /// escaped, so the translation files and the search index read the same whichever tool wrote them.
    /// </summary>
    internal static class JsJson
    {
        public static string Quote(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(c).Append(s[i + 1]); i++; }
                        else if (char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        /// <summary>A value with no spaces, or indented by <paramref name="indent"/> spaces a level.</summary>
        public static string Write(JsonNode node, int indent = 0)
        {
            var sb = new StringBuilder();
            Write(sb, node, indent, 0);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, JsonNode node, int indent, int depth)
        {
            switch (node)
            {
                case null: sb.Append("null"); break;
                case JsonObject o:
                    if (o.Count == 0) { sb.Append("{}"); break; }
                    sb.Append('{');
                    bool first = true;
                    foreach (var pair in o)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        NewLine(sb, indent, depth + 1);
                        sb.Append(Quote(pair.Key)).Append(indent > 0 ? ": " : ":");
                        Write(sb, pair.Value, indent, depth + 1);
                    }
                    NewLine(sb, indent, depth);
                    sb.Append('}');
                    break;
                case JsonArray a:
                    if (a.Count == 0) { sb.Append("[]"); break; }
                    sb.Append('[');
                    for (int i = 0; i < a.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        NewLine(sb, indent, depth + 1);
                        Write(sb, a[i], indent, depth + 1);
                    }
                    NewLine(sb, indent, depth);
                    sb.Append(']');
                    break;
                case JsonValue v:
                    JsonElement e = v.GetValue<JsonElement>();
                    switch (e.ValueKind)
                    {
                        case JsonValueKind.String: sb.Append(Quote(e.GetString())); break;
                        case JsonValueKind.Number: sb.Append(Number(e)); break;
                        case JsonValueKind.True: sb.Append("true"); break;
                        case JsonValueKind.False: sb.Append("false"); break;
                        default: sb.Append("null"); break;
                    }
                    break;
            }
        }

        private static string Number(JsonElement e)
        {
            if (e.TryGetInt64(out long l) && Math.Abs(l) < 9007199254740992L) return l.ToString(CultureInfo.InvariantCulture);
            return e.GetDouble().ToString("R", CultureInfo.InvariantCulture);
        }

        private static void NewLine(StringBuilder sb, int indent, int depth)
        {
            if (indent == 0) return;
            sb.Append('\n').Append(' ', indent * depth);
        }

        /// <summary>Parses JSON into nodes whose values keep their JSON form (strings, numbers) for <see cref="Write"/>.</summary>
        public static JsonNode Parse(string json)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return From(doc.RootElement);
        }

        private static JsonNode From(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    var o = new JsonObject();
                    foreach (JsonProperty p in e.EnumerateObject()) o[p.Name] = From(p.Value);
                    return o;
                case JsonValueKind.Array:
                    var a = new JsonArray();
                    foreach (JsonElement item in e.EnumerateArray()) a.Add(From(item));
                    return a;
                case JsonValueKind.Null:
                    return null;
                default:
                    return JsonValue.Create(e.Clone());
            }
        }
    }
}
